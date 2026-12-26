using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z4ScheduleExportTools
    {
        public static void RegisterAll(ToolRegistry registry, RevitDispatcher dispatcher)
        {
            Register(registry, dispatcher, Z4ToolSchemas.CreateSchedule, HandleCreateSchedule);
            Register(registry, dispatcher, Z4ToolSchemas.ExportScheduleCsv, HandleExportScheduleCsv);
            Register(registry, dispatcher, Z4ToolSchemas.Export, HandleExport);
        }

        private static void Register(
            ToolRegistry registry,
            RevitDispatcher dispatcher,
            ToolSchemaSpec spec,
            Func<UIApplication, JObject, ToolResult> handler)
        {
            registry.Register(new ToolDefinition(
                spec.Name,
                spec.Description,
                spec.InputSchema,
                spec.RequiredPermission,
                (args, ctx) => dispatcher.ExecuteOnRevitThreadAsync(uiApp => handler(uiApp, args), cancellationToken: ctx.CancellationToken)));
        }

        // =====================================================================
        // 8. create_schedule
        // =====================================================================
        private static ToolResult HandleCreateSchedule(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string catStr = args?["category"]?.Value<string>()?.Trim();
            string name = args?["name"]?.Value<string>()?.Trim();
            JArray fieldsArr = args?["fields"] as JArray;

            if (string.IsNullOrEmpty(catStr) || string.IsNullOrEmpty(name) || fieldsArr == null || fieldsArr.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide 'category', 'name', and a non-empty 'fields' array.", "Example: {\"category\":\"Doors\",\"name\":\"Door Schedule\",\"fields\":[\"Mark\",\"Level\"]}.");

            if (!Z0Tools.TryResolveCategoryId(doc, catStr, out ElementId catId))
                return ToolResult.Error("CATEGORY_NOT_FOUND", $"Category '{catStr}' not found.", "Pass a valid Revit category name (e.g. 'Doors', 'Walls', 'Pipes').");

            bool itemize = args?["itemizeEveryInstance"]?.Value<bool?>() ?? true;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create schedule '{name}'", dryRun, warnings =>
            {
                ViewSchedule sched = ViewSchedule.CreateSchedule(doc, catId);
                sched.Name = name;

                ScheduleDefinition def = sched.Definition;
                def.IsItemized = itemize;

                IList<SchedulableField> schedulable = def.GetSchedulableFields();
                var addedFields = new Dictionary<string, ScheduleField>(StringComparer.OrdinalIgnoreCase);

                foreach (JToken fTok in fieldsArr)
                {
                    string fName = fTok.Value<string>()?.Trim();
                    if (string.IsNullOrEmpty(fName)) continue;

                    SchedulableField sf = schedulable.FirstOrDefault(x => x.GetName(doc).Equals(fName, StringComparison.OrdinalIgnoreCase));
                    if (sf == null)
                    {
                        List<string> closest = ModellingMath.FindClosestNames(fName, schedulable.Select(x => x.GetName(doc)), 6);
                        return ToolResult.Error("FIELD_NOT_FOUND", $"Schedulable field '{fName}' not found for '{catStr}'.", $"Closest fields: {string.Join(", ", closest)}.");
                    }

                    ScheduleField added = def.AddField(sf);
                    addedFields[fName] = added;
                }

                // Filters
                if (args?["filters"] is JArray filtersArr)
                {
                    foreach (JToken fltTok in filtersArr)
                    {
                        if (!(fltTok is JObject flt)) continue;
                        string fieldName = flt["field"]?.Value<string>()?.Trim();
                        string opStr = flt["op"]?.Value<string>();
                        string valStr = flt["value"]?.Value<string>();

                        if (string.IsNullOrEmpty(fieldName) || !addedFields.TryGetValue(fieldName, out ScheduleField sf))
                            return ToolResult.Error("INVALID_PARAMS", $"Filter field '{fieldName}' must be included in 'fields'.", "Add the field to 'fields' first.");

                        if (!DocumentationMath.TryParseScheduleFilterOp(opStr, out ScheduleFilterOp op, out string opErr))
                            return ToolResult.Error("INVALID_PARAMS", opErr, "Use a valid schedule filter operator.");

                        ScheduleFilter revitFilter = BuildRevitScheduleFilter(sf.FieldId, op, valStr);
                        def.AddFilter(revitFilter);
                    }
                }

                // Sorting / Grouping
                if (args?["sortBy"] is JArray sortArr)
                {
                    foreach (JToken sTok in sortArr)
                    {
                        if (!(sTok is JObject sObj)) continue;
                        string fieldName = sObj["field"]?.Value<string>()?.Trim();
                        if (string.IsNullOrEmpty(fieldName) || !addedFields.TryGetValue(fieldName, out ScheduleField sf))
                            return ToolResult.Error("INVALID_PARAMS", $"Sort field '{fieldName}' must be included in 'fields'.", "Add the field to 'fields' first.");

                        var sg = new ScheduleSortGroupField(
                            sf.FieldId,
                            sObj["descending"]?.Value<bool?>() == true ? ScheduleSortOrder.Descending : ScheduleSortOrder.Ascending)
                        {
                            ShowHeader = sObj["header"]?.Value<bool?>() ?? false,
                            ShowFooter = sObj["footer"]?.Value<bool?>() ?? false
                        };
                        def.AddSortGroupField(sg);
                    }
                }

                long sid = RevitCompat.GetIdValue(sched.Id);
                return ToolResult.Ok(
                    $"Created schedule '{sched.Name}' (id {sid}) for '{catStr}' with {addedFields.Count} field(s).",
                    new JObject
                    {
                        ["ids"] = new JArray(sid),
                        ["id"] = sid,
                        ["name"] = sched.Name,
                        ["category"] = catStr,
                        ["fieldCount"] = addedFields.Count
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 9. export_schedule_csv (ReadOnly)
        // =====================================================================
        private static ToolResult HandleExportScheduleCsv(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            long? schedId = args?["scheduleId"]?.Value<long?>();
            string schedName = args?["scheduleName"]?.Value<string>()?.Trim();
            ViewSchedule sched = ResolveSchedule(doc, schedId, schedName, out ToolResult sErr);
            if (sched == null) return sErr;

            TableData td = sched.GetTableData();
            TableSectionData body = td.GetSectionData(SectionType.Body);
            int rowCount = body.NumberOfRows;
            int colCount = body.NumberOfColumns;

            var csvRows = new List<string>(rowCount);
            for (int r = 0; r < rowCount; r++)
            {
                var cells = new string[colCount];
                for (int c = 0; c < colCount; c++)
                {
                    cells[c] = EscapeCsvCell(sched.GetCellText(SectionType.Body, r, c));
                }
                csvRows.Add(string.Join(",", cells));
            }

            string outputPath = args?["outputPath"]?.Value<string>()?.Trim();
            if (!string.IsNullOrEmpty(outputPath))
            {
                string dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                string fullCsv = string.Join("\r\n", csvRows) + "\r\n";
                File.WriteAllText(outputPath, fullCsv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                long bytes = new FileInfo(outputPath).Length;

                return ToolResult.Ok(
                    $"Exported schedule '{sched.Name}' ({rowCount} rows, {colCount} cols) to '{outputPath}' ({bytes} bytes).",
                    new JObject
                    {
                        ["scheduleId"] = RevitCompat.GetIdValue(sched.Id),
                        ["scheduleName"] = sched.Name,
                        ["outputPath"] = outputPath,
                        ["rows"] = rowCount,
                        ["columns"] = colCount,
                        ["bytes"] = bytes
                    });
            }

            string cursor = args?["cursor"]?.Value<string>();
            if (!Pagination.TryParseCursor(cursor, out int offset))
                return ToolResult.Error("INVALID_PARAMS", $"Invalid cursor '{cursor}'.", "Pass previous nextCursor or omit.");

            int limit = args?["limit"]?.Value<int?>() ?? Pagination.DefaultLimit;
            PagedResult<string> page = Pagination.Paginate(csvRows, offset, limit, ResultSizer.DefaultMaxBytes);

            return ToolResult.Ok(
                $"Schedule '{sched.Name}': {rowCount} total row(s), returning {page.Returned} (offset {page.Offset}).",
                new JObject
                {
                    ["scheduleId"] = RevitCompat.GetIdValue(sched.Id),
                    ["scheduleName"] = sched.Name,
                    ["columns"] = colCount,
                    ["totalRows"] = page.Total,
                    ["returnedRows"] = page.Returned,
                    ["offset"] = page.Offset,
                    ["hasMore"] = page.HasMore,
                    ["nextCursor"] = page.NextCursor,
                    ["csv"] = string.Join("\n", page.Items)
                });
        }

        // =====================================================================
        // 10. export (PDF / DWG / IFC / NWC with ISO 19650 naming)
        // =====================================================================
        private static ToolResult HandleExport(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string format = args?["format"]?.Value<string>()?.Trim().ToLowerInvariant();
            if (format != "pdf" && format != "dwg" && format != "ifc" && format != "nwc")
                return ToolResult.Error("INVALID_PARAMS", $"Unsupported export format '{format}'.", "Use 'pdf', 'dwg', 'ifc', or 'nwc'.");

            if (format == "nwc" && !OptionalFunctionalityUtils.IsNavisworksExporterAvailable())
            {
                return ToolResult.Error(
                    "NWC_EXPORTER_NOT_INSTALLED",
                    "Autodesk Navisworks NWC Exporter is not installed for this Revit version.",
                    "Install the Autodesk Navisworks NWC Export Utility matching your Revit year, restart Revit, and retry.");
            }

            bool allSheets = args?["allSheets"]?.Value<bool?>() ?? false;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            string folder = args?["folder"]?.Value<string>()?.Trim();
            if (string.IsNullOrEmpty(folder))
            {
                string modelDir = !string.IsNullOrEmpty(doc.PathName) ? Path.GetDirectoryName(doc.PathName) : null;
                folder = !string.IsNullOrEmpty(modelDir)
                    ? Path.Combine(modelDir, "ZG-MCP", "exports")
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZG-MCP", "exports");
            }

            if (!RevitModellingHelpers.TryParseElementIds(args?["viewIds"], "viewIds", out List<ElementId> explicitViewIds, out bool hasViewIds, out ToolResult viewIdErr))
                return viewIdErr;

            var targetViews = new List<View>();
            if (hasViewIds)
            {
                if (explicitViewIds.Count == 0)
                    return ToolResult.Error("INVALID_PARAMS", "'viewIds' was provided as an empty array; refusing to fall back to allSheets or full model.", "Provide at least one view/sheet id or omit 'viewIds'.");

                var missingIds = new List<long>();
                foreach (ElementId eid in explicitViewIds)
                {
                    Element el = doc.GetElement(eid);
                    if (el == null)
                    {
                        missingIds.Add(RevitCompat.GetIdValue(eid));
                    }
                    else if (el is View v && !v.IsTemplate)
                    {
                        targetViews.Add(v);
                    }
                    else
                    {
                        return ToolResult.Error("INVALID_VIEW", $"Element {RevitCompat.GetIdValue(eid)} is not an exportable non-template view.", "Pass valid view or sheet ids from list_views / list_sheets.");
                    }
                }
                if (missingIds.Count > 0)
                    return RevitModellingHelpers.BuildMissingElementsError(missingIds, "viewIds");
            }
            else if (allSheets)
            {
                targetViews = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .Where(s => s != null && !s.IsPlaceholder)
                    .OrderBy(s => s.SheetNumber, StringComparer.OrdinalIgnoreCase)
                    .Cast<View>()
                    .ToList();
            }

            if ((format == "pdf" || format == "dwg") && targetViews.Count == 0)
            {
                return ToolResult.Error("INVALID_PARAMS", $"Format '{format}' requires viewIds or allSheets: true.", "Pass viewIds or set allSheets: true.");
            }

            if (!RevitModellingHelpers.CheckBatchLimit(Math.Max(1, targetViews.Count), "exports", out ToolResult batchErr))
                return batchErr;

            // Validate ISO 19650 naming for EVERY item before touching disk.
            JObject baseNaming = args?["naming"] as JObject;
            var exportPlan = new List<(View View, string BaseFileName, string FullPath)>();

            if (format == "ifc" || format == "nwc")
            {
                View singleView = targetViews.FirstOrDefault();
                Iso19650NamingInput namingInput = BuildNamingInput(baseNaming, singleView, index: 0, defaultType: format == "ifc" ? "M3" : "CR");
                if (!DocumentationMath.TryBuildIso19650FileName(namingInput, out string isoName, out string nErr, out string nFix))
                    return ToolResult.Error("INVALID_ISO19650_NAME", nErr, nFix);

                exportPlan.Add((singleView, isoName, Path.Combine(folder, isoName + "." + format)));
            }
            else
            {
                for (int i = 0; i < targetViews.Count; i++)
                {
                    View v = targetViews[i];
                    Iso19650NamingInput namingInput = BuildNamingInput(baseNaming, v, index: i, defaultType: "DR");
                    if (!DocumentationMath.TryBuildIso19650FileName(namingInput, out string isoName, out string nErr, out string nFix))
                    {
                        return ToolResult.Error("INVALID_ISO19650_NAME", $"Item {i} ('{v.Name}'): {nErr}", nFix);
                    }
                    exportPlan.Add((v, isoName, Path.Combine(folder, isoName + "." + format)));
                }
            }

            if (dryRun)
            {
                var plannedFiles = new JArray(exportPlan.Select(p => new JObject
                {
                    ["viewId"] = p.View != null ? (JToken)RevitCompat.GetIdValue(p.View.Id) : JValue.CreateNull(),
                    ["viewName"] = p.View?.Name,
                    ["fileName"] = p.BaseFileName + "." + format,
                    ["path"] = p.FullPath
                }));

                return ToolResult.Ok(
                    $"[DRY RUN] Validated {exportPlan.Count} ISO 19650 {format.ToUpperInvariant()} export(s) into '{folder}'.",
                    new JObject
                    {
                        ["document"] = doc.Title,
                        ["dryRun"] = true,
                        ["format"] = format,
                        ["folder"] = folder,
                        ["files"] = plannedFiles
                    });
            }

            Directory.CreateDirectory(folder);

            var written = new JArray();
            var warnings = new List<string>();
            string ifcSetup = (args?["ifcSetup"]?.Value<string>() ?? "IFC4").Trim();

            try
            {
                foreach (var item in exportPlan)
                {
                    if (format == "pdf")
                    {
                        var opts = new PDFExportOptions
                        {
                            FileName = item.BaseFileName,
                            Combine = false,
                            HideCropBoundaries = true,
                            HideReferencePlane = true,
                            PaperFormat = ExportPaperFormat.Default
                        };
                        doc.Export(folder, new List<ElementId> { item.View.Id }, opts);
                    }
                    else if (format == "dwg")
                    {
                        var opts = new DWGExportOptions
                        {
                            MergedViews = true,
                            ExportOfSolids = SolidGeometry.ACIS
                        };
                        doc.Export(folder, item.BaseFileName, new List<ElementId> { item.View.Id }, opts);
                    }
                    else if (format == "ifc")
                    {
                        var opts = new IFCExportOptions
                        {
                            FileVersion = ifcSetup.IndexOf("2x3", StringComparison.OrdinalIgnoreCase) >= 0
                                ? IFCVersion.IFC2x3CV2
                                : IFCVersion.IFC4
                        };
                        if (item.View != null)
                            opts.FilterViewId = item.View.Id;

                        ToolResult rollbackErr = RevitTransactionHelper.RunRolledBack(doc, "ZG: IFC export", _ =>
                        {
                            doc.Export(folder, item.BaseFileName + ".ifc", opts);
                        });
                        if (rollbackErr != null)
                            return rollbackErr;
                    }
                    else if (format == "nwc")
                    {
                        var opts = new NavisworksExportOptions
                        {
                            ExportScope = item.View != null ? NavisworksExportScope.View : NavisworksExportScope.Model
                        };
                        if (item.View != null)
                            opts.ViewId = item.View.Id;
                        doc.Export(folder, item.BaseFileName + ".nwc", opts);
                    }

                    string actualPath = File.Exists(item.FullPath)
                        ? item.FullPath
                        : Directory.GetFiles(folder, item.BaseFileName + "*." + format).FirstOrDefault() ?? item.FullPath;

                    long sizeBytes = File.Exists(actualPath) ? new FileInfo(actualPath).Length : 0;
                    written.Add(new JObject
                    {
                        ["viewId"] = item.View != null ? (JToken)RevitCompat.GetIdValue(item.View.Id) : JValue.CreateNull(),
                        ["viewName"] = item.View?.Name,
                        ["path"] = actualPath,
                        ["bytes"] = sizeBytes
                    });
                }
            }
            catch (Exception ex)
            {
                return ToolResult.Error("EXPORT_FAILED", $"Export to {format.ToUpperInvariant()} failed: {ex.Message}", "Check folder permissions and view/model state.");
            }

            return ToolResult.Ok(
                $"Exported {written.Count} {format.ToUpperInvariant()} file(s) with ISO 19650 naming to '{folder}'.",
                new JObject
                {
                    ["document"] = doc.Title,
                    ["format"] = format,
                    ["folder"] = folder,
                    ["files"] = written
                },
                warnings);
        }

        private static Iso19650NamingInput BuildNamingInput(JObject baseNaming, View view, int index, string defaultType)
        {
            string FromArgOrSheet(string jsonKey, string sheetParamName, string fallback = null)
            {
                // Per-sheet parameter overrides if present and non-empty; else baseNaming[jsonKey].
                if (view != null)
                {
                    Parameter p = view.LookupParameter(sheetParamName);
                    if (p != null && p.HasValue)
                    {
                        string sv = p.AsString();
                        if (!string.IsNullOrWhiteSpace(sv)) return sv.Trim();
                    }
                }
                string fromArg = baseNaming?[jsonKey]?.Value<string>()?.Trim();
                if (!string.IsNullOrEmpty(fromArg)) return fromArg;
                return fallback;
            }

            string number = FromArgOrSheet("number", "ISO_Number", null);
            if (!string.IsNullOrEmpty(number) && index > 0 && int.TryParse(number, out int baseNum))
            {
                // Only auto-increment when number came from shared baseNaming (not per-sheet ISO_Number)
                Parameter sheetNumParam = view?.LookupParameter("ISO_Number");
                if (sheetNumParam == null || !sheetNumParam.HasValue || string.IsNullOrWhiteSpace(sheetNumParam.AsString()))
                {
                    number = (baseNum + index).ToString(new string('0', number.Length), CultureInfo.InvariantCulture);
                }
            }

            return new Iso19650NamingInput
            {
                Project = FromArgOrSheet("project", "ISO_Project"),
                Originator = FromArgOrSheet("originator", "ISO_Originator"),
                Volume = FromArgOrSheet("volume", "ISO_Volume"),
                Level = FromArgOrSheet("level", "ISO_Level"),
                Type = FromArgOrSheet("type", "ISO_Type", defaultType),
                Role = FromArgOrSheet("role", "ISO_Role"),
                Number = number,
                Status = FromArgOrSheet("status", "ISO_Status"),
                Revision = FromArgOrSheet("revision", "ISO_Revision")
            };
        }

        private static ViewSchedule ResolveSchedule(Document doc, long? id, string name, out ToolResult error)
        {
            error = null;
            if (id.HasValue)
            {
                ViewSchedule vs = doc.GetElement(RevitCompat.CreateElementId(id.Value)) as ViewSchedule;
                if (vs != null) return vs;
                error = ToolResult.Error("SCHEDULE_NOT_FOUND", $"Schedule id {id.Value} not found.", "Call list_views with type:'schedule' to find schedule ids.");
                return null;
            }

            if (!string.IsNullOrWhiteSpace(name))
            {
                var all = new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().Where(s => !s.IsTitleblockRevisionSchedule).ToList();
                ViewSchedule match = all.FirstOrDefault(s => s.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;

                List<string> closest = ModellingMath.FindClosestNames(name, all.Select(s => s.Name), 5);
                error = ToolResult.Error("SCHEDULE_NOT_FOUND", $"Schedule '{name}' not found.", $"Closest schedules: {string.Join(", ", closest)}.");
                return null;
            }

            error = ToolResult.Error("INVALID_PARAMS", "Provide 'scheduleId' or 'scheduleName'.", "Call list_views with type:'schedule'.");
            return null;
        }

        private static ScheduleFilter BuildRevitScheduleFilter(ScheduleFieldId fieldId, ScheduleFilterOp op, string valStr)
        {
            ScheduleFilterType ft;
            switch (op)
            {
                case ScheduleFilterOp.Equals: ft = ScheduleFilterType.Equal; break;
                case ScheduleFilterOp.NotEquals: ft = ScheduleFilterType.NotEqual; break;
                case ScheduleFilterOp.GreaterThan: ft = ScheduleFilterType.GreaterThan; break;
                case ScheduleFilterOp.GreaterOrEqual: ft = ScheduleFilterType.GreaterThanOrEqual; break;
                case ScheduleFilterOp.LessThan: ft = ScheduleFilterType.LessThan; break;
                case ScheduleFilterOp.LessOrEqual: ft = ScheduleFilterType.LessThanOrEqual; break;
                case ScheduleFilterOp.Contains: ft = ScheduleFilterType.Contains; break;
                case ScheduleFilterOp.NotContains: ft = ScheduleFilterType.NotContains; break;
                case ScheduleFilterOp.BeginsWith: ft = ScheduleFilterType.BeginsWith; break;
                case ScheduleFilterOp.EndsWith: ft = ScheduleFilterType.EndsWith; break;
                case ScheduleFilterOp.HasValue: return new ScheduleFilter(fieldId, ScheduleFilterType.HasValue);
                case ScheduleFilterOp.HasNoValue: return new ScheduleFilter(fieldId, ScheduleFilterType.HasNoValue);
                default: ft = ScheduleFilterType.Equal; break;
            }

            if (double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double dVal) &&
                (ft == ScheduleFilterType.GreaterThan || ft == ScheduleFilterType.GreaterThanOrEqual ||
                 ft == ScheduleFilterType.LessThan || ft == ScheduleFilterType.LessThanOrEqual))
            {
                return new ScheduleFilter(fieldId, ft, dVal);
            }

            return new ScheduleFilter(fieldId, ft, valStr ?? string.Empty);
        }

        private static string EscapeCsvCell(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            if (text.Contains(",") || text.Contains("\"") || text.Contains("\n") || text.Contains("\r"))
                return "\"" + text.Replace("\"", "\"\"") + "\"";
            return text;
        }
    }
}
