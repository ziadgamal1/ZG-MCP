using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ZG.Mcp.Core
{
    public enum FamilyOverwriteMode
    {
        None,
        TypesOnly,
        TypesAndParameters
    }

    public enum FamilyPlacementKind
    {
        OneLevelBased,
        TwoLevelsBased,
        OneLevelBasedHosted,
        WorkPlaneBased,
        CurveBased,
        CurveBasedDetail,
        ViewBased,
        Adaptive,
        Invalid
    }

    public sealed class FamilyFileEntry
    {
        public string Path { get; set; }
        public string FileName { get; set; }
        public string FamilyName { get; set; }
        public string FolderHint { get; set; }
        public long SizeBytes { get; set; }
        public string ModifiedUtc { get; set; }
    }

    public sealed class FamilySearchResult
    {
        public List<FamilyFileEntry> Matches { get; set; } = new List<FamilyFileEntry>();
        public int FilesScanned { get; set; }
        public bool Partial { get; set; }
        public string PartialReason { get; set; }
        public List<string> RootsSearched { get; set; } = new List<string>();
    }

    public sealed class TypeCatalogColumn
    {
        public string Name { get; set; }
        public string Spec { get; set; }
        public string Unit { get; set; }
    }

    public sealed class FamilyTypeCatalog
    {
        public List<TypeCatalogColumn> Columns { get; set; } = new List<TypeCatalogColumn>();
        public List<string> TypeNames { get; set; } = new List<string>();
        public Dictionary<string, Dictionary<string, string>> Rows { get; set; } =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Pure Revit-free logic for family file discovery, path validation, overwrite options,
    /// Revit version comparison, type-catalog (.txt) parsing, and placement-type input rules.
    /// </summary>
    public static class FamilyLogic
    {
        public const int DefaultMaxDepth = 6;
        public const int DefaultMaxFilesScanned = 5000;
        public const int DefaultTimeBudgetMs = 10000;

        private static readonly Regex YearRegex = new Regex(@"\b(20\d{2})\b", RegexOptions.Compiled);

        public static bool IsWholeDriveRoot(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return true;
            try
            {
                string full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.Equals(full, root, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return true;
            }
        }

        public static bool IsUncPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            return path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);
        }

        /// <summary>
        /// Validates a .rfa family path: absolute, ends with .rfa, no URLs, exists on disk,
        /// and rejects UNC paths unless located under one of the user-configured familyFolders.
        /// </summary>
        public static bool TryValidateFamilyPath(
            string rawPath,
            IEnumerable<string> allowedConfiguredFolders,
            out string normalizedPath,
            out string error,
            out string fix,
            bool requireExists = true)
        {
            normalizedPath = null;
            error = null;
            fix = null;

            if (string.IsNullOrWhiteSpace(rawPath))
            {
                error = "Family file path is required.";
                fix = "Pass an absolute path to a local .rfa file or search by name using find_family_files.";
                return false;
            }

            string trimmed = rawPath.Trim();
            if (trimmed.Contains("://"))
            {
                error = $"Network URLs are not permitted for load_family ('{trimmed}').";
                fix = "Download the .rfa file locally first and pass its local file path.";
                return false;
            }

            if (!trimmed.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase))
            {
                error = $"Family file must end with .rfa (got '{trimmed}').";
                fix = "Provide the path to a Revit family (.rfa) file.";
                return false;
            }

            if (!Path.IsPathRooted(trimmed))
            {
                error = $"Family path must be absolute (got '{trimmed}').";
                fix = "Pass an absolute path such as 'C:\\ProgramData\\Autodesk\\RVT 2024\\Libraries\\...\\Door.rfa' or pass 'name' instead.";
                return false;
            }

            string full;
            try
            {
                full = Path.GetFullPath(trimmed);
            }
            catch (Exception ex)
            {
                error = $"Invalid file path '{trimmed}': {ex.Message}";
                fix = "Check path syntax and retry.";
                return false;
            }

            if (IsUncPath(full))
            {
                bool allowed = false;
                if (allowedConfiguredFolders != null)
                {
                    foreach (string folder in allowedConfiguredFolders)
                    {
                        if (string.IsNullOrWhiteSpace(folder)) continue;
                        try
                        {
                            string normFolder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                            if (full.StartsWith(normFolder, StringComparison.OrdinalIgnoreCase))
                            {
                                allowed = true;
                                break;
                            }
                        }
                        catch { }
                    }
                }

                if (!allowed)
                {
                    error = $"UNC network path '{full}' is not in your configured Family folders.";
                    fix = "Add the UNC folder in ZG MCP -> Family folders (or copy the .rfa locally) before loading.";
                    return false;
                }
            }

            if (requireExists && !File.Exists(full))
            {
                error = $"Family file not found: '{full}'.";
                fix = "Verify the path or use find_family_files to locate available .rfa files.";
                return false;
            }

            normalizedPath = full;
            return true;
        }

        /// <summary>
        /// Searches .rfa files across root folders with depth, file-count, and time budgets.
        /// Skips whole-drive roots and non-existent folders safely.
        /// </summary>
        public static FamilySearchResult SearchFamilyFiles(
            IEnumerable<string> rootFolders,
            string nameContains = null,
            string categoryGuess = null,
            int maxDepth = DefaultMaxDepth,
            int maxFilesScanned = DefaultMaxFilesScanned,
            int timeBudgetMs = DefaultTimeBudgetMs)
        {
            var result = new FamilySearchResult();
            if (rootFolders == null) return result;

            if (maxDepth < 0) maxDepth = 0;
            if (maxFilesScanned <= 0) maxFilesScanned = DefaultMaxFilesScanned;
            if (timeBudgetMs <= 0) timeBudgetMs = DefaultTimeBudgetMs;

            string nameFilter = nameContains?.Trim();
            string catFilter = categoryGuess?.Trim();
            var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var sw = Stopwatch.StartNew();

            foreach (string rawRoot in rootFolders)
            {
                if (string.IsNullOrWhiteSpace(rawRoot)) continue;
                if (IsWholeDriveRoot(rawRoot)) continue;

                string fullRoot;
                try { fullRoot = Path.GetFullPath(rawRoot); }
                catch { continue; }

                if (!Directory.Exists(fullRoot)) continue;
                if (!seenDirs.Add(fullRoot)) continue;

                result.RootsSearched.Add(fullRoot);

                var stack = new Stack<(string Dir, int Depth)>();
                stack.Push((fullRoot, 0));

                while (stack.Count > 0)
                {
                    if (sw.ElapsedMilliseconds >= timeBudgetMs)
                    {
                        result.Partial = true;
                        result.PartialReason = $"Reached {timeBudgetMs} ms search time budget after scanning {result.FilesScanned} files.";
                        break;
                    }
                    if (result.FilesScanned >= maxFilesScanned)
                    {
                        result.Partial = true;
                        result.PartialReason = $"Reached max scan budget ({maxFilesScanned} files). Narrow nameContains or categoryGuess.";
                        break;
                    }

                    var (dir, depth) = stack.Pop();

                    string[] files;
                    try { files = Directory.GetFiles(dir, "*.rfa"); }
                    catch { files = Array.Empty<string>(); }

                    foreach (string f in files)
                    {
                        result.FilesScanned++;
                        if (result.FilesScanned > maxFilesScanned)
                        {
                            result.Partial = true;
                            result.PartialReason = $"Reached max scan budget ({maxFilesScanned} files). Narrow nameContains or categoryGuess.";
                            break;
                        }

                        if (!seenFiles.Add(f)) continue;

                        string fileName = Path.GetFileName(f);
                        string famName = Path.GetFileNameWithoutExtension(f);
                        string parentName = Path.GetFileName(dir) ?? string.Empty;

                        // Skip Revit auto-backup files like Family.0001.rfa
                        if (IsRevitBackupFileName(famName)) continue;

                        if (!string.IsNullOrEmpty(nameFilter) &&
                            famName.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        if (!string.IsNullOrEmpty(catFilter) &&
                            dir.IndexOf(catFilter, StringComparison.OrdinalIgnoreCase) < 0 &&
                            famName.IndexOf(catFilter, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        try
                        {
                            var fi = new FileInfo(f);
                            result.Matches.Add(new FamilyFileEntry
                            {
                                Path = f,
                                FileName = fileName,
                                FamilyName = famName,
                                FolderHint = parentName,
                                SizeBytes = fi.Length,
                                ModifiedUtc = fi.LastWriteTimeUtc.ToString("O")
                            });
                        }
                        catch { }
                    }

                    if (result.Partial) break;

                    if (depth < maxDepth)
                    {
                        string[] subDirs;
                        try { subDirs = Directory.GetDirectories(dir); }
                        catch { subDirs = Array.Empty<string>(); }

                        foreach (string sub in subDirs)
                        {
                            if (seenDirs.Add(sub))
                                stack.Push((sub, depth + 1));
                        }
                    }
                }

                if (result.Partial) break;
            }

            result.Matches.Sort((a, b) => string.Compare(a.FamilyName, b.FamilyName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        public static bool TryParseOverwriteMode(string input, out FamilyOverwriteMode mode, out string error)
        {
            mode = FamilyOverwriteMode.None;
            error = null;
            if (string.IsNullOrWhiteSpace(input))
                return true;

            switch (input.Trim().ToLowerInvariant())
            {
                case "none":
                    mode = FamilyOverwriteMode.None; return true;
                case "types_only":
                    mode = FamilyOverwriteMode.TypesOnly; return true;
                case "types_and_parameters":
                    mode = FamilyOverwriteMode.TypesAndParameters; return true;
                default:
                    error = $"Invalid overwrite_existing '{input}'. Use 'none', 'types_only', or 'types_and_parameters'.";
                    return false;
            }
        }

        public static (bool AllowOverwrite, bool OverwriteParameterValues) MapOverwriteOptions(FamilyOverwriteMode mode)
        {
            switch (mode)
            {
                case FamilyOverwriteMode.TypesOnly:
                    return (true, false);
                case FamilyOverwriteMode.TypesAndParameters:
                    return (true, true);
                default:
                    return (false, false);
            }
        }

        /// <summary>
        /// Checks whether a family file's saved Revit format year is newer than the running Revit version.
        /// </summary>
        public static bool IsFileNewerThanRevit(string fileFormatString, string runningRevitVersion, out int fileYear, out int runningYear)
        {
            fileYear = ExtractYear(fileFormatString);
            runningYear = ExtractYear(runningRevitVersion);
            return fileYear > 0 && runningYear > 0 && fileYear > runningYear;
        }

        /// <summary>
        /// Parses a Revit type-catalog .txt file (e.g. `,Width##LENGTH##MILLIMETERS,Height##LENGTH##MILLIMETERS`).
        /// </summary>
        public static bool TryParseTypeCatalog(string content, out FamilyTypeCatalog catalog, out string error)
        {
            catalog = null;
            error = null;
            if (string.IsNullOrWhiteSpace(content))
            {
                error = "Type catalog file is empty.";
                return false;
            }

            string normalized = content.Replace("\r\n", "\n").Replace("\r", "\n");
            string[] lines = normalized.Split('\n');

            // Find first non-empty header line
            int headerIdx = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(lines[i])) { headerIdx = i; break; }
            }
            if (headerIdx < 0)
            {
                error = "Type catalog has no header line.";
                return false;
            }

            List<string> headerCells = SplitCsvLine(lines[headerIdx]);
            if (headerCells.Count < 2)
            {
                error = "Type catalog header must contain a leading empty column and at least one parameter column.";
                return false;
            }

            var cat = new FamilyTypeCatalog();
            for (int c = 1; c < headerCells.Count; c++)
            {
                string raw = headerCells[c].Trim();
                string[] parts = raw.Split(new[] { "##" }, StringSplitOptions.None);
                cat.Columns.Add(new TypeCatalogColumn
                {
                    Name = parts[0].Trim(),
                    Spec = parts.Length > 1 ? parts[1].Trim() : string.Empty,
                    Unit = parts.Length > 2 ? parts[2].Trim() : string.Empty
                });
            }

            for (int i = headerIdx + 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                List<string> rowCells = SplitCsvLine(lines[i]);
                if (rowCells.Count == 0) continue;

                string typeName = rowCells[0].Trim();
                if (string.IsNullOrEmpty(typeName)) continue;

                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int c = 0; c < cat.Columns.Count && c + 1 < rowCells.Count; c++)
                {
                    values[cat.Columns[c].Name] = rowCells[c + 1].Trim();
                }

                if (!cat.Rows.ContainsKey(typeName))
                {
                    cat.TypeNames.Add(typeName);
                    cat.Rows[typeName] = values;
                }
            }

            catalog = cat;
            return true;
        }

        /// <summary>
        /// Validates caller-supplied placement inputs against a family's Revit FamilyPlacementType
        /// and returns the exact placement strategy or a corrective error message.
        /// </summary>
        public static bool ValidatePlacementInputs(
            FamilyPlacementKind kind,
            bool hasPoint,
            bool hasHost,
            bool hasLine,
            out string strategy,
            out string error,
            out string fix)
        {
            strategy = null;
            error = null;
            fix = null;

            switch (kind)
            {
                case FamilyPlacementKind.OneLevelBased:
                    if (!hasPoint)
                    {
                        error = "OneLevelBased family requires 'pointMm' (and optional 'level').";
                        fix = "Pass pointMm: [x, y, z] in mm (and optional level / elevationOffsetMm).";
                        return false;
                    }
                    strategy = "NewFamilyInstance(point, symbol, level, NonStructural)";
                    return true;

                case FamilyPlacementKind.TwoLevelsBased:
                    if (!hasPoint)
                    {
                        error = "TwoLevelsBased family requires 'pointMm' (and optional 'level' + 'topLevel').";
                        fix = "Pass pointMm: [x, y, z] in mm, level, and optional topLevel.";
                        return false;
                    }
                    strategy = "NewFamilyInstance(point, symbol, level, NonStructural) + topLevel";
                    return true;

                case FamilyPlacementKind.OneLevelBasedHosted:
                    if (!hasHost || !hasPoint)
                    {
                        error = "Hosted family (OneLevelBasedHosted) requires both 'hostId' (wall/floor/ceiling) and 'pointMm'.";
                        fix = "Pass hostId (e.g. a Wall, Floor, or Ceiling id) and pointMm: [x, y, z] in mm.";
                        return false;
                    }
                    strategy = "NewFamilyInstance(point, symbol, host, level, NonStructural)";
                    return true;

                case FamilyPlacementKind.WorkPlaneBased:
                    if (!hasPoint)
                    {
                        error = "WorkPlaneBased family requires 'pointMm' (plus optional 'hostId' for nearest face placement, or 'level').";
                        fix = "Pass pointMm: [x, y, z] in mm and optionally hostId to host on the nearest face.";
                        return false;
                    }
                    strategy = hasHost
                        ? "NewFamilyInstance(nearestFaceRef, point, refDir, symbol)"
                        : "NewFamilyInstance(point, symbol, level, NonStructural)";
                    return true;

                case FamilyPlacementKind.CurveBased:
                case FamilyPlacementKind.CurveBasedDetail:
                    if (!hasLine)
                    {
                        error = $"{kind} family is line-based and requires 'startMm' and 'endMm'.";
                        fix = "Pass startMm: [x1,y1,z1] and endMm: [x2,y2,z2] in mm.";
                        return false;
                    }
                    strategy = kind == FamilyPlacementKind.CurveBasedDetail
                        ? "NewFamilyInstance(line, symbol, view)"
                        : "NewFamilyInstance(line, symbol, level, NonStructural)";
                    return true;

                case FamilyPlacementKind.ViewBased:
                    if (!hasPoint)
                    {
                        error = "ViewBased (2D detail/annotation) family requires 'pointMm' (and active or named view).";
                        fix = "Pass pointMm: [x, y, z] in mm and optional viewId/viewName.";
                        return false;
                    }
                    strategy = "NewFamilyInstance(point, symbol, view)";
                    return true;

                default:
                    error = $"Family placement type '{kind}' is not supported by generic place_family_instance.";
                    fix = "Use a standard level-based, hosted, face/work-plane-based, line-based, or view-based loadable family.";
                    return false;
            }
        }

        private static bool IsRevitBackupFileName(string nameWithoutExt)
        {
            if (string.IsNullOrEmpty(nameWithoutExt) || nameWithoutExt.Length < 6) return false;
            int dot = nameWithoutExt.LastIndexOf('.');
            if (dot < 0 || nameWithoutExt.Length - dot - 1 != 4) return false;
            for (int i = dot + 1; i < nameWithoutExt.Length; i++)
            {
                if (!char.IsDigit(nameWithoutExt[i])) return false;
            }
            return true;
        }

        private static int ExtractYear(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            Match m = YearRegex.Match(text);
            return m.Success && int.TryParse(m.Groups[1].Value, out int y) ? y : 0;
        }

        private static List<string> SplitCsvLine(string line)
        {
            var cells = new List<string>();
            var sb = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else sb.Append(c);
                }
                else
                {
                    if (c == '"') inQuotes = true;
                    else if (c == ',') { cells.Add(sb.ToString()); sb.Clear(); }
                    else sb.Append(c);
                }
            }
            cells.Add(sb.ToString());
            return cells;
        }
    }
}
