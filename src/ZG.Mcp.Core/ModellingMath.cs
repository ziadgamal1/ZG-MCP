using System;
using System.Collections.Generic;
using System.Linq;

namespace ZG.Mcp.Core
{
    public readonly struct Point2Mm
    {
        public double X { get; }
        public double Y { get; }

        public Point2Mm(double x, double y)
        {
            X = x;
            Y = y;
        }
    }

    public sealed class LineSegmentMm
    {
        public Vec3Mm Start { get; }
        public Vec3Mm End { get; }
        public double LengthMm { get; }

        public LineSegmentMm(Vec3Mm start, Vec3Mm end, double lengthMm)
        {
            Start = start;
            End = end;
            LengthMm = lengthMm;
        }
    }

    public enum ParameterValueSpec
    {
        LengthMm,
        AreaSqM,
        VolumeCuM,
        AngleDeg,
        SlopeDeg,
        RawDouble
    }

    /// <summary>
    /// Pure Revit-free geometry, validation, batching, unit-spec conversion, and fuzzy-name helpers for Z2.
    /// </summary>
    public static class ModellingMath
    {
        public const int MaxWriteBatchSize = 500;
        public const double MinEdgeLengthMm = 1.2; // Safe margin above Revit ShortCurveTolerance (~0.78 mm)

        public static bool TryValidateBatchCount(int count, string itemLabel, out string error, out string fix)
        {
            error = null;
            fix = null;
            if (count <= MaxWriteBatchSize)
                return true;

            error = $"Requested {count} {itemLabel}, which exceeds the maximum of {MaxWriteBatchSize} elements per write call.";
            fix = $"Split the request into batches of at most {MaxWriteBatchSize} elements.";
            return false;
        }

        /// <summary>
        /// Splits a wall polyline into consecutive segments, optionally closing back to the first point.
        /// Validates that every segment is >= MinEdgeLengthMm (default 1.2 mm; minimum allowed 1.0 mm).
        /// </summary>
        public static bool TrySegmentPolyline(
            IReadOnlyList<Vec3Mm> points,
            bool closed,
            out List<LineSegmentMm> segments,
            out string error,
            double minEdgeMm = 1.0)
        {
            segments = null;
            error = null;

            if (points == null || points.Count < 2)
            {
                error = "Polyline requires at least 2 points.";
                return false;
            }

            if (closed && points.Count < 3)
            {
                error = "A closed polyline requires at least 3 distinct points.";
                return false;
            }

            var clean = new List<Vec3Mm>(points);
            // If caller already repeated the first point at the end, avoid a zero-length closing segment.
            if (closed && clean.Count >= 3 && Distance2D(clean[0], clean[clean.Count - 1]) < 1e-6)
            {
                clean.RemoveAt(clean.Count - 1);
                if (clean.Count < 3)
                {
                    error = "A closed polyline requires at least 3 distinct points.";
                    return false;
                }
            }

            int segCount = closed ? clean.Count : clean.Count - 1;
            var result = new List<LineSegmentMm>(segCount);

            for (int i = 0; i < segCount; i++)
            {
                Vec3Mm a = clean[i];
                Vec3Mm b = clean[(i + 1) % clean.Count];
                double len = Distance2D(a, b);
                if (double.IsNaN(len) || double.IsInfinity(len) || len < minEdgeMm)
                {
                    error = $"Polyline segment {i} is shorter than {minEdgeMm} mm (length {Math.Round(len, 3)} mm).";
                    return false;
                }
                result.Add(new LineSegmentMm(a, b, len));
            }

            segments = result;
            return true;
        }

