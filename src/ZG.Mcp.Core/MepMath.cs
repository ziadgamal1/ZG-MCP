using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ZG.Mcp.Core
{
    public enum MepShapeKind
    {
        Round,
        Rectangular,
        Oval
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
        public double StartGapMm { get; set; }
        public double EndGapMm { get; set; }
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

        public const double AxisSnapThresholdMm = 25.0;
        private const double MmPerInch = 25.4;

        private enum ParsedUnitKind
        {
            None,
            Mm,
            InchQuote,
            InchWord
        }

        /// <summary>
        /// Parses MEP size strings in mm or imperial inches, e.g. "Ø100", "DN100", "100", "100mm",
        /// "300x200", "300×200 mm", "12\"x10\"", "12x10in", "6\"", "1/2\"", "1 1/2\"".
        /// Bare numbers stay mm. Mixed units (e.g. "300x10\"") are rejected.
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

            string raw = input.Trim();

            // Rectangular WxH ("300x200", "300×200 mm", "12\"x10\"", "12x10in")
            char[] separators = { 'x', 'X', '\u00D7', '*' };
            int sepIdx = raw.IndexOfAny(separators);
            if (sepIdx >= 0)
            {
                string leftRaw = raw.Substring(0, sepIdx).Trim();
                string rightRaw = raw.Substring(sepIdx + 1).Trim();
                if (rightRaw.IndexOfAny(separators) >= 0)
                {
                    error = $"Invalid rectangular size '{input}'. Expected two dimensions like '300x200' or '12\"x10\"'.";
                    return false;
                }

                ParsedUnitKind leftUnit = StripTrailingUnit(leftRaw, out string leftNum);
                ParsedUnitKind rightUnit = StripTrailingUnit(rightRaw, out string rightNum);

                bool isInch;
                if (leftUnit == ParsedUnitKind.None && rightUnit == ParsedUnitKind.None)
                {
                    isInch = false;
                }
                else if (leftUnit == ParsedUnitKind.None && rightUnit == ParsedUnitKind.Mm)
                {
                    isInch = false; // e.g. "400×250 mm"
                }
                else if (leftUnit == ParsedUnitKind.None && rightUnit == ParsedUnitKind.InchWord)
                {
                    isInch = true; // e.g. "12x10in" or "12 x 10 in"
                }
                else if (leftUnit == ParsedUnitKind.Mm && rightUnit == ParsedUnitKind.Mm)
                {
                    isInch = false; // e.g. "300mm x 200mm"
                }
                else if (IsInchUnit(leftUnit) && IsInchUnit(rightUnit))
                {
                    isInch = true; // e.g. "12\"x10\"" or "12in x 10in"
                }
                else
                {
                    error = $"Mixed or inconsistent units in size '{input}'. Use either mm on both sides (e.g. '300x200') or inches on both sides (e.g. '12\"x10\"' or '12x10in').";
                    return false;
                }

                if (!TryParsePositiveDimension(leftNum, isInch, out double wMm) ||
                    !TryParsePositiveDimension(rightNum, isInch, out double hMm) ||
                    wMm <= 1.0 || hMm <= 1.0)
                {
                    error = $"Invalid rectangular size '{input}'. Expected e.g. '300x200', '12\"x10\"', or '12x10in'.";
                    return false;
                }

                spec = new MepSizeSpec
                {
                    Shape = MepShapeKind.Rectangular,
                    WidthMm = wMm,
                    HeightMm = hMm
                };
                return true;
            }

            // Round diameter ("Ø100", "DN100", "100", "6\"", "1/2\"", "1 1/2\"", "6in")
            string roundStr = raw;
            bool isDnMetric = false;
            if (roundStr.StartsWith("\u00D8", StringComparison.Ordinal) ||
                roundStr.StartsWith("\u00F8", StringComparison.Ordinal) ||
                roundStr.StartsWith("\u2300", StringComparison.Ordinal))
            {
                roundStr = roundStr.Substring(1).Trim();
            }
            else if (roundStr.StartsWith("DN", StringComparison.OrdinalIgnoreCase))
            {
                isDnMetric = true;
                roundStr = roundStr.Substring(2).Trim();
            }
            else if (roundStr.StartsWith("D", StringComparison.OrdinalIgnoreCase) && roundStr.Length > 1 && char.IsDigit(roundStr[1]))
            {
                roundStr = roundStr.Substring(1).Trim();
            }

            ParsedUnitKind unit = StripTrailingUnit(roundStr, out string diaNum);
            bool roundInch = IsInchUnit(unit);
            if (isDnMetric && roundInch)
            {
                error = $"Mixed units in size '{input}': DN is metric and cannot be combined with inches.";
                return false;
            }

            if (!TryParsePositiveDimension(diaNum, roundInch, out double diaMm) || diaMm <= 1.0)
            {
                error = $"Invalid round size '{input}'. Expected e.g. 'Ø100', 'DN100', '100', '6\"', or '1 1/2\"'.";
                return false;
            }

            spec = new MepSizeSpec
            {
                Shape = MepShapeKind.Round,
                DiameterMm = diaMm
            };
            return true;
        }

        private static bool IsInchUnit(ParsedUnitKind u) => u == ParsedUnitKind.InchQuote || u == ParsedUnitKind.InchWord;

        private static ParsedUnitKind StripTrailingUnit(string s, out string numberPart)
        {
            string trimmed = s.Trim();
            if (trimmed.EndsWith("\"", StringComparison.Ordinal) || trimmed.EndsWith("\u2033", StringComparison.Ordinal))
            {
                numberPart = trimmed.Substring(0, trimmed.Length - 1).Trim();
                return ParsedUnitKind.InchQuote;
            }
            if (trimmed.EndsWith("inches", StringComparison.OrdinalIgnoreCase))
            {
                numberPart = trimmed.Substring(0, trimmed.Length - 6).Trim();
                return ParsedUnitKind.InchWord;
            }
            if (trimmed.EndsWith("inch", StringComparison.OrdinalIgnoreCase))
            {
                numberPart = trimmed.Substring(0, trimmed.Length - 4).Trim();
                return ParsedUnitKind.InchWord;
            }
            if (trimmed.EndsWith("in", StringComparison.OrdinalIgnoreCase))
            {
                numberPart = trimmed.Substring(0, trimmed.Length - 2).Trim();
                return ParsedUnitKind.InchWord;
            }
            if (trimmed.EndsWith("mm", StringComparison.OrdinalIgnoreCase))
            {
                numberPart = trimmed.Substring(0, trimmed.Length - 2).Trim();
                return ParsedUnitKind.Mm;
            }

            numberPart = trimmed;
            return ParsedUnitKind.None;
        }

        private static bool TryParsePositiveDimension(string numStr, bool isInch, out double valueMm)
        {
            valueMm = 0.0;
            if (string.IsNullOrWhiteSpace(numStr)) return false;

            string s = numStr.Trim();
            double rawVal;

            if (isInch && s.IndexOf('/') >= 0)
            {
                if (!TryParseImperialFraction(s, out rawVal))
                    return false;
            }
            else
            {
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out rawVal))
                    return false;
            }

            if (double.IsNaN(rawVal) || double.IsInfinity(rawVal) || rawVal <= 0.0)
                return false;

            valueMm = isInch ? Math.Round(rawVal * MmPerInch, 4) : rawVal;
            return true;
        }

        private static bool TryParseImperialFraction(string s, out double inches)
        {
            inches = 0.0;
            // Supports "1/2", "1 1/2", "1-1/2"
            string normalized = s.Trim();
            double whole = 0.0;
            string fracPart = normalized;

            int sep = normalized.IndexOf(' ');
            if (sep < 0)
                sep = normalized.IndexOf('-');

            if (sep > 0)
            {
                string wholeStr = normalized.Substring(0, sep).Trim();
                fracPart = normalized.Substring(sep + 1).Trim();
                if (!double.TryParse(wholeStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out whole) || whole < 0.0)
                    return false;
            }

            string[] parts = fracPart.Split('/');
            if (parts.Length != 2) return false;

            if (!double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double num) ||
                !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double den))
                return false;

            if (num <= 0.0 || den <= 0.0) return false;

            inches = whole + (num / den);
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
        /// Axis offsets strictly under 25 mm are snapped to the start axis so no tiny legs are created.
        /// </summary>
        public static bool TryPlanOrthogonalRoute(
            Vec3Mm startMm,
            Vec3Mm endMm,
            string order,
            double clearanceMm,
            IReadOnlyList<BboxMm> obstacles,
            out OrthogonalRoutePlan plan,
            out string error,
            double minElbowLegMm = 0.0)
        {
            plan = null;
            error = null;

            if (clearanceMm < 0.0 || double.IsNaN(clearanceMm) || double.IsInfinity(clearanceMm))
            {
                error = "clearanceMm must be >= 0.";
                return false;
            }

            double dx = Math.Abs(endMm.X - startMm.X);
            double dy = Math.Abs(endMm.Y - startMm.Y);
            double dz = Math.Abs(endMm.Z - startMm.Z);

            // Snap axis offsets under 25 mm to start so we never generate zero or tiny legs.
            double effX = dx < AxisSnapThresholdMm ? startMm.X : endMm.X;
            double effY = dy < AxisSnapThresholdMm ? startMm.Y : endMm.Y;
            double effZ = dz < AxisSnapThresholdMm ? startMm.Z : endMm.Z;
            var effectiveEnd = new Vec3Mm(effX, effY, effZ);

            int activeAxes = (dx >= AxisSnapThresholdMm ? 1 : 0) +
                             (dy >= AxisSnapThresholdMm ? 1 : 0) +
                             (dz >= AxisSnapThresholdMm ? 1 : 0);

            if (activeAxes == 0)
            {
                error = $"Start and end points differ by less than {AxisSnapThresholdMm} mm on every axis (dx={Math.Round(dx, 1)}, dy={Math.Round(dy, 1)}, dz={Math.Round(dz, 1)} mm); no valid orthogonal route leg can be built.";
                return false;
            }

            double endGapMm = Math.Round(Distance3D(effectiveEnd, endMm), 3);
            bool zFirst = string.Equals(order?.Trim(), "z_first", StringComparison.OrdinalIgnoreCase);

            var candidates = new List<(string Strategy, List<Vec3Mm> Points)>();

            if (activeAxes == 1)
            {
                candidates.Add(("direct", new List<Vec3Mm> { startMm, effectiveEnd }));
            }
            else
            {
                var xyFirst = new List<(string, List<Vec3Mm>)>
                {
                    ("xy_first_x_y_z", CollapseCollinear(new[]
                    {
                        startMm,
                        new Vec3Mm(effectiveEnd.X, startMm.Y, startMm.Z),
                        new Vec3Mm(effectiveEnd.X, effectiveEnd.Y, startMm.Z),
                        effectiveEnd
                    })),
                    ("xy_first_y_x_z", CollapseCollinear(new[]
                    {
                        startMm,
                        new Vec3Mm(startMm.X, effectiveEnd.Y, startMm.Z),
                        new Vec3Mm(effectiveEnd.X, effectiveEnd.Y, startMm.Z),
                        effectiveEnd
                    }))
                };

                var zFirstList = new List<(string, List<Vec3Mm>)>
                {
                    ("z_first_z_x_y", CollapseCollinear(new[]
                    {
                        startMm,
                        new Vec3Mm(startMm.X, startMm.Y, effectiveEnd.Z),
                        new Vec3Mm(effectiveEnd.X, startMm.Y, effectiveEnd.Z),
                        effectiveEnd
                    })),
                    ("z_first_z_y_x", CollapseCollinear(new[]
                    {
                        startMm,
                        new Vec3Mm(startMm.X, startMm.Y, effectiveEnd.Z),
                        new Vec3Mm(startMm.X, effectiveEnd.Y, effectiveEnd.Z),
                        effectiveEnd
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
            }

            List<BboxMm> expandedObstacles = obstacles == null
                ? new List<BboxMm>()
                : obstacles.Where(b => b != null).Select(b => ViewMath.ExpandBbox(b, clearanceMm)).ToList();

            double shortestRejectedLegMm = double.MaxValue;
            double requiredElbowLegMm = Math.Max(AxisSnapThresholdMm, minElbowLegMm);
            bool anyBlockedByObstacle = false;

            foreach (var (strategy, pts) in candidates)
            {
                if (pts.Count < 2 || pts.Count > 4) continue; // at most 3 legs

                double minRequired = pts.Count > 2 ? requiredElbowLegMm : AxisSnapThresholdMm;
                double minLeg = FindShortestLegMm(pts);
                if (minLeg < minRequired - 1e-6)
                {
                    if (minLeg < shortestRejectedLegMm)
                        shortestRejectedLegMm = minLeg;
                    continue;
                }

                if (PathHitsAnyObstacle(pts, expandedObstacles))
                {
                    anyBlockedByObstacle = true;
                    continue;
                }

                double totalLen = 0.0;
                for (int i = 0; i < pts.Count - 1; i++)
                    totalLen += Distance3D(pts[i], pts[i + 1]);

                plan = new OrthogonalRoutePlan
                {
                    PointsMm = pts,
                    TotalLengthMm = Math.Round(totalLen, 2),
                    Strategy = strategy,
                    StartGapMm = 0.0,
                    EndGapMm = endGapMm
                };
                return true;
            }

            if (!anyBlockedByObstacle && shortestRejectedLegMm < double.MaxValue)
            {
                error = $"Shortest route leg ({Math.Round(shortestRejectedLegMm, 1)} mm) is shorter than the minimum length required for an elbow ({Math.Round(requiredElbowLegMm, 1)} mm).";
                return false;
            }

            error = $"All orthogonal 3-leg candidate routes between start and end collide with existing elements (clearance {clearanceMm} mm).";
            return false;
        }

        private static double FindShortestLegMm(List<Vec3Mm> pts)
        {
            double shortest = double.MaxValue;
            for (int i = 0; i < pts.Count - 1; i++)
            {
                double len = Distance3D(pts[i], pts[i + 1]);
                if (len < shortest) shortest = len;
            }
            return shortest;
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
