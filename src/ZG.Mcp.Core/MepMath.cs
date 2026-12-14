using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ZG.Mcp.Core
{
    public enum MepShapeKind
    {
        Round,
        Rectangular
    }

    public sealed class MepSizeSpec
    {
        public MepShapeKind Shape { get; set; }
        public double DiameterMm { get; set; }
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public double NominalMaxDimensionMm => Shape == MepShapeKind.Round ? DiameterMm : Math.Max(WidthMm, HeightMm);
    }

    public sealed class RouteLegMm
    {
        public Vec3Mm Start { get; }
        public Vec3Mm End { get; }
        public double LengthMm { get; }
        public double HorizontalLengthMm { get; }

        public RouteLegMm(Vec3Mm start, Vec3Mm end, double lengthMm, double horizontalLengthMm)
        {
            Start = start;
            End = end;
            LengthMm = lengthMm;
            HorizontalLengthMm = horizontalLengthMm;
        }
    }

    public sealed class RouteBendMm
    {
        public int VertexIndex { get; }
        public Vec3Mm Point { get; }
        public double TurnAngleDeg { get; }

        public RouteBendMm(int vertexIndex, Vec3Mm point, double turnAngleDeg)
        {
            VertexIndex = vertexIndex;
            Point = point;
            TurnAngleDeg = turnAngleDeg;
        }
    }

    public sealed class RouteAnalysisResult
    {
        public List<Vec3Mm> Points { get; set; } = new List<Vec3Mm>();
        public List<RouteLegMm> Legs { get; set; } = new List<RouteLegMm>();
        public List<RouteBendMm> Bends { get; set; } = new List<RouteBendMm>();
        public double TotalLengthMm => Legs.Sum(l => l.LengthMm);
    }

    public sealed class OrthogonalRoutePlan
    {
        public List<Vec3Mm> PointsMm { get; set; } = new List<Vec3Mm>();
        public int LegCount => Math.Max(0, PointsMm.Count - 1);
        public double TotalLengthMm { get; set; }
        public string Strategy { get; set; }
    }

    public sealed class SupportSpacingRule
    {
        public double MaxSizeMm { get; set; }
        public double SpacingMm { get; set; }
    }

    public readonly struct IntervalMm
    {
        public double Start { get; }
        public double End { get; }

        public IntervalMm(double start, double end)
        {
            Start = Math.Min(start, end);
            End = Math.Max(start, end);
        }

        public bool Contains(double value) => value >= Start - 1e-6 && value <= End + 1e-6;
    }

    /// <summary>
    /// Pure Revit-free MEP geometry, sizing, slope, orthogonal routing, and support spacing algorithms.
    /// </summary>
    public static class MepMath
    {
        public static readonly SupportSpacingRule[] DefaultPipeSpacingTable =
        {
            new SupportSpacingRule { MaxSizeMm = 25, SpacingMm = 1800 },
            new SupportSpacingRule { MaxSizeMm = 50, SpacingMm = 2400 },
            new SupportSpacingRule { MaxSizeMm = 80, SpacingMm = 3000 },
            new SupportSpacingRule { MaxSizeMm = 100, SpacingMm = 3600 },
            new SupportSpacingRule { MaxSizeMm = 150, SpacingMm = 4200 },
            new SupportSpacingRule { MaxSizeMm = double.MaxValue, SpacingMm = 4500 }
        };

        public static readonly SupportSpacingRule[] DefaultDuctSpacingTable =
        {
            new SupportSpacingRule { MaxSizeMm = 600, SpacingMm = 2400 },
            new SupportSpacingRule { MaxSizeMm = 1200, SpacingMm = 1800 },
            new SupportSpacingRule { MaxSizeMm = double.MaxValue, SpacingMm = 1500 }
        };

        /// <summary>
        /// Parses MEP size strings such as "Ø100", "DN100", "100", "100mm", "300x200", "300×200 mm".
        /// </summary>
        public static bool TryParseSize(string input, out MepSizeSpec spec, out string error)
        {
            spec = null;
            error = null;

            if (string.IsNullOrWhiteSpace(input))
            {
                error = "MEP size string is empty.";
                return false;
            }

            string clean = input.Trim()
                .Replace("mm", string.Empty)
                .Replace("MM", string.Empty)
                .Trim();

            // Rectangular WxH ("300x200", "300×200", "300*200")
            char[] separators = { 'x', 'X', '\u00D7', '*' };
            int sepIdx = clean.IndexOfAny(separators);
            if (sepIdx >= 0)
            {
                string left = clean.Substring(0, sepIdx).Trim();
                string right = clean.Substring(sepIdx + 1).Trim();
                if (!double.TryParse(left, NumberStyles.Float, CultureInfo.InvariantCulture, out double w) ||
                    !double.TryParse(right, NumberStyles.Float, CultureInfo.InvariantCulture, out double h) ||
                    w <= 1.0 || h <= 1.0)
                {
                    error = $"Invalid rectangular size '{input}'. Expected e.g. '300x200'.";
                    return false;
                }

                spec = new MepSizeSpec
                {
                    Shape = MepShapeKind.Rectangular,
                    WidthMm = w,
                    HeightMm = h
                };
                return true;
            }

            // Round diameter ("Ø100", "ø100", "DN100", "DN 100", "D100", "100")
            string numStr = clean;
            if (numStr.StartsWith("\u00D8", StringComparison.Ordinal) ||
                numStr.StartsWith("\u00F8", StringComparison.Ordinal) ||
                numStr.StartsWith("\u2300", StringComparison.Ordinal))
            {
                numStr = numStr.Substring(1).Trim();
            }
            else if (numStr.StartsWith("DN", StringComparison.OrdinalIgnoreCase))
            {
                numStr = numStr.Substring(2).Trim();
            }
            else if (numStr.StartsWith("D", StringComparison.OrdinalIgnoreCase) && numStr.Length > 1 && char.IsDigit(numStr[1]))
            {
                numStr = numStr.Substring(1).Trim();
            }

            if (!double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double dia) || dia <= 1.0)
            {
                error = $"Invalid round size '{input}'. Expected e.g. 'Ø100', 'DN100', or '100'.";
                return false;
            }

            spec = new MepSizeSpec
            {
                Shape = MepShapeKind.Round,
                DiameterMm = dia
            };
            return true;
        }

        /// <summary>
        /// Converts slope percentage (%) or permille (‰) to permille (mm vertical per 1000 mm horizontal).
        /// </summary>
        public static double ResolveSlopePermille(double? slopePermille, double? slopePercent)
        {
            if (slopePermille.HasValue) return slopePermille.Value;
            if (slopePercent.HasValue) return slopePercent.Value * 10.0;
            return 0.0;
        }

        /// <summary>
        /// Applies a constant slope (permille, mm/m; negative = falling along run) to a polyline while
        /// keeping the first point's Z elevation fixed.
        /// </summary>
        public static List<Vec3Mm> ApplySlopeKeepingStartFixed(IReadOnlyList<Vec3Mm> points, double slopePermille)
        {
            if (points == null || points.Count == 0)
                return new List<Vec3Mm>();

            var result = new List<Vec3Mm>(points.Count) { points[0] };
            double currentZ = points[0].Z;

            for (int i = 1; i < points.Count; i++)
            {
                double dx = points[i].X - points[i - 1].X;
                double dy = points[i].Y - points[i - 1].Y;
                double horiz = Math.Sqrt(dx * dx + dy * dy);
                currentZ += horiz * (slopePermille / 1000.0);
                result.Add(new Vec3Mm(points[i].X, points[i].Y, currentZ));
            }

            return result;
        }

        /// <summary>
        /// Analyzes a route polyline into consecutive 3D legs and bend turn angles, optionally applying slope.
        /// </summary>
        public static bool TryAnalyzeRoutePolyline(
            IReadOnlyList<Vec3Mm> rawPoints,
            double? slopePermille,
            out RouteAnalysisResult analysis,
            out string error,
            double minLegMm = ModellingMath.MinEdgeLengthMm)
        {
            analysis = null;
            error = null;

            if (rawPoints == null || rawPoints.Count < 2)
            {
                error = "Route requires at least 2 points.";
                return false;
            }

            List<Vec3Mm> pts = slopePermille.HasValue && Math.Abs(slopePermille.Value) > 1e-9
                ? ApplySlopeKeepingStartFixed(rawPoints, slopePermille.Value)
                : new List<Vec3Mm>(rawPoints);

            var legs = new List<RouteLegMm>(pts.Count - 1);
            for (int i = 0; i < pts.Count - 1; i++)
            {
                Vec3Mm a = pts[i];
                Vec3Mm b = pts[i + 1];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double dz = b.Z - a.Z;
                double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                double hLen = Math.Sqrt(dx * dx + dy * dy);

                if (double.IsNaN(len) || double.IsInfinity(len) || len < minLegMm)
                {
                    error = $"Route leg {i} is shorter than {minLegMm} mm (length {Math.Round(len, 3)} mm).";
                    return false;
                }

                legs.Add(new RouteLegMm(a, b, len, hLen));
            }

            var bends = new List<RouteBendMm>();
            for (int i = 0; i < legs.Count - 1; i++)
            {
                Vec3Mm d1 = Normalize(legs[i].End, legs[i].Start);
                Vec3Mm d2 = Normalize(legs[i + 1].End, legs[i + 1].Start);
                double dot = Clamp(d1.X * d2.X + d1.Y * d2.Y + d1.Z * d2.Z, -1.0, 1.0);
                double turnDeg = Math.Round(UnitConverter.RadiansToDegrees(Math.Acos(dot), 3), 2);
                if (turnDeg > 175.0)
                {
                    error = $"Route reverses back on itself at vertex {i + 1} (turn angle {turnDeg} deg).";
                    return false;
                }
                if (turnDeg > 0.5)
                {
                    bends.Add(new RouteBendMm(i + 1, pts[i + 1], turnDeg));
                }
            }

            analysis = new RouteAnalysisResult
            {
                Points = pts,
                Legs = legs,
                Bends = bends
            };
            return true;
        }

        /// <summary>
        /// Plans a simple orthogonal route (at most 3 legs) between two 3D points with Z-first or XY-first
        /// priority and obstacle clearance checking against world bounding boxes (mm).
        /// </summary>
        public static bool TryPlanOrthogonalRoute(
            Vec3Mm startMm,
            Vec3Mm endMm,
            string order,
            double clearanceMm,
            IReadOnlyList<BboxMm> obstacles,
            out OrthogonalRoutePlan plan,
            out string error)
        {
            plan = null;
            error = null;

            if (clearanceMm < 0.0 || double.IsNaN(clearanceMm) || double.IsInfinity(clearanceMm))
            {
                error = "clearanceMm must be >= 0.";
                return false;
            }

            if (Distance3D(startMm, endMm) < ModellingMath.MinEdgeLengthMm)
            {
                error = "Start and end points are too close (< 1.2 mm).";
                return false;
            }

            bool zFirst = string.Equals(order?.Trim(), "z_first", StringComparison.OrdinalIgnoreCase);

            var candidates = new List<(string Strategy, List<Vec3Mm> Points)>();

            // Candidate 1: direct single axis-aligned leg if two coordinates match
            int diffAxes = (Math.Abs(endMm.X - startMm.X) >= 1.0 ? 1 : 0) +
                           (Math.Abs(endMm.Y - startMm.Y) >= 1.0 ? 1 : 0) +
                           (Math.Abs(endMm.Z - startMm.Z) >= 1.0 ? 1 : 0);
            if (diffAxes == 1)
            {
                candidates.Add(("direct", new List<Vec3Mm> { startMm, endMm }));
            }

            // Build primary and alternate orthogonal candidates (<= 3 legs)
            var xyFirst = new List<(string, List<Vec3Mm>)>
            {
                ("xy_first_x_y_z", CollapseCollinear(new[]
                {
                    startMm,
                    new Vec3Mm(endMm.X, startMm.Y, startMm.Z),
                    new Vec3Mm(endMm.X, endMm.Y, startMm.Z),
                    endMm
                })),
                ("xy_first_y_x_z", CollapseCollinear(new[]
                {
                    startMm,
                    new Vec3Mm(startMm.X, endMm.Y, startMm.Z),
                    new Vec3Mm(endMm.X, endMm.Y, startMm.Z),
                    endMm
                }))
            };

            var zFirstList = new List<(string, List<Vec3Mm>)>
            {
                ("z_first_z_x_y", CollapseCollinear(new[]
                {
                    startMm,
                    new Vec3Mm(startMm.X, startMm.Y, endMm.Z),
                    new Vec3Mm(endMm.X, startMm.Y, endMm.Z),
                    endMm
                })),
                ("z_first_z_y_x", CollapseCollinear(new[]
                {
                    startMm,
                    new Vec3Mm(startMm.X, startMm.Y, endMm.Z),
                    new Vec3Mm(startMm.X, endMm.Y, endMm.Z),
                    endMm
                }))
            };

            if (zFirst)
            {
                candidates.AddRange(zFirstList);
                candidates.AddRange(xyFirst);
            }
            else
            {
                candidates.AddRange(xyFirst);
                candidates.AddRange(zFirstList);
            }

            List<BboxMm> expandedObstacles = obstacles == null
                ? new List<BboxMm>()
                : obstacles.Where(b => b != null).Select(b => ViewMath.ExpandBbox(b, clearanceMm)).ToList();

            foreach (var (strategy, pts) in candidates)
            {
                if (pts.Count < 2 || pts.Count > 4) continue; // at most 3 legs
                if (PathHasShortLeg(pts, ModellingMath.MinEdgeLengthMm)) continue;
                if (PathHitsAnyObstacle(pts, expandedObstacles)) continue;

                double totalLen = 0.0;
                for (int i = 0; i < pts.Count - 1; i++)
                    totalLen += Distance3D(pts[i], pts[i + 1]);

                plan = new OrthogonalRoutePlan
                {
                    PointsMm = pts,
                    TotalLengthMm = Math.Round(totalLen, 2),
                    Strategy = strategy
                };
                return true;
            }

            error = $"All orthogonal 3-leg candidate routes between start and end collide with existing elements (clearance {clearanceMm} mm).";
            return false;
        }

        /// <summary>
        /// Looks up default support spacing (mm) from a size-sorted spacing table.
        /// </summary>
        public static double LookupSupportSpacingMm(double sizeMm, bool isDuct, IReadOnlyList<SupportSpacingRule> customTable = null)
        {
            IReadOnlyList<SupportSpacingRule> table = (customTable != null && customTable.Count > 0)
                ? customTable
                : (isDuct ? DefaultDuctSpacingTable : DefaultPipeSpacingTable);

            foreach (SupportSpacingRule rule in table.OrderBy(r => r.MaxSizeMm))
            {
                if (sizeMm <= rule.MaxSizeMm)
                    return rule.SpacingMm;
            }

            return table[table.Count - 1].SpacingMm;
        }

        /// <summary>
        /// Computes 3D support hanger points along a linear MEP segment, skipping exclusion zones near
        /// ends (fittings/reducers/transitions) and any mid-run exclusion intervals.
        /// </summary>
        public static List<Vec3Mm> ComputeSupportPositions(
            Vec3Mm startMm,
            Vec3Mm endMm,
            double spacingMm,
            double endExclusionMm = 300.0,
            IReadOnlyList<IntervalMm> extraExclusions = null)
        {
            var points = new List<Vec3Mm>();
            if (spacingMm <= 1.0) return points;
            if (endExclusionMm < 0.0) endExclusionMm = 0.0;

            double totalLen = Distance3D(startMm, endMm);
            if (totalLen <= endExclusionMm * 2.0 + 1.0)
                return points;

            double firstDist = Math.Max(endExclusionMm, Math.Min(spacingMm * 0.5, totalLen - endExclusionMm));
            double maxDist = totalLen - endExclusionMm;

            for (double d = firstDist; d <= maxDist + 1e-6; d += spacingMm)
            {
                bool excluded = false;
                if (extraExclusions != null)
                {
                    for (int i = 0; i < extraExclusions.Count; i++)
                    {
                        if (extraExclusions[i].Contains(d))
                        {
                            excluded = true;
                            break;
                        }
                    }
                }

                if (excluded) continue;

                double t = d / totalLen;
                points.Add(new Vec3Mm(
                    startMm.X + (endMm.X - startMm.X) * t,
                    startMm.Y + (endMm.Y - startMm.Y) * t,
                    startMm.Z + (endMm.Z - startMm.Z) * t));
            }

            return points;
        }

        /// <summary>
        /// Exact 3D line-segment vs axis-aligned bounding box intersection (Kay-Kajiya slab method).
        /// </summary>
        public static bool SegmentIntersectsAabb(Vec3Mm p0, Vec3Mm p1, BboxMm box)
        {
            double tMin = 0.0;
            double tMax = 1.0;

            if (!ClipAxis(p0.X, p1.X - p0.X, box.Min.X, box.Max.X, ref tMin, ref tMax)) return false;
            if (!ClipAxis(p0.Y, p1.Y - p0.Y, box.Min.Y, box.Max.Y, ref tMin, ref tMax)) return false;
            if (!ClipAxis(p0.Z, p1.Z - p0.Z, box.Min.Z, box.Max.Z, ref tMin, ref tMax)) return false;
            return tMax >= tMin;
        }

        private static bool ClipAxis(double origin, double dir, double minB, double maxB, ref double tMin, ref double tMax)
        {
            if (Math.Abs(dir) < 1e-9)
                return origin >= minB && origin <= maxB;

            double inv = 1.0 / dir;
            double t1 = (minB - origin) * inv;
            double t2 = (maxB - origin) * inv;
            if (t1 > t2) { double tmp = t1; t1 = t2; t2 = tmp; }

            if (t1 > tMin) tMin = t1;
            if (t2 < tMax) tMax = t2;
            return tMin <= tMax;
        }

        private static bool PathHitsAnyObstacle(List<Vec3Mm> pts, List<BboxMm> obstacles)
        {
            if (obstacles == null || obstacles.Count == 0) return false;
            for (int i = 0; i < pts.Count - 1; i++)
            {
                for (int j = 0; j < obstacles.Count; j++)
                {
                    if (SegmentIntersectsAabb(pts[i], pts[i + 1], obstacles[j]))
                        return true;
                }
            }
            return false;
        }

        private static bool PathHasShortLeg(List<Vec3Mm> pts, double minLegMm)
        {
            for (int i = 0; i < pts.Count - 1; i++)
            {
                if (Distance3D(pts[i], pts[i + 1]) < minLegMm)
                    return true;
            }
            return false;
        }

        private static List<Vec3Mm> CollapseCollinear(IEnumerable<Vec3Mm> raw)
        {
            var dedup = new List<Vec3Mm>();
            foreach (Vec3Mm p in raw)
            {
                if (dedup.Count == 0 || Distance3D(dedup[dedup.Count - 1], p) >= 1.0)
                    dedup.Add(p);
            }

            if (dedup.Count <= 2) return dedup;

            var clean = new List<Vec3Mm> { dedup[0] };
            for (int i = 1; i < dedup.Count - 1; i++)
            {
                Vec3Mm d1 = Normalize(dedup[i], clean[clean.Count - 1]);
                Vec3Mm d2 = Normalize(dedup[i + 1], dedup[i]);
                double dot = d1.X * d2.X + d1.Y * d2.Y + d1.Z * d2.Z;
                if (dot < 0.9999)
                    clean.Add(dedup[i]);
            }
            clean.Add(dedup[dedup.Count - 1]);
            return clean;
        }

        private static double Distance3D(Vec3Mm a, Vec3Mm b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static Vec3Mm Normalize(Vec3Mm to, Vec3Mm from)
        {
            double dx = to.X - from.X, dy = to.Y - from.Y, dz = to.Z - from.Z;
            double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (len < 1e-9) return new Vec3Mm(0, 0, 0);
            return new Vec3Mm(dx / len, dy / len, dz / len);
        }

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}