        /// <summary>
        /// Validates a closed 2D polygon loop (at least 3 vertices, every edge >= minEdgeMm,
        /// non-zero area, and no self-intersecting edges). Returns normalized open vertex ring.
        /// </summary>
        public static bool TryValidateClosedPolygon(
            IReadOnlyList<Vec3Mm> rawPoints,
            out List<Vec3Mm> normalizedLoop,
            out string error,
            double minEdgeMm = 1.0)
        {
            normalizedLoop = null;
            error = null;

            if (rawPoints == null || rawPoints.Count < 3)
            {
                error = "Polygon requires at least 3 points.";
                return false;
            }

            var pts = new List<Vec3Mm>(rawPoints);
            if (pts.Count >= 4 && Distance2D(pts[0], pts[pts.Count - 1]) < 1e-6)
            {
                pts.RemoveAt(pts.Count - 1);
            }

            if (pts.Count < 3)
            {
                error = "Polygon requires at least 3 distinct points.";
                return false;
            }

            int n = pts.Count;
            for (int i = 0; i < n; i++)
            {
                Vec3Mm a = pts[i];
                Vec3Mm b = pts[(i + 1) % n];
                double len = Distance2D(a, b);
                if (double.IsNaN(len) || double.IsInfinity(len) || len < minEdgeMm)
                {
                    error = $"Polygon edge {i} is shorter than {minEdgeMm} mm (length {Math.Round(len, 3)} mm).";
                    return false;
                }
            }

            // Check non-adjacent edge intersections first (symmetric bowties have signed area 0)
            for (int i = 0; i < n; i++)
            {
                Vec3Mm a1 = pts[i];
                Vec3Mm a2 = pts[(i + 1) % n];
                for (int j = i + 2; j < n; j++)
                {
                    if (i == 0 && j == n - 1) continue; // adjacent across wrap
                    Vec3Mm b1 = pts[j];
                    Vec3Mm b2 = pts[(j + 1) % n];
                    if (SegmentsIntersect2D(a1, a2, b1, b2))
                    {
                        error = $"Polygon self-intersects between edge {i} and edge {j}.";
                        return false;
                    }
                }
            }

            double area2 = Math.Abs(SignedArea2(pts));
            if (area2 < 1.0)
            {
                error = "Polygon has near-zero area (collinear points).";
                return false;
            }

            normalizedLoop = pts;
            return true;
        }

        /// <summary>
        /// Validates an outer polygon and optional hole loops: each hole must be valid, strictly inside
        /// the outer polygon, and not intersect the outer boundary or other holes.
        /// </summary>
        public static bool TryValidatePolygonWithHoles(
            IReadOnlyList<Vec3Mm> outerPoints,
            IReadOnlyList<IReadOnlyList<Vec3Mm>> holes,
            out List<Vec3Mm> normalizedOuter,
            out List<List<Vec3Mm>> normalizedHoles,
            out string error,
            double minEdgeMm = 1.0)
        {
            normalizedOuter = null;
            normalizedHoles = new List<List<Vec3Mm>>();
            error = null;

            if (!TryValidateClosedPolygon(outerPoints, out normalizedOuter, out error, minEdgeMm))
                return false;

            if (holes == null || holes.Count == 0)
                return true;

            for (int h = 0; h < holes.Count; h++)
            {
                if (!TryValidateClosedPolygon(holes[h], out List<Vec3Mm> holeLoop, out string holeErr, minEdgeMm))
                {
                    error = $"Hole {h}: {holeErr}";
                    return false;
                }

                // Every hole vertex must lie strictly inside the outer polygon, and no hole edge may cross the outer boundary.
                foreach (Vec3Mm v in holeLoop)
                {
                    if (!IsPointInPolygon2D(v.X, v.Y, normalizedOuter))
                    {
                        error = $"Hole {h} has a vertex ({v.X}, {v.Y}) outside the outer boundary.";
                        return false;
                    }
                }

                if (LoopsIntersect2D(normalizedOuter, holeLoop))
                {
                    error = $"Hole {h} intersects the outer boundary.";
                    return false;
                }

                for (int prev = 0; prev < normalizedHoles.Count; prev++)
                {
                    if (LoopsIntersect2D(normalizedHoles[prev], holeLoop))
                    {
                        error = $"Hole {h} intersects hole {prev}.";
                        return false;
                    }
                }

                normalizedHoles.Add(holeLoop);
            }

            return true;
        }

