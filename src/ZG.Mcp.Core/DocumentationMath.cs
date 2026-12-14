using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ZG.Mcp.Core
{
    public sealed class Iso19650NamingInput
    {
        public string Project { get; set; }
        public string Originator { get; set; }
        public string Volume { get; set; }
        public string Level { get; set; }
        public string Type { get; set; }
        public string Role { get; set; }
        public string Number { get; set; }
        public string Status { get; set; }
        public string Revision { get; set; }
    }

    public readonly struct Rect2Mm
    {
        public double MinX { get; }
        public double MinY { get; }
        public double MaxX { get; }
        public double MaxY { get; }
        public double Width => MaxX - MinX;
        public double Height => MaxY - MinY;
        public double CenterX => (MinX + MaxX) * 0.5;
        public double CenterY => (MinY + MaxY) * 0.5;

        public Rect2Mm(double minX, double minY, double maxX, double maxY)
        {
            MinX = Math.Min(minX, maxX);
            MinY = Math.Min(minY, maxY);
            MaxX = Math.Max(minX, maxX);
            MaxY = Math.Max(minY, maxY);
        }

        public static Rect2Mm FromCenter(double cx, double cy, double w, double h) =>
            new Rect2Mm(cx - w * 0.5, cy - h * 0.5, cx + w * 0.5, cy + h * 0.5);

        public bool Overlaps(Rect2Mm other, double pad = 0.0)
        {
            return MinX - pad < other.MaxX && MaxX + pad > other.MinX &&
                   MinY - pad < other.MaxY && MaxY + pad > other.MinY;
        }
    }

    public sealed class SheetViewportPlacementMm
    {
        public int Index { get; set; }
        public double CenterXMm { get; set; }
        public double CenterYMm { get; set; }
        public bool FitsInsideSheet { get; set; }
    }

    public enum ScheduleFilterOp
    {
        Equals,
        NotEquals,
        GreaterThan,
        GreaterOrEqual,
        LessThan,
        LessOrEqual,
        Contains,
        NotContains,
        BeginsWith,
        EndsWith,
        HasValue,
        HasNoValue
    }

    /// <summary>
    /// Pure ISO 19650 container naming validator, sheet auto-layout packer, tag overlap nudger,
    /// and schedule filter parser.
    /// </summary>
    public static class DocumentationMath
    {
        public static readonly HashSet<string> IsoTypeCodes = new HashSet<string>(StringComparer.Ordinal)
        {
            "AF", "BQ", "CA", "CM", "CO", "CP", "CR", "DB", "DR", "FN",
            "HS", "IE", "M2", "M3", "MI", "MR", "MS", "PP", "PR", "RD",
            "RI", "RP", "SA", "SH", "SN", "SP", "SU", "VS"
        };

        public static readonly HashSet<string> IsoRoleCodes = new HashSet<string>(StringComparer.Ordinal)
        {
            "A", "B", "C", "D", "E", "F", "G", "H", "I", "K",
            "L", "M", "P", "Q", "S", "T", "W", "X", "Y", "Z"
        };

        public static readonly HashSet<string> IsoStatusCodes = new HashSet<string>(StringComparer.Ordinal)
        {
            "S0", "S1", "S2", "S3", "S4", "S6", "S7",
            "A1", "A2", "A3", "A4", "A5", "A6", "A7",
            "B1", "B2", "B3", "B4", "B5", "B6", "B7",
            "CR"
        };

        private static readonly Regex ProjectRegex = new Regex("^[A-Z0-9]{2,6}$", RegexOptions.Compiled);
        private static readonly Regex OriginatorRegex = new Regex("^[A-Z0-9]{3,6}$", RegexOptions.Compiled);
        private static readonly Regex VolumeRegex = new Regex("^[A-Z0-9]{2}$", RegexOptions.Compiled);
        private static readonly Regex LevelRegex = new Regex("^(XX|ZZ|GF|RF|[0-9]{2}|B[1-9]|M[1-9])$", RegexOptions.Compiled);
        private static readonly Regex NumberRegex = new Regex("^[0-9]{4,6}$", RegexOptions.Compiled);
        private static readonly Regex WipRevRegex = new Regex("^P[0-9]{2}\\.[0-9]{2}$", RegexOptions.Compiled);
        private static readonly Regex SharedRevRegex = new Regex("^P[0-9]{2}$", RegexOptions.Compiled);
        private static readonly Regex PublishedRevRegex = new Regex("^C[0-9]{2}$", RegexOptions.Compiled);

        /// <summary>
        /// Validates and builds an ISO 19650-2 (UK NA) container name:
        /// Project-Originator-Volume-Level-Type-Role-Number[_Status_Revision].
        /// </summary>
        public static bool TryBuildIso19650FileName(Iso19650NamingInput input, out string fileName, out string error, out string fix)
        {
            fileName = null;
            error = null;
            fix = null;

            if (input == null)
            {
                error = "ISO 19650 naming object is required.";
                fix = "Provide {project, originator, volume, level, type, role, number, [status], [revision]}.";
                return false;
            }

            string project = (input.Project ?? string.Empty).Trim().ToUpperInvariant();
            string originator = (input.Originator ?? string.Empty).Trim().ToUpperInvariant();
            string volume = (input.Volume ?? string.Empty).Trim().ToUpperInvariant();
            string level = (input.Level ?? string.Empty).Trim().ToUpperInvariant();
            string type = (input.Type ?? string.Empty).Trim().ToUpperInvariant();
            string role = (input.Role ?? string.Empty).Trim().ToUpperInvariant();
            string number = (input.Number ?? string.Empty).Trim().ToUpperInvariant();
            string status = (input.Status ?? string.Empty).Trim().ToUpperInvariant();
            string revision = (input.Revision ?? string.Empty).Trim().ToUpperInvariant();

            if (!ProjectRegex.IsMatch(project))
            {
                error = $"Invalid ISO 19650 project code '{input.Project}'.";
                fix = "Use 2-6 uppercase alphanumeric characters (e.g. 'PRJ1').";
                return false;
            }
            if (!OriginatorRegex.IsMatch(originator))
            {
                error = $"Invalid ISO 19650 originator code '{input.Originator}'.";
                fix = "Use 3-6 uppercase alphanumeric characters (e.g. 'ZGM').";
                return false;
            }
            if (!VolumeRegex.IsMatch(volume))
            {
                error = $"Invalid ISO 19650 volume code '{input.Volume}'.";
                fix = "Use exactly 2 uppercase alphanumeric characters (e.g. 'ZZ' for all volumes, 'XX' for N/A, '01').";
                return false;
            }
            if (!LevelRegex.IsMatch(level))
            {
                error = $"Invalid ISO 19650 level code '{input.Level}'.";
                fix = "Use 2-character level code: 'XX', 'ZZ', 'GF', 'RF', '00'..'99', 'B1'..'B9', or 'M1'..'M9'.";
                return false;
            }
            if (!IsoTypeCodes.Contains(type))
            {
                error = $"Invalid ISO 19650 type code '{input.Type}'.";
                fix = "Allowed type codes: " + string.Join(", ", IsoTypeCodes.OrderBy(c => c)) + ".";
                return false;
            }
            if (!IsoRoleCodes.Contains(role))
            {
                error = $"Invalid ISO 19650 role code '{input.Role}'.";
                fix = "Allowed ISO 19650-2 UK NA role codes: " + string.Join(", ", IsoRoleCodes.OrderBy(c => c)) + ".";
                return false;
            }
            if (!NumberRegex.IsMatch(number))
            {
                error = $"Invalid ISO 19650 container number '{input.Number}'.";
                fix = "Use 4-6 digits (e.g. '0001').";
                return false;
            }

            bool hasStatus = !string.IsNullOrEmpty(status);
            bool hasRevision = !string.IsNullOrEmpty(revision);

            if (hasStatus && !IsoStatusCodes.Contains(status))
            {
                error = $"Invalid ISO 19650 status code '{input.Status}'.";
                fix = "Allowed status codes: S0 (WIP), S1..S4/S6/S7 (Shared), A1..A7/B1..B7 (Published), CR (Record).";
                return false;
            }

            if (hasRevision)
            {
                bool isWipRev = WipRevRegex.IsMatch(revision);
                bool isSharedRev = SharedRevRegex.IsMatch(revision);
                bool isPubRev = PublishedRevRegex.IsMatch(revision);

                if (!isWipRev && !isSharedRev && !isPubRev)
                {
                    error = $"Invalid ISO 19650 revision code '{input.Revision}'.";
                    fix = "Use WIP 'P01.01', Shared 'P01', or Published 'C01' format.";
                    return false;
                }

                if (hasStatus)
                {
                    if (status == "S0" && !isWipRev)
                    {
                        error = $"WIP status 'S0' requires a decimal preliminary revision (e.g. 'P01.01'), got '{revision}'.";
                        fix = "Use format P##.## (such as 'P01.01') with status S0.";
                        return false;
                    }
                    if (status.StartsWith("S", StringComparison.Ordinal) && status != "S0" && !isSharedRev)
                    {
                        error = $"Shared status '{status}' requires preliminary revision 'P##' (e.g. 'P01'), got '{revision}'.";
                        fix = "Use format P## (such as 'P01') with Shared status codes S1..S7.";
                        return false;
                    }
                    if ((status.StartsWith("A", StringComparison.Ordinal) || status.StartsWith("B", StringComparison.Ordinal) || status == "CR") && !isPubRev)
                    {
                        error = $"Published/Record status '{status}' requires contractual revision 'C##' (e.g. 'C01'), got '{revision}'.";
                        fix = "Use format C## (such as 'C01') with A1..A7, B1..B7, or CR status codes.";
                        return false;
                    }
                }
            }

            string core = $"{project}-{originator}-{volume}-{level}-{type}-{role}-{number}";
            if (hasStatus && hasRevision)
                fileName = $"{core}_{status}_{revision}";
            else if (hasStatus)
                fileName = $"{core}_{status}";
            else if (hasRevision)
                fileName = $"{core}_{revision}";
            else
                fileName = core;

            return true;
        }

        /// <summary>
        /// Shelf-packs viewports left-to-right, top-to-bottom inside a usable title-block rectangle (mm).
        /// </summary>
        public static List<SheetViewportPlacementMm> PackViewportsInUsableArea(
            Rect2Mm usableAreaMm,
            IReadOnlyList<(double WidthMm, double HeightMm)> viewportSizesMm,
            double gapMm = 15.0)
        {
            var placements = new List<SheetViewportPlacementMm>();
            if (viewportSizesMm == null || viewportSizesMm.Count == 0)
                return placements;

            if (gapMm < 0.0) gapMm = 0.0;

            double cursorX = usableAreaMm.MinX;
            double cursorTopY = usableAreaMm.MaxY;
            double rowHeight = 0.0;

            for (int i = 0; i < viewportSizesMm.Count; i++)
            {
                double w = Math.Max(10.0, viewportSizesMm[i].WidthMm);
                double h = Math.Max(10.0, viewportSizesMm[i].HeightMm);

                // Wrap to next row if this viewport doesn't fit to the right of the current cursor
                if (cursorX > usableAreaMm.MinX + 1e-6 && cursorX + w > usableAreaMm.MaxX + 1e-6)
                {
                    cursorX = usableAreaMm.MinX;
                    cursorTopY -= (rowHeight + gapMm);
                    rowHeight = 0.0;
                }

                double cx = cursorX + w * 0.5;
                double cy = cursorTopY - h * 0.5;
                bool fits = (cursorX + w <= usableAreaMm.MaxX + 1e-6) &&
                            (cursorTopY - h >= usableAreaMm.MinY - 1e-6);

                placements.Add(new SheetViewportPlacementMm
                {
                    Index = i,
                    CenterXMm = Math.Round(cx, 2),
                    CenterYMm = Math.Round(cy, 2),
                    FitsInsideSheet = fits
                });

                cursorX += w + gapMm;
                if (h > rowHeight) rowHeight = h;
            }

            return placements;
        }

        /// <summary>
        /// Finds a non-overlapping position for a tag box near its anchor point using concentric radial nudging.
        /// </summary>
        public static Rect2Mm FindNonOverlappingTagBox(
            double anchorXMm,
            double anchorYMm,
            double widthMm,
            double heightMm,
            IReadOnlyList<Rect2Mm> existingBoxes,
            double paddingMm = 2.0,
            int maxRings = 8)
        {
            Rect2Mm initial = Rect2Mm.FromCenter(anchorXMm, anchorYMm, widthMm, heightMm);
            if (!OverlapsAny(initial, existingBoxes, paddingMm))
                return initial;

            double stepX = Math.Max(10.0, widthMm + paddingMm);
            double stepY = Math.Max(6.0, heightMm + paddingMm);

            int[][] dirs =
            {
                new[] { 0, 1 }, new[] { 0, -1 }, new[] { 1, 0 }, new[] { -1, 0 },
                new[] { 1, 1 }, new[] { -1, 1 }, new[] { 1, -1 }, new[] { -1, -1 }
            };

            for (int ring = 1; ring <= maxRings; ring++)
            {
                foreach (int[] d in dirs)
                {
                    double cx = anchorXMm + d[0] * stepX * ring;
                    double cy = anchorYMm + d[1] * stepY * ring;
                    Rect2Mm candidate = Rect2Mm.FromCenter(cx, cy, widthMm, heightMm);
                    if (!OverlapsAny(candidate, existingBoxes, paddingMm))
                        return candidate;
                }
            }

            // Fallback: place cleanly above the highest ring if crowded.
            return Rect2Mm.FromCenter(anchorXMm, anchorYMm + stepY * (maxRings + 1), widthMm, heightMm);
        }

        public static bool TryParseScheduleFilterOp(string op, out ScheduleFilterOp parsed, out string error)
        {
            parsed = ScheduleFilterOp.Equals;
            error = null;
            if (string.IsNullOrWhiteSpace(op))
            {
                error = "Schedule filter operator is required.";
                return false;
            }

            switch (op.Trim().ToLowerInvariant())
            {
                case "=":
                case "==":
                case "eq":
                case "equals":
                    parsed = ScheduleFilterOp.Equals; return true;
                case "!=":
                case "ne":
                case "not_equals":
                    parsed = ScheduleFilterOp.NotEquals; return true;
                case ">":
                case "gt":
                case "greater_than":
                    parsed = ScheduleFilterOp.GreaterThan; return true;
                case ">=":
                case "gte":
                case "greater_or_equal":
                    parsed = ScheduleFilterOp.GreaterOrEqual; return true;
                case "<":
                case "lt":
                case "less_than":
                    parsed = ScheduleFilterOp.LessThan; return true;
                case "<=":
                case "lte":
                case "less_or_equal":
                    parsed = ScheduleFilterOp.LessOrEqual; return true;
                case "contains":
                    parsed = ScheduleFilterOp.Contains; return true;
                case "not_contains":
                    parsed = ScheduleFilterOp.NotContains; return true;
                case "begins_with":
                case "starts_with":
                    parsed = ScheduleFilterOp.BeginsWith; return true;
                case "ends_with":
                    parsed = ScheduleFilterOp.EndsWith; return true;
                case "has_value":
                    parsed = ScheduleFilterOp.HasValue; return true;
                case "has_no_value":
                    parsed = ScheduleFilterOp.HasNoValue; return true;
                default:
                    error = $"Invalid schedule filter operator '{op}'. Use equals, not_equals, greater_than, greater_or_equal, less_than, less_or_equal, contains, not_contains, begins_with, ends_with, has_value, or has_no_value.";
                    return false;
            }
        }

        private static bool OverlapsAny(Rect2Mm candidate, IReadOnlyList<Rect2Mm> existing, double pad)
        {
            if (existing == null) return false;
            for (int i = 0; i < existing.Count; i++)
            {
                if (candidate.Overlaps(existing[i], pad))
                    return true;
            }
            return false;
        }
    }
}
