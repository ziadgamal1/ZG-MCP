using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z4SheetTools
    {
        public static void RegisterAll(ToolRegistry registry, RevitDispatcher dispatcher)
        {
            Register(registry, dispatcher, Z4ToolSchemas.CreateSheets, HandleCreateSheets);
            Register(registry, dispatcher, Z4ToolSchemas.PlaceViewsOnSheet, HandlePlaceViewsOnSheet);
            Register(registry, dispatcher, Z4ToolSchemas.ListSheets, HandleListSheets);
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
        // 1. create_sheets
        // =====================================================================
        private static ToolResult HandleCreateSheets(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!(args?["sheets"] is JArray sheetsArr) || sheetsArr.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'sheets' array.", "Example: sheets: [{\"number\":\"M-101\",\"name\":\"Level 1 HVAC Plan\"}].");

            if (!RevitModellingHelpers.CheckBatchLimit(sheetsArr.Count, "sheets", out ToolResult batchErr))
                return batchErr;

            var existingNumbers = new HashSet<string>(
                new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().Select(s => s.SheetNumber),
                StringComparer.OrdinalIgnoreCase);

            string defaultTbName = args?["titleBlock"]?.Value<string>();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create {sheetsArr.Count} sheet(s)", dryRun, warnings =>
            {
                var created = new JArray();
                var batchNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < sheetsArr.Count; i++)
                {
                    if (!(sheetsArr[i] is JObject item))
                        return ToolResult.Error("INVALID_PARAMS", $"Sheet item {i} must be an object.", "Include number and name.");

                    string num = item["number"]?.Value<string>()?.Trim();
                    string name = item["name"]?.Value<string>()?.Trim();
                    if (string.IsNullOrEmpty(num) || string.IsNullOrEmpty(name))
                        return ToolResult.Error("INVALID_PARAMS", $"Sheet item {i} requires non-empty 'number' and 'name'.", "Pass e.g. number: 'M-101', name: 'Level 1 Plan'.");

                    if (existingNumbers.Contains(num) || !batchNumbers.Add(num))
                    {
                        return ToolResult.Error(
                            "SHEET_NUMBER_EXISTS",
                            $"Sheet number '{num}' already exists (or is duplicated in the request).",
                            "Choose a unique sheet number not already listed in list_sheets.");
                    }

                    string tbName = item["titleBlock"]?.Value<string>() ?? defaultTbName;
                    long? tbId = item["titleBlockId"]?.Value<long?>();
                    FamilySymbol tbSym = RevitModellingHelpers.ResolveElementType<FamilySymbol>(
                        doc, tbId, tbName, BuiltInCategory.OST_TitleBlocks, out ToolResult tbErr);
                    if (tbSym == null) return tbErr;

                    ViewSheet sheet = ViewSheet.Create(doc, tbSym.Id);
                    sheet.SheetNumber = num;
                    sheet.Name = name;

                    long sid = RevitCompat.GetIdValue(sheet.Id);
                    created.Add(new JObject
                    {
                        ["id"] = sid,
                        ["number"] = sheet.SheetNumber,
                        ["name"] = sheet.Name,
                        ["titleBlock"] = RevitModellingHelpers.FormatTypeLabel(tbSym)
                    });
                }

                return ToolResult.Ok(
                    $"Created {created.Count} sheet(s).",
                    new JObject
                    {
                        ["ids"] = new JArray(created.Select(c => c["id"])),
                        ["sheets"] = created
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 2. place_views_on_sheet
        // =====================================================================
        private static ToolResult HandlePlaceViewsOnSheet(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            ViewSheet sheet = ResolveSheet(doc, args?["sheetId"]?.Value<long?>(), args?["sheetNumber"]?.Value<string>(), out ToolResult shErr);
            if (sheet == null) return shErr;

            if (!(args?["views"] is JArray viewsArr) || viewsArr.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'views' array.", "Pass views: [{\"viewId\":12345}].");

            if (!RevitModellingHelpers.CheckBatchLimit(viewsArr.Count, "viewports", out ToolResult batchErr))
                return batchErr;

            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, new[] { sheet.Id }, out ToolResult wsErr))
                return wsErr;

            string layoutMode = (args?["layout"]?.Value<string>() ?? "auto").Trim().ToLowerInvariant();
            double gapMm = args?["gapMm"]?.Value<double?>() ?? 15.0;
            string vpTypeName = args?["viewportType"]?.Value<string>()?.Trim();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            // Build existing sheet placement map to refuse views already placed on another sheet.
            Dictionary<long, string> placedMap = BuildPlacedViewSheetMap(doc);

            var resolvedViews = new List<(View View, double? XMm, double? YMm)>();
            foreach (JToken tok in viewsArr)
            {
                if (!(tok is JObject item))
                    return ToolResult.Error("INVALID_PARAMS", "Each entry in 'views' must be an object.", "Pass viewId or viewName.");

                View v = ResolvePlaceableView(doc, item["viewId"]?.Value<long?>(), item["viewName"]?.Value<string>(), out ToolResult vErr);
                if (v == null) return vErr;

                long vid = RevitCompat.GetIdValue(v.Id);
                if (v.ViewType != ViewType.Legend && placedMap.TryGetValue(vid, out string existingSheetNum))
                {
                    return ToolResult.Error(
                        "VIEW_ALREADY_ON_SHEET",
                        $"View '{v.Name}' (id {vid}) is already placed on sheet '{existingSheetNum}'.",
                        "Duplicate the view first or choose a view not yet on a sheet.");
                }

                if (!Viewport.CanAddViewToSheet(doc, sheet.Id, v.Id))
                {
                    return ToolResult.Error(
                        "CANNOT_PLACE_VIEW",
                        $"Revit refused to place view '{v.Name}' ({v.ViewType}) on sheet '{sheet.SheetNumber}'.",
                        "Verify the view is not a template, schedule, or already placed on another sheet.");
                }

                resolvedViews.Add((v, item["xMm"]?.Value<double?>(), item["yMm"]?.Value<double?>()));
            }

            ElementType vpType = null;
            if (!string.IsNullOrEmpty(vpTypeName))
            {
                var vpTypes = new FilteredElementCollector(doc)
                    .OfClass(typeof(ElementType))
                    .Cast<ElementType>()
                    .Where(et => et.FamilyName != null && et.FamilyName.Equals("Viewport", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                vpType = vpTypes.FirstOrDefault(t => t.Name.Equals(vpTypeName, StringComparison.OrdinalIgnoreCase));
                if (vpType == null)
                {
                    string avail = string.Join(", ", vpTypes.Select(t => t.Name));
                    return ToolResult.Error("TYPE_NOT_FOUND", $"Viewport type '{vpTypeName}' not found.", $"Available viewport types: {avail}.");
                }
            }

            Rect2Mm usableAreaMm = ComputeTitleBlockUsableAreaMm(doc, sheet);

            return RevitTransactionHelper.RunWrite(doc, $"ZG: place {resolvedViews.Count} view(s) on sheet '{sheet.SheetNumber}'", dryRun, warnings =>
            {
                // Estimate paper sizes (mm) from view outline / scale for auto-packing.
                var sizes = resolvedViews.Select(rv => EstimatePaperSizeMm(rv.View)).ToList();
                List<SheetViewportPlacementMm> autoPlan = DocumentationMath.PackViewportsInUsableArea(usableAreaMm, sizes, gapMm);

                var placed = new JArray();
                for (int i = 0; i < resolvedViews.Count; i++)
                {
                    var (view, xMm, yMm) = resolvedViews[i];
                    double cxMm, cyMm;

                    if (layoutMode == "explicit" || (xMm.HasValue && yMm.HasValue))
                    {
                        cxMm = xMm ?? autoPlan[i].CenterXMm;
                        cyMm = yMm ?? autoPlan[i].CenterYMm;
                    }
                    else
                    {
                        cxMm = autoPlan[i].CenterXMm;
                        cyMm = autoPlan[i].CenterYMm;
                        if (!autoPlan[i].FitsInsideSheet)
                            warnings.Add($"Viewport for '{view.Name}' may extend outside the title block usable area.");
                    }

                    XYZ ptFt = new XYZ(UnitConverter.MmToFeet(cxMm), UnitConverter.MmToFeet(cyMm), 0.0);
                    Viewport vp = Viewport.Create(doc, sheet.Id, view.Id, ptFt);
                    if (vpType != null)
                        vp.ChangeTypeId(vpType.Id);

                    long vpId = RevitCompat.GetIdValue(vp.Id);
                    placed.Add(new JObject
                    {
                        ["viewportId"] = vpId,
                        ["viewId"] = RevitCompat.GetIdValue(view.Id),
                        ["viewName"] = view.Name,
                        ["centerMm"] = new JArray(Math.Round(cxMm, 1), Math.Round(cyMm, 1))
                    });
                }

                return ToolResult.Ok(
                    $"Placed {placed.Count} view(s) on sheet '{sheet.SheetNumber} - {sheet.Name}'.",
                    new JObject
                    {
                        ["ids"] = new JArray(placed.Select(p => p["viewportId"])),
                        ["sheetId"] = RevitCompat.GetIdValue(sheet.Id),
                        ["sheetNumber"] = sheet.SheetNumber,
                        ["viewports"] = placed
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 3. list_sheets (ReadOnly, paginated)
        // =====================================================================
        private static ToolResult HandleListSheets(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string cursor = args?["cursor"]?.Value<string>();
            if (!Pagination.TryParseCursor(cursor, out int offset))
                return ToolResult.Error("INVALID_PARAMS", $"Invalid cursor '{cursor}'.", "Pass previous nextCursor or omit.");

            int limit = args?["limit"]?.Value<int?>() ?? Pagination.DefaultLimit;
            string numContains = args?["numberContains"]?.Value<string>()?.Trim();
            string nameContains = args?["nameContains"]?.Value<string>()?.Trim();

            var sheets = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewSheet))
                .Cast<ViewSheet>()
                .Where(s => s != null && !s.IsPlaceholder)
                .OrderBy(s => s.SheetNumber, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var items = new List<JObject>();
            foreach (ViewSheet s in sheets)
            {
                if (!string.IsNullOrEmpty(numContains) && s.SheetNumber.IndexOf(numContains, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (!string.IsNullOrEmpty(nameContains) && s.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                ICollection<ElementId> placedViewIds = s.GetAllPlacedViews();
                FamilyInstance tb = new FilteredElementCollector(doc, s.Id)
                    .OfCategory(BuiltInCategory.OST_TitleBlocks)
                    .OfClass(typeof(FamilyInstance))
                    .Cast<FamilyInstance>()
                    .FirstOrDefault();

                items.Add(new JObject
                {
                    ["id"] = RevitCompat.GetIdValue(s.Id),
                    ["number"] = s.SheetNumber,
                    ["name"] = s.Name,
                    ["titleBlock"] = tb?.Symbol != null ? RevitModellingHelpers.FormatTypeLabel(tb.Symbol) : null,
                    ["viewportCount"] = placedViewIds?.Count ?? 0,
                    ["currentRevision"] = s.get_Parameter(BuiltInParameter.SHEET_CURRENT_REVISION)?.AsString()
                });
            }

            PagedResult<JObject> page = Pagination.Paginate(items, offset, limit, ResultSizer.DefaultMaxBytes);
            return ToolResult.Ok(
                $"Found {page.Total} sheet(s); returning {page.Returned} (offset {page.Offset}).",
                new JObject
                {
                    ["total"] = page.Total,
                    ["returned"] = page.Returned,
                    ["offset"] = page.Offset,
                    ["hasMore"] = page.HasMore,
                    ["nextCursor"] = page.NextCursor,
                    ["sheets"] = new JArray(page.Items)
                });
        }

        private static ViewSheet ResolveSheet(Document doc, long? sheetId, string sheetNumber, out ToolResult error)
        {
            error = null;
            if (sheetId.HasValue)
            {
                ViewSheet byId = doc.GetElement(RevitCompat.CreateElementId(sheetId.Value)) as ViewSheet;
                if (byId != null) return byId;
                error = ToolResult.Error("SHEET_NOT_FOUND", $"Sheet id {sheetId.Value} not found.", "Call list_sheets to see valid sheet ids.");
                return null;
            }

            if (!string.IsNullOrWhiteSpace(sheetNumber))
            {
                var all = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().ToList();
                ViewSheet match = all.FirstOrDefault(s => s.SheetNumber.Equals(sheetNumber.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;

                List<string> closest = ModellingMath.FindClosestNames(sheetNumber, all.Select(s => s.SheetNumber), 5);
                error = ToolResult.Error("SHEET_NOT_FOUND", $"Sheet '{sheetNumber}' not found.", $"Closest sheet numbers: {string.Join(", ", closest)}.");
                return null;
            }

            error = ToolResult.Error("INVALID_PARAMS", "Provide 'sheetId' or 'sheetNumber'.", "Call list_sheets to find target sheet.");
            return null;
        }

        private static View ResolvePlaceableView(Document doc, long? viewId, string viewName, out ToolResult error)
        {
            error = null;
            if (viewId.HasValue)
            {
                View v = doc.GetElement(RevitCompat.CreateElementId(viewId.Value)) as View;
                if (v != null) return v;
                error = ToolResult.Error("VIEW_NOT_FOUND", $"View id {viewId.Value} not found.", "Call list_views to see valid view ids.");
                return null;
            }

            if (!string.IsNullOrWhiteSpace(viewName))
            {
                var all = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => v != null && !v.IsTemplate).ToList();
                View match = all.FirstOrDefault(v => v.Name.Equals(viewName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;

                List<string> closest = ModellingMath.FindClosestNames(viewName, all.Select(v => v.Name), 5);
                error = ToolResult.Error("VIEW_NOT_FOUND", $"View '{viewName}' not found.", $"Closest views: {string.Join(", ", closest)}.");
                return null;
            }

            error = ToolResult.Error("INVALID_PARAMS", "Each view item requires 'viewId' or 'viewName'.", "Pass viewId from list_views.");
            return null;
        }

        private static Dictionary<long, string> BuildPlacedViewSheetMap(Document doc)
        {
            var sheetNumbers = new Dictionary<long, string>();
            foreach (ViewSheet s in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
                sheetNumbers[RevitCompat.GetIdValue(s.Id)] = s.SheetNumber;

            var map = new Dictionary<long, string>();
            foreach (Viewport vp in new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>())
            {
                long sid = RevitCompat.GetIdValue(vp.SheetId);
                if (sheetNumbers.TryGetValue(sid, out string num))
                    map[RevitCompat.GetIdValue(vp.ViewId)] = num;
            }
            return map;
        }

        private static Rect2Mm ComputeTitleBlockUsableAreaMm(Document doc, ViewSheet sheet)
        {
            FamilyInstance tb = new FilteredElementCollector(doc, sheet.Id)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .OfClass(typeof(FamilyInstance))
                .Cast<FamilyInstance>()
                .FirstOrDefault();

            BoundingBoxXYZ bb = tb?.get_BoundingBox(sheet);
            if (bb != null)
            {
                double minX = UnitConverter.FeetToMm(bb.Min.X) + 25.0;
                double minY = UnitConverter.FeetToMm(bb.Min.Y) + 25.0;
                // Reserve right strip (~100 mm) for title block column on standard A1/A2/A3 sheets.
                double maxX = UnitConverter.FeetToMm(bb.Max.X) - 110.0;
                double maxY = UnitConverter.FeetToMm(bb.Max.Y) - 25.0;
                if (maxX > minX + 100 && maxY > minY + 100)
                    return new Rect2Mm(minX, minY, maxX, maxY);
            }

            // Fallback usable area for A1-like sheet (841x594 mm)
            return new Rect2Mm(30, 30, 700, 560);
        }

        private static (double WidthMm, double HeightMm) EstimatePaperSizeMm(View view)
        {
            try
            {
                BoundingBoxUV outline = view.Outline;
                if (outline != null)
                {
                    double w = UnitConverter.FeetToMm(Math.Abs(outline.Max.U - outline.Min.U));
                    double h = UnitConverter.FeetToMm(Math.Abs(outline.Max.V - outline.Min.V));
                    if (w > 20 && h > 20 && w < 2000 && h < 2000)
                        return (w, h);
                }
            }
            catch { }
            return (220.0, 160.0);
        }
    }
}
