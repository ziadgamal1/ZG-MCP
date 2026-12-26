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

    public readonly struct ElbowTakeoffEstimate
    {
        /// <summary>
        /// Absolute geometric lower bound for centerline-to-end takeoff: 0.5 * minCrossSection * tan(angle / 2).
        /// Any leg shorter than the sum of HardMinMm at its ends physically overlaps inside the bends.
        /// </summary>
        public double HardMinMm { get; }

        /// <summary>
        /// Nominal centerline-to-end takeoff estimate: 1.0 * inPlaneCrossSection * tan(angle / 2).
        /// Actual Revit elbow families vary (mitered, short-radius 1.0D, long-radius 1.5D), so lengths
        /// between HardMinMm and NominalMm are uncertain and should warn rather than refuse.
        /// </summary>
        public double NominalMm { get; }

        public bool IsUncertain => NominalMm > HardMinMm + 1e-6;

        public ElbowTakeoffEstimate(double hardMinMm, double nominalMm)
        {
            HardMinMm = Math.Max(0.0, hardMinMm);
            NominalMm = Math.Max(HardMinMm, nominalMm);
        }
    }

    public sealed class OrthogonalRoutePlan
    {
        public List<Vec3Mm> PointsMm { get; set; } = new List<Vec3Mm>();
        public int LegCount => Math.Max(0, PointsMm.Count - 1);
        public double TotalLengthMm { get; set; }
        public string Strategy { get; set; }
        public double StartGapMm { get; set; }
        public double EndGapMm { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class SupportSpacingRule
    {
        public double MaxSizeMm { get; set; }
        public double SpacingMm { get; set; }
    }

    public sealed class OpenConnectorInfo
    {
        public int ConnectorId { get; }
        public Vec3Mm Direction { get; }

        public OpenConnectorInfo(int connectorId, Vec3Mm direction)
        {
            ConnectorId = connectorId;
            Direction = direction;
        }
    }

    public sealed class TeePlanResult
    {
        public Vec3Mm FootPointMm { get; set; }
        public Vec3Mm BranchStartMm { get; set; }
        public Vec3Mm BranchEndMm { get; set; }
        public double BranchAngleDeg { get; set; }
        public double DistToHeaderStartMm { get; set; }
        public double DistToHeaderEndMm { get; set; }
        public double HeaderLengthMm { get; set; }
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
        public const double DoubleBackTurnThresholdDeg = 105.0;
        public const double DefaultMaxTeeAngleDeviationDeg = 5.0;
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

            double converted = isInch ? rawVal * MmPerInch : rawVal;
            if (double.IsNaN(converted) || double.IsInfinity(converted) || converted <= 0.0)
                return false;

            valueMm = isInch ? Math.Round(converted, 4) : converted;
            if (double.IsNaN(valueMm) || double.IsInfinity(valueMm) || valueMm <= 0.0)
                return false;

            return true;
        }

        private static bool TryParseImperialFraction(string s, out double inches)
        {
            inches = 0.0;
            // Supports whole-number fractions only: "1/2", "1 1/2", "1-1/2"
            string normalized = s.Trim();
            long whole = 0;
            string fracPart = normalized;

            int sep = normalized.IndexOf(' ');
            if (sep < 0)
                sep = normalized.IndexOf('-');

            if (sep > 0)
            {
                string wholeStr = normalized.Substring(0, sep).Trim();
                fracPart = normalized.Substring(sep + 1).Trim();
                if (!long.TryParse(wholeStr, NumberStyles.None, CultureInfo.InvariantCulture, out whole) || whole < 0)
                    return false;
            }

            string[] parts = fracPart.Split('/');
            if (parts.Length != 2) return false;

            string numStr = parts[0].Trim();
            string denStr = parts[1].Trim();
            if (!long.TryParse(numStr, NumberStyles.None, CultureInfo.InvariantCulture, out long num) ||
                !long.TryParse(denStr, NumberStyles.None, CultureInfo.InvariantCulture, out long den))
                return false;

            if (num <= 0 || den <= 0) return false;

            double value = whole + ((double)num / den);
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0)
                return false;

            inches = value;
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
        /// Estimates elbow centerline-to-end takeoff (mm) from MEP size and turn angle (deg).
        /// Rule:
        /// - Geometric lower bound (HardMinMm) = 0.5 * minCrossSection * tan(angle / 2), representing
        ///   a zero-inner-throat mitered bend; any shorter leg physically overlaps inside the bend.
        /// - Nominal estimate (NominalMm) = 1.0 * inPlaneCrossSection * tan(angle / 2), representing
        ///   a typical 1.0D radius elbow. Because actual loaded Revit families vary, lengths between
        ///   HardMinMm and NominalMm produce a warning and let Revit decide instead of refusing.
        /// </summary>
        public static ElbowTakeoffEstimate EstimateElbowTakeoff(
            MepSizeSpec size,
            double turnAngleDeg,
            bool? isVerticalTurn = null)
        {
            if (size == null || double.IsNaN(turnAngleDeg) || double.IsInfinity(turnAngleDeg) || turnAngleDeg <= 0.5)
                return new ElbowTakeoffEstimate(0.0, 0.0);

            double clampedAngle = Clamp(turnAngleDeg, 0.5, 135.0);
            double tanHalf = Math.Tan(UnitConverter.DegreesToRadians(clampedAngle) * 0.5);

            if (size.Shape == MepShapeKind.Round)
            {
                double d = Math.Max(0.0, size.DiameterMm);
                return new ElbowTakeoffEstimate(
                    Math.Round(0.5 * d * tanHalf, 2),
                    Math.Round(1.0 * d * tanHalf, 2));
            }

            double w = Math.Max(0.0, size.WidthMm);
            double h = Math.Max(0.0, size.HeightMm);
            double minDim = (w > 0 && h > 0) ? Math.Min(w, h) : Math.Max(w, h);
            double inPlaneDim = isVerticalTurn == true
                ? (h > 0 ? h : minDim)
                : (isVerticalTurn == false ? (w > 0 ? w : minDim) : Math.Max(w, h));

            return new ElbowTakeoffEstimate(
                Math.Round(0.5 * minDim * tanHalf, 2),
                Math.Round(1.0 * inPlaneDim * tanHalf, 2));
        }

        /// <summary>
        /// Predicts whether an orthogonal route between startMm and endMm requires at least one elbow
        /// (either an internal bend between axes or an elbow at either connector port).
        /// </summary>
        public static bool RouteNeedsElbow(Vec3Mm startMm, Vec3Mm endMm, Vec3Mm? startDirection = null, Vec3Mm? endDirection = null)
        {
            double dx = Math.Abs(endMm.X - startMm.X);
            double dy = Math.Abs(endMm.Y - startMm.Y);
            double dz = Math.Abs(endMm.Z - startMm.Z);

            int activeAxes = (dx >= AxisSnapThresholdMm ? 1 : 0) +
                             (dy >= AxisSnapThresholdMm ? 1 : 0) +
                             (dz >= AxisSnapThresholdMm ? 1 : 0);

            if (activeAxes >= 2)
                return true;

            if (activeAxes == 0)
                return false;

            var effectiveEnd = new Vec3Mm(
                dx < AxisSnapThresholdMm ? startMm.X : endMm.X,
                dy < AxisSnapThresholdMm ? startMm.Y : endMm.Y,
                dz < AxisSnapThresholdMm ? startMm.Z : endMm.Z);

            Vec3Mm legDir = Normalize(effectiveEnd, startMm);
            return ComputePortTurnAngleDeg(startDirection, legDir, isStartPort: true) > 11.5
                || ComputePortTurnAngleDeg(endDirection, legDir, isStartPort: false) > 11.5;
        }

        /// <summary>
        /// Plans a simple orthogonal route (at most 3 legs) between two 3D points with Z-first or XY-first
        /// priority and obstacle clearance checking against world bounding boxes (mm).
        /// Axis offsets strictly under 25 mm are snapped to the start axis so no tiny legs are created.
        /// Both ends of every leg (including elbows at start/end ports) are accounted for when checking
        /// elbow takeoff room. Uncertain estimates warn and let Revit decide instead of refusing.
        /// </summary>
        public static bool TryPlanOrthogonalRoute(
            Vec3Mm startMm,
            Vec3Mm endMm,
            string order,
            double clearanceMm,
            IReadOnlyList<BboxMm> obstacles,
            out OrthogonalRoutePlan plan,
            out string error,
            double minElbowLegMm = 0.0,
            MepSizeSpec size = null,
            Vec3Mm? startDirection = null,
            Vec3Mm? endDirection = null,
            IReadOnlyList<OpenConnectorInfo> startOtherOpenConnectors = null,
            IReadOnlyList<OpenConnectorInfo> endOtherOpenConnectors = null)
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

                var zMiddleList = new List<(string, List<Vec3Mm>)>
                {
                    ("x_z_y", CollapseCollinear(new[]
                    {
                        startMm,
                        new Vec3Mm(effectiveEnd.X, startMm.Y, startMm.Z),
                        new Vec3Mm(effectiveEnd.X, startMm.Y, effectiveEnd.Z),
                        effectiveEnd
                    })),
                    ("y_z_x", CollapseCollinear(new[]
                    {
                        startMm,
                        new Vec3Mm(startMm.X, effectiveEnd.Y, startMm.Z),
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

                candidates.AddRange(zMiddleList);
            }

            List<BboxMm> expandedObstacles = obstacles == null
                ? new List<BboxMm>()
                : obstacles.Where(b => b != null).Select(b => ViewMath.ExpandBbox(b, clearanceMm)).ToList();

            bool hasDoubleBack = false;
            string firstDoubleBackError = null;
            bool hasElbowRejection = false;
            double bestRejectedShortfall = double.MaxValue;
            double rejectedAvailableMm = 0.0;
            double rejectedNeededMm = 0.0;
            bool anyBlockedByObstacle = false;
            OrthogonalRoutePlan bestUncertainPlan = null;

            foreach (var (strategy, pts) in candidates)
            {
                if (pts.Count < 2 || pts.Count > 4) continue; // at most 3 legs

                if (!CheckCandidateDoubleBack(
                    pts,
                    startDirection,
                    endDirection,
                    startOtherOpenConnectors,
                    endOtherOpenConnectors,
                    out string doubleBackErr))
                {
                    hasDoubleBack = true;
                    if (firstDoubleBackError == null)
                        firstDoubleBackError = doubleBackErr;
                    continue;
                }

                if (!EvaluateCandidateElbowRoom(
                    pts,
                    size,
                    minElbowLegMm,
                    startDirection,
                    endDirection,
                    out double failedAvailMm,
                    out double failedNeededMm,
                    out List<string> candidateWarnings))
                {
                    hasElbowRejection = true;
                    double shortfall = failedNeededMm - failedAvailMm;
                    if (shortfall < bestRejectedShortfall)
                    {
                        bestRejectedShortfall = shortfall;
                        rejectedAvailableMm = failedAvailMm;
                        rejectedNeededMm = failedNeededMm;
                    }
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

                var candidatePlan = new OrthogonalRoutePlan
                {
                    PointsMm = pts,
                    TotalLengthMm = Math.Round(totalLen, 2),
                    Strategy = strategy,
                    StartGapMm = 0.0,
                    EndGapMm = endGapMm,
                    Warnings = candidateWarnings
                };

                if (candidateWarnings.Count == 0)
                {
                    plan = candidatePlan;
                    return true;
                }

                if (bestUncertainPlan == null)
                    bestUncertainPlan = candidatePlan;
            }

            if (bestUncertainPlan != null)
            {
                plan = bestUncertainPlan;
                return true;
            }

            if (!anyBlockedByObstacle && hasElbowRejection)
            {
                error = $"Insufficient elbow room: route leg has {Math.Round(rejectedAvailableMm, 1)} mm available, but at least {Math.Round(rejectedNeededMm, 1)} mm is needed for elbow takeoff.";
                return false;
            }

            if (!anyBlockedByObstacle && hasDoubleBack && !string.IsNullOrEmpty(firstDoubleBackError))
            {
                error = firstDoubleBackError;
                return false;
            }

            error = $"All orthogonal 3-leg candidate routes between start and end collide with existing elements (clearance {clearanceMm} mm).";
            return false;
        }

        public static OpenConnectorInfo FindOppositeOpenConnector(
            IReadOnlyList<OpenConnectorInfo> openConnectors,
            int excludeConnectorId,
            Vec3Mm desiredOutwardDirection)
        {
            if (openConnectors == null || openConnectors.Count == 0)
                return null;

            double dLen = Math.Sqrt(
                desiredOutwardDirection.X * desiredOutwardDirection.X +
                desiredOutwardDirection.Y * desiredOutwardDirection.Y +
                desiredOutwardDirection.Z * desiredOutwardDirection.Z);
            if (dLen < 1e-6)
                return null;

            double ux = desiredOutwardDirection.X / dLen;
            double uy = desiredOutwardDirection.Y / dLen;
            double uz = desiredOutwardDirection.Z / dLen;

            OpenConnectorInfo best = null;
            double bestDot = 0.1; // must face meaningfully toward desired direction (< ~84 deg)

            foreach (OpenConnectorInfo c in openConnectors)
            {
                if (c == null || c.ConnectorId == excludeConnectorId) continue;
                double cLen = Math.Sqrt(c.Direction.X * c.Direction.X + c.Direction.Y * c.Direction.Y + c.Direction.Z * c.Direction.Z);
                if (cLen < 1e-6) continue;
                double dot = (c.Direction.X * ux + c.Direction.Y * uy + c.Direction.Z * uz) / cLen;
                if (dot > bestDot)
                {
                    bestDot = dot;
                    best = c;
                }
            }

            return best;
        }

        private static bool CheckCandidateDoubleBack(
            List<Vec3Mm> pts,
            Vec3Mm? startDirection,
            Vec3Mm? endDirection,
            IReadOnlyList<OpenConnectorInfo> startOtherOpenConnectors,
            IReadOnlyList<OpenConnectorInfo> endOtherOpenConnectors,
            out string error)
        {
            error = null;
            int legCount = pts.Count - 1;
            Vec3Mm firstLegDir = Normalize(pts[1], pts[0]);
            Vec3Mm lastLegDir = Normalize(pts[legCount], pts[legCount - 1]);

            double startAngle = ComputePortTurnAngleDeg(startDirection, firstLegDir, isStartPort: true);
            if (startAngle > DoubleBackTurnThresholdDeg)
            {
                OpenConnectorInfo alt = FindOppositeOpenConnector(startOtherOpenConnectors, excludeConnectorId: int.MinValue, firstLegDir);
                string hint = alt != null
                    ? $" Open connector {alt.ConnectorId} faces the route direction [{Math.Round(alt.Direction.X, 2)}, {Math.Round(alt.Direction.Y, 2)}, {Math.Round(alt.Direction.Z, 2)}] (pass fromConnector: {alt.ConnectorId})."
                    : " No other open connector on the start element faces the route direction.";
                error = $"Route first leg doubles back into the start element (turn {Math.Round(startAngle, 1)} deg from start connector outward direction).{hint}";
                return false;
            }

            double endAngle = ComputePortTurnAngleDeg(endDirection, lastLegDir, isStartPort: false);
            if (endAngle > DoubleBackTurnThresholdDeg)
            {
                // Arrival direction into the end element is lastLegDir, so the end connector should face -lastLegDir.
                OpenConnectorInfo alt = FindOppositeOpenConnector(endOtherOpenConnectors, excludeConnectorId: int.MinValue, Negate(lastLegDir));
                string hint = alt != null
                    ? $" Open connector {alt.ConnectorId} faces the incoming route [{Math.Round(alt.Direction.X, 2)}, {Math.Round(alt.Direction.Y, 2)}, {Math.Round(alt.Direction.Z, 2)}] (pass toConnector: {alt.ConnectorId})."
                    : " No other open connector on the end element faces the incoming route.";
                error = $"Route last leg doubles back into the end element (turn {Math.Round(endAngle, 1)} deg from end connector outward direction).{hint}";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Plans a perpendicular tee/tap branch from a free branch end point onto a linear header segment.
        /// Refuses foot points outside the header or too close to a header end or existing fitting.
        /// </summary>
        public static bool TryPlanTeeFromPoint(
            Vec3Mm headerStartMm,
            Vec3Mm headerEndMm,
            double headerNominalSizeMm,
            bool startHasFitting,
            bool endHasFitting,
            Vec3Mm branchPointMm,
            double branchNominalSizeMm,
            out TeePlanResult plan,
            out string error)
        {
            plan = null;
            error = null;

            double headerLen = Distance3D(headerStartMm, headerEndMm);
            if (headerLen < ModellingMath.MinEdgeLengthMm)
            {
                error = $"Header segment is too short ({Math.Round(headerLen, 1)} mm).";
                return false;
            }

            Vec3Mm hDir = Normalize(headerEndMm, headerStartMm);
            double vx = branchPointMm.X - headerStartMm.X;
            double vy = branchPointMm.Y - headerStartMm.Y;
            double vz = branchPointMm.Z - headerStartMm.Z;
            double projDist = vx * hDir.X + vy * hDir.Y + vz * hDir.Z;

            var foot = new Vec3Mm(
                headerStartMm.X + hDir.X * projDist,
                headerStartMm.Y + hDir.Y * projDist,
                headerStartMm.Z + hDir.Z * projDist);

            double branchLen = Distance3D(foot, branchPointMm);
            double minBranchLen = Math.Max(AxisSnapThresholdMm, (headerNominalSizeMm + branchNominalSizeMm) * 0.5);
            if (branchLen < minBranchLen - 1e-3)
            {
                error = $"branchPointMm is only {Math.Round(branchLen, 1)} mm from the header centerline (minimum {Math.Round(minBranchLen, 1)} mm needed for a tee/tap branch).";
                return false;
            }

            if (!ValidateTeeFootClearance(projDist, headerLen, headerNominalSizeMm, branchNominalSizeMm, startHasFitting, endHasFitting, out error))
                return false;

            plan = new TeePlanResult
            {
                FootPointMm = foot,
                BranchStartMm = foot,
                BranchEndMm = branchPointMm,
                BranchAngleDeg = 90.0,
                DistToHeaderStartMm = Math.Round(projDist, 2),
                DistToHeaderEndMm = Math.Round(headerLen - projDist, 2),
                HeaderLengthMm = Math.Round(headerLen, 2)
            };
            return true;
        }

        /// <summary>
        /// Plans a tee/tap connection from an existing branch pipe/duct onto a linear header segment.
        /// Validates 90-degree angle within maxAngleDeviationDeg, coplanarity, and end/fitting free length.
        /// </summary>
        public static bool TryPlanTeeFromBranch(
            Vec3Mm headerStartMm,
            Vec3Mm headerEndMm,
            double headerSizeMm,
            bool startHasFitting,
            bool endHasFitting,
            Vec3Mm branchNearEndMm,
            Vec3Mm branchFarEndMm,
            double branchSizeMm,
            out TeePlanResult plan,
            out string error,
            double maxAngleDeviationDeg = DefaultMaxTeeAngleDeviationDeg)
        {
            plan = null;
            error = null;

            double headerLen = Distance3D(headerStartMm, headerEndMm);
            if (headerLen < ModellingMath.MinEdgeLengthMm)
            {
                error = $"Header segment is too short ({Math.Round(headerLen, 1)} mm).";
                return false;
            }

            double branchLen = Distance3D(branchNearEndMm, branchFarEndMm);
            if (branchLen < ModellingMath.MinEdgeLengthMm)
            {
                error = $"Branch segment is too short ({Math.Round(branchLen, 1)} mm).";
                return false;
            }

            Vec3Mm hDir = Normalize(headerEndMm, headerStartMm);
            Vec3Mm bDir = Normalize(branchFarEndMm, branchNearEndMm);

            double absDot = Clamp(Math.Abs(hDir.X * bDir.X + hDir.Y * bDir.Y + hDir.Z * bDir.Z), 0.0, 1.0);
            double angleDeg = Math.Round(UnitConverter.RadiansToDegrees(Math.Acos(absDot), 3), 2);
            double deviationDeg = Math.Round(Math.Abs(90.0 - angleDeg), 2);
            if (deviationDeg > maxAngleDeviationDeg + 1e-6)
            {
                error = $"Branch meets header at {angleDeg} deg (off 90 deg by {deviationDeg} deg; allowed 90 deg +/- {maxAngleDeviationDeg} deg).";
                return false;
            }

            // Closest points between infinite header line (headerStart + s*hDir) and infinite branch line (branchNear + u*bDir)
            double rx = headerStartMm.X - branchNearEndMm.X;
            double ry = headerStartMm.Y - branchNearEndMm.Y;
            double rz = headerStartMm.Z - branchNearEndMm.Z;
            double b = hDir.X * bDir.X + hDir.Y * bDir.Y + hDir.Z * bDir.Z;
            double d = hDir.X * rx + hDir.Y * ry + hDir.Z * rz;
            double e = bDir.X * rx + bDir.Y * ry + bDir.Z * rz;
            double denom = 1.0 - b * b;
            if (denom < 1e-6)
            {
                error = "Branch is parallel to the header and cannot form a 90-degree tee.";
                return false;
            }

            double s = (b * e - d) / denom;
            double u = (e - b * d) / denom;

            var footOnHeader = new Vec3Mm(
                headerStartMm.X + hDir.X * s,
                headerStartMm.Y + hDir.Y * s,
                headerStartMm.Z + hDir.Z * s);
            var closestOnBranch = new Vec3Mm(
                branchNearEndMm.X + bDir.X * u,
                branchNearEndMm.Y + bDir.Y * u,
                branchNearEndMm.Z + bDir.Z * u);

            double skewMm = Distance3D(footOnHeader, closestOnBranch);
            double maxSkewMm = 5.0;
            if (skewMm > maxSkewMm)
            {
                error = $"Branch centerline misses the header centerline by {Math.Round(skewMm, 1)} mm (maximum allowed offset is {maxSkewMm} mm).";
                return false;
            }

            // Ensure the branch open end isn't past the header on the far side (crossing through)
            if (u > branchLen - AxisSnapThresholdMm)
            {
                error = "Branch segment does not approach the header from its open end.";
                return false;
            }

            if (!ValidateTeeFootClearance(s, headerLen, headerSizeMm, branchSizeMm, startHasFitting, endHasFitting, out error))
                return false;

            plan = new TeePlanResult
            {
                FootPointMm = footOnHeader,
                BranchStartMm = footOnHeader,
                BranchEndMm = branchFarEndMm,
                BranchAngleDeg = angleDeg,
                DistToHeaderStartMm = Math.Round(s, 2),
                DistToHeaderEndMm = Math.Round(headerLen - s, 2),
                HeaderLengthMm = Math.Round(headerLen, 2)
            };
            return true;
        }

        private static bool ValidateTeeFootClearance(
            double distFromStartMm,
            double headerLenMm,
            double headerSizeMm,
            double branchSizeMm,
            bool startHasFitting,
            bool endHasFitting,
            out string error)
        {
            error = null;
            if (distFromStartMm <= 0.0 || distFromStartMm >= headerLenMm)
            {
                double overshoot = distFromStartMm <= 0.0 ? -distFromStartMm : distFromStartMm - headerLenMm;
                string side = distFromStartMm <= 0.0 ? "start" : "end";
                error = $"Branch foot point falls {Math.Round(overshoot, 1)} mm past the header {side} (header length {Math.Round(headerLenMm, 1)} mm).";
                return false;
            }

            double distFromEndMm = headerLenMm - distFromStartMm;
            double baseMinClearance = Math.Max(100.0, headerSizeMm * 0.75 + branchSizeMm * 0.75);
            double fittingAllowance = Math.Max(50.0, headerSizeMm * 0.5);
            double minStart = baseMinClearance + (startHasFitting ? fittingAllowance : 0.0);
            double minEnd = baseMinClearance + (endHasFitting ? fittingAllowance : 0.0);

            if (distFromStartMm < minStart - 1e-3)
            {
                string target = startHasFitting ? "existing fitting at header start" : "header start";
                error = $"Branch foot point is too close to {target}: only {Math.Round(distFromStartMm, 1)} mm free length available, minimum {Math.Round(minStart, 1)} mm required.";
                return false;
            }

            if (distFromEndMm < minEnd - 1e-3)
            {
                string target = endHasFitting ? "existing fitting at header end" : "header end";
                error = $"Branch foot point is too close to {target}: only {Math.Round(distFromEndMm, 1)} mm free length available, minimum {Math.Round(minEnd, 1)} mm required.";
                return false;
            }

            return true;
        }

        private static bool EvaluateCandidateElbowRoom(
            List<Vec3Mm> pts,
            MepSizeSpec size,
            double explicitMinElbowLegMm,
            Vec3Mm? startDirection,
            Vec3Mm? endDirection,
            out double failedAvailableMm,
            out double failedNeededMm,
            out List<string> warnings)
        {
            failedAvailableMm = 0.0;
            failedNeededMm = 0.0;
            warnings = new List<string>();

            int legCount = pts.Count - 1;
            var dirs = new Vec3Mm[legCount];
            var lens = new double[legCount];
            for (int i = 0; i < legCount; i++)
            {
                dirs[i] = Normalize(pts[i + 1], pts[i]);
                lens[i] = Distance3D(pts[i], pts[i + 1]);
            }

            for (int i = 0; i < legCount; i++)
            {
                double hardSum = 0.0;
                double nominalSum = 0.0;
                int elbowEndCount = 0;

                // Start end of leg i
                if (i == 0)
                {
                    double startAngle = ComputePortTurnAngleDeg(startDirection, dirs[0], isStartPort: true);
                    if (startAngle > 135.0)
                    {
                        warnings.Add($"Start connector faces away from leg 0 (turn {Math.Round(startAngle, 1)} deg); elbow takeoff is uncertain, letting Revit decide.");
                    }
                    else if (startAngle > 11.5)
                    {
                        elbowEndCount++;
                        bool isVert = IsVerticalTurn(startDirection.Value, dirs[0]);
                        ElbowTakeoffEstimate est = EstimateElbowTakeoff(size, startAngle, isVert);
                        hardSum += est.HardMinMm;
                        nominalSum += est.NominalMm;
                    }
                }
                else
                {
                    double bendAngle = ComputeTurnAngleDeg(dirs[i - 1], dirs[i]);
                    if (bendAngle > 0.5)
                    {
                        elbowEndCount++;
                        bool isVert = IsVerticalTurn(dirs[i - 1], dirs[i]);
                        ElbowTakeoffEstimate est = EstimateElbowTakeoff(size, bendAngle, isVert);
                        hardSum += est.HardMinMm;
                        nominalSum += est.NominalMm;
                    }
                }

                // End end of leg i
                if (i < legCount - 1)
                {
                    double bendAngle = ComputeTurnAngleDeg(dirs[i], dirs[i + 1]);
                    if (bendAngle > 0.5)
                    {
                        elbowEndCount++;
                        bool isVert = IsVerticalTurn(dirs[i], dirs[i + 1]);
                        ElbowTakeoffEstimate est = EstimateElbowTakeoff(size, bendAngle, isVert);
                        hardSum += est.HardMinMm;
                        nominalSum += est.NominalMm;
                    }
                }
                else
                {
                    double endAngle = ComputePortTurnAngleDeg(endDirection, dirs[legCount - 1], isStartPort: false);
                    if (endAngle > 135.0)
                    {
                        warnings.Add($"End connector faces away from leg {i} (turn {Math.Round(endAngle, 1)} deg); elbow takeoff is uncertain, letting Revit decide.");
                    }
                    else if (endAngle > 11.5)
                    {
                        elbowEndCount++;
                        bool isVert = IsVerticalTurn(dirs[legCount - 1], Negate(endDirection.Value));
                        ElbowTakeoffEstimate est = EstimateElbowTakeoff(size, endAngle, isVert);
                        hardSum += est.HardMinMm;
                        nominalSum += est.NominalMm;
                    }
                }

                double explicitMin = elbowEndCount > 0 && explicitMinElbowLegMm > 0.0
                    ? elbowEndCount * explicitMinElbowLegMm
                    : 0.0;

                double hardNeeded = Math.Max(AxisSnapThresholdMm, Math.Max(hardSum, explicitMin));
                double nominalNeeded = Math.Max(hardNeeded, nominalSum);

                if (lens[i] < hardNeeded - 1e-6)
                {
                    failedAvailableMm = lens[i];
                    failedNeededMm = hardNeeded;
                    return false;
                }

                if (lens[i] < nominalNeeded - 1e-6)
                {
                    warnings.Add(
                        $"Route leg {i} has {Math.Round(lens[i], 1)} mm available vs ~{Math.Round(nominalNeeded, 1)} mm estimated elbow takeoff " +
                        $"(minimum geometric takeoff {Math.Round(hardNeeded, 1)} mm across {elbowEndCount} elbow end(s)); estimate is approximate, letting Revit decide.");
                }
            }

            return true;
        }

        private static double ComputePortTurnAngleDeg(Vec3Mm? portOutwardDir, Vec3Mm legDir, bool isStartPort)
        {
            if (!portOutwardDir.HasValue)
                return 0.0;

            Vec3Mm d = portOutwardDir.Value;
            double len = Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
            if (len < 1e-6)
                return 0.0;

            Vec3Mm normPort = new Vec3Mm(d.X / len, d.Y / len, d.Z / len);
            // At start port, straight continuation goes along +normPort.
            // At end port, straight arrival goes into the port along -normPort.
            Vec3Mm straightDir = isStartPort ? normPort : Negate(normPort);
            return ComputeTurnAngleDeg(straightDir, legDir);
        }

        private static double ComputeTurnAngleDeg(Vec3Mm dir1, Vec3Mm dir2)
        {
            double dot = Clamp(dir1.X * dir2.X + dir1.Y * dir2.Y + dir1.Z * dir2.Z, -1.0, 1.0);
            return UnitConverter.RadiansToDegrees(Math.Acos(dot), 3);
        }

        private static bool IsVerticalTurn(Vec3Mm dir1, Vec3Mm dir2)
        {
            return Math.Abs(dir1.Z) > 0.5 || Math.Abs(dir2.Z) > 0.5;
        }

        private static Vec3Mm Negate(Vec3Mm v) => new Vec3Mm(-v.X, -v.Y, -v.Z);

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