        /// <summary>
        /// Resolves per-edge roof slopes in degrees to Revit rise/run (tan(angle)) values.
        /// Accepts either uniform slope (empty/null edgeSlopesDeg + defaultSlopeDeg) or exact edgeCount slopes.
        /// </summary>
        public static bool TryResolveRoofSlopes(
            int edgeCount,
            IReadOnlyList<double> edgeSlopesDeg,
            double? defaultSlopeDeg,
            out double[] slopesRiseOverRun,
            out bool[] definesSlope,
            out string error)
        {
            slopesRiseOverRun = null;
            definesSlope = null;
            error = null;

            if (edgeCount < 3)
            {
                error = "Roof footprint must have at least 3 edges.";
                return false;
            }

            double[] degs = new double[edgeCount];
            if (edgeSlopesDeg != null && edgeSlopesDeg.Count > 0)
            {
                if (edgeSlopesDeg.Count != edgeCount)
                {
                    error = $"edgeSlopesDeg length ({edgeSlopesDeg.Count}) must match footprint edge count ({edgeCount}).";
                    return false;
                }
                for (int i = 0; i < edgeCount; i++) degs[i] = edgeSlopesDeg[i];
            }
            else if (defaultSlopeDeg.HasValue)
            {
                for (int i = 0; i < edgeCount; i++) degs[i] = defaultSlopeDeg.Value;
            }

            slopesRiseOverRun = new double[edgeCount];
            definesSlope = new bool[edgeCount];

            for (int i = 0; i < edgeCount; i++)
            {
                double d = degs[i];
                if (double.IsNaN(d) || double.IsInfinity(d) || d < 0.0 || d >= 85.0)
                {
                    error = $"Roof slope on edge {i} ({d} deg) must be in [0, 85) degrees.";
                    return false;
                }

                if (d > 1e-6)
                {
                    definesSlope[i] = true;
                    slopesRiseOverRun[i] = Math.Tan(UnitConverter.DegreesToRadians(d));
                }
                else
                {
                    definesSlope[i] = false;
                    slopesRiseOverRun[i] = 0.0;
                }
            }

            return true;
        }

        /// <summary>
        /// Computes translation offsets (mm) for copies 1..(count-1) in a linear array.
        /// </summary>
        public static bool TryComputeLinearArrayOffsets(
            int count,
            Vec3Mm spacingMm,
            out List<Vec3Mm> offsetsMm,
            out string error)
        {
            offsetsMm = null;
            error = null;

            if (count < 2)
            {
                error = "Linear array 'count' must be at least 2 (original + 1 copy).";
                return false;
            }
            if (count > MaxWriteBatchSize)
            {
                error = $"Linear array count ({count}) exceeds max batch size ({MaxWriteBatchSize}).";
                return false;
            }

            double stepLen = Math.Sqrt(spacingMm.X * spacingMm.X + spacingMm.Y * spacingMm.Y + spacingMm.Z * spacingMm.Z);
            if (double.IsNaN(stepLen) || double.IsInfinity(stepLen) || stepLen < 0.1)
            {
                error = "Linear array spacing vector must be non-zero (>= 0.1 mm).";
                return false;
            }

            offsetsMm = new List<Vec3Mm>(count - 1);
            for (int i = 1; i < count; i++)
            {
                offsetsMm.Add(new Vec3Mm(spacingMm.X * i, spacingMm.Y * i, spacingMm.Z * i));
            }
            return true;
        }

        /// <summary>
        /// Converts an external user-supplied numeric parameter value (mm, m², m³, deg) to Revit internal units.
        /// </summary>
        public static double ConvertParameterDisplayToInternal(double displayValue, ParameterValueSpec spec)
        {
            switch (spec)
            {
                case ParameterValueSpec.LengthMm:
                    return UnitConverter.MmToFeet(displayValue);
                case ParameterValueSpec.AreaSqM:
                    return displayValue / UnitConverter.SqMetersPerSqFoot;
                case ParameterValueSpec.VolumeCuM:
                    return displayValue / UnitConverter.CuMetersPerCuFoot;
                case ParameterValueSpec.AngleDeg:
                    return UnitConverter.DegreesToRadians(displayValue);
                case ParameterValueSpec.SlopeDeg:
                    return Math.Tan(UnitConverter.DegreesToRadians(displayValue));
                default:
                    return displayValue;
            }
        }

        /// <summary>
        /// Returns up to maxSuggestions closest existing names using substring + Levenshtein distance
        /// so missing level/type error messages help agents self-correct.
        /// </summary>
        public static List<string> FindClosestNames(string query, IEnumerable<string> candidates, int maxSuggestions = 5)
        {
            if (candidates == null) return new List<string>();
            var distinct = candidates
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (distinct.Count == 0) return new List<string>();
            if (string.IsNullOrWhiteSpace(query))
                return distinct.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).Take(maxSuggestions).ToList();

            string q = query.Trim().ToLowerInvariant();
            return distinct
                .Select(c =>
                {
                    string cl = c.ToLowerInvariant();
                    int score = LevenshteinDistance(q, cl);
                    if (cl.Contains(q) || q.Contains(cl))
                        score -= 100; // strongly boost substring matches
                    return new { Name = c, Score = score };
                })
                .OrderBy(x => x.Score)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Take(maxSuggestions)
                .Select(x => x.Name)
                .ToList();
        }

        public static bool IsPointInPolygon2D(double x, double y, IReadOnlyList<Vec3Mm> polygon)
        {
            bool inside = false;
            int n = polygon.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = polygon[i].X, yi = polygon[i].Y;
                double xj = polygon[j].X, yj = polygon[j].Y;

                bool intersect = ((yi > y) != (yj > y)) &&
                                 (x < (xj - xi) * (y - yi) / ((yj - yi) + 0.0) + xi);
                if (intersect) inside = !inside;
            }
            return inside;
        }

        private static double Distance2D(Vec3Mm a, Vec3Mm b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static double SignedArea2(IReadOnlyList<Vec3Mm> pts)
        {
            double sum = 0.0;
            int n = pts.Count;
            for (int i = 0; i < n; i++)
            {
                Vec3Mm a = pts[i];
                Vec3Mm b = pts[(i + 1) % n];
                sum += a.X * b.Y - b.X * a.Y;
            }
            return sum;
        }

        private static bool LoopsIntersect2D(IReadOnlyList<Vec3Mm> loopA, IReadOnlyList<Vec3Mm> loopB)
        {
            for (int i = 0; i < loopA.Count; i++)
            {
                Vec3Mm a1 = loopA[i];
                Vec3Mm a2 = loopA[(i + 1) % loopA.Count];
                for (int j = 0; j < loopB.Count; j++)
                {
                    Vec3Mm b1 = loopB[j];
                    Vec3Mm b2 = loopB[(j + 1) % loopB.Count];
                    if (SegmentsIntersect2D(a1, a2, b1, b2))
                        return true;
                }
            }
            return false;
        }

        private static bool SegmentsIntersect2D(Vec3Mm p1, Vec3Mm p2, Vec3Mm p3, Vec3Mm p4)
        {
            int o1 = Orientation(p1, p2, p3);
            int o2 = Orientation(p1, p2, p4);
            int o3 = Orientation(p3, p4, p1);
            int o4 = Orientation(p3, p4, p2);

            if (o1 != o2 && o3 != o4) return true;
            if (o1 == 0 && OnSegment(p1, p3, p2)) return true;
            if (o2 == 0 && OnSegment(p1, p4, p2)) return true;
            if (o3 == 0 && OnSegment(p3, p1, p4)) return true;
            if (o4 == 0 && OnSegment(p3, p2, p4)) return true;
            return false;
        }

        private static int Orientation(Vec3Mm a, Vec3Mm b, Vec3Mm c)
        {
            double val = (b.Y - a.Y) * (c.X - b.X) - (b.X - a.X) * (c.Y - b.Y);
            if (Math.Abs(val) < 1e-6) return 0;
            return val > 0 ? 1 : 2;
        }

        private static bool OnSegment(Vec3Mm a, Vec3Mm b, Vec3Mm c)
        {
            return b.X <= Math.Max(a.X, c.X) + 1e-6 && b.X >= Math.Min(a.X, c.X) - 1e-6 &&
                   b.Y <= Math.Max(a.Y, c.Y) + 1e-6 && b.Y >= Math.Min(a.Y, c.Y) - 1e-6;
        }

        private static int LevenshteinDistance(string a, string b)
        {
            int n = a.Length;
            int m = b.Length;
            var d = new int[n + 1, m + 1];
            for (int i = 0; i <= n; i++) d[i, 0] = i;
            for (int j = 0; j <= m; j++) d[0, j] = j;

            for (int i = 1; i <= n; i++)
            {
                for (int j = 1; j <= m; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    d[i, j] = Math.Min(
                        Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                        d[i - 1, j - 1] + cost);
                }
            }
            return d[n, m];
        }
    }
}
