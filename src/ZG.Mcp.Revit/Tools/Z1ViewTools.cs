using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z1ViewTools
    {
        public static void RegisterAll(ToolRegistry registry, RevitDispatcher dispatcher)
        {
            registry.Register(FromSpec(Z1ToolSchemas.ListViews, (args, ctx) =>
                dispatcher.ExecuteOnRevitThreadAsync(uiApp => HandleListViews(uiApp, args), cancellationToken: ctx.CancellationToken)));

            registry.Register(FromSpec(Z1ToolSchemas.OpenView, (args, ctx) =>
                dispatcher.ExecuteOnRevitThreadAsync(uiApp => HandleOpenView(uiApp, args), cancellationToken: ctx.CancellationToken)));

            registry.Register(FromSpec(Z1ToolSchemas.CreateView, (args, ctx) =>
                dispatcher.ExecuteOnRevitThreadAsync(uiApp => HandleCreateView(uiApp, args), cancellationToken: ctx.CancellationToken)));

            registry.Register(FromSpec(Z1ToolSchemas.SetViewRange, (args, ctx) =>
                dispatcher.ExecuteOnRevitThreadAsync(uiApp => HandleSetViewRange(uiApp, args), cancellationToken: ctx.CancellationToken)));

            registry.Register(FromSpec(Z1ToolSchemas.CropView, (args, ctx) =>
                dispatcher.ExecuteOnRevitThreadAsync(uiApp => HandleCropView(uiApp, args), cancellationToken: ctx.CancellationToken)));

            registry.Register(FromSpec(Z1ToolSchemas.SetViewProperties, (args, ctx) =>
                dispatcher.ExecuteOnRevitThreadAsync(uiApp => HandleSetViewProperties(uiApp, args), cancellationToken: ctx.CancellationToken)));

            registry.Register(FromSpec(Z1ToolSchemas.ApplyViewTemplate, (args, ctx) =>
                dispatcher.ExecuteOnRevitThreadAsync(uiApp => HandleApplyViewTemplate(uiApp, args), cancellationToken: ctx.CancellationToken)));

            registry.Register(FromSpec(Z1ToolSchemas.IsolateElements, (args, ctx) =>
                dispatcher.ExecuteOnRevitThreadAsync(uiApp => HandleIsolateElements(uiApp, args), cancellationToken: ctx.CancellationToken)));

            registry.Register(FromSpec(Z1ToolSchemas.ViewCapture, (args, ctx) =>
                dispatcher.ExecuteOnRevitThreadAsync(uiApp => HandleViewCapture(uiApp, args), cancellationToken: ctx.CancellationToken)));
        }

        private static ToolDefinition FromSpec(
            ToolSchemaSpec spec,
            Func<JObject, ToolExecutionContext, System.Threading.Tasks.Task<ToolResult>> handler)
        {
            return new ToolDefinition(spec.Name, spec.Description, spec.InputSchema, spec.RequiredPermission, handler);
        }

        // =====================================================================
        // 1. list_views
        // =====================================================================
        private static ToolResult HandleListViews(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string cursor = args?["cursor"]?.Value<string>();
            if (!Pagination.TryParseCursor(cursor, out int offset))
            {
                return ToolResult.Error("INVALID_PARAMS", $"Invalid cursor '{cursor}'.", "Pass the exact nextCursor from a previous call or omit cursor.");
            }

            int limit = args?["limit"]?.Value<int?>() ?? Pagination.DefaultLimit;
            string typeFilter = args?["type"]?.Value<string>()?.Trim().ToLowerInvariant();
            string levelFilter = args?["level"]?.Value<string>()?.Trim();
            string nameContains = args?["nameContains"]?.Value<string>()?.Trim();
            bool? isTemplateFilter = args?["isTemplate"]?.Value<bool?>();
            bool? onSheetFilter = args?["onSheet"]?.Value<bool?>();

            Dictionary<long, string> viewToSheetNumber = BuildViewSheetMap(doc);

            var allViews = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .Cast<View>()
                .Where(v => v != null && !IsInternalSystemView(v))
                .OrderBy(v => v.ViewType.ToString(), StringComparer.OrdinalIgnoreCase)
                .ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase);

            var matches = new List<JObject>();
            foreach (View v in allViews)
            {
                string shortType = MapShortViewType(v.ViewType);
                if (!string.IsNullOrEmpty(typeFilter) && !string.Equals(shortType, typeFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (isTemplateFilter.HasValue && v.IsTemplate != isTemplateFilter.Value)
                    continue;

                if (!string.IsNullOrEmpty(nameContains) &&
                    v.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                string lvlName = v.GenLevel?.Name;
                if (!string.IsNullOrEmpty(levelFilter) &&
                    (lvlName == null || lvlName.IndexOf(levelFilter, StringComparison.OrdinalIgnoreCase) < 0))
                    continue;

                long vid = RevitCompat.GetIdValue(v.Id);
                bool onSheet = viewToSheetNumber.TryGetValue(vid, out string sheetNumber);
                if (onSheetFilter.HasValue && onSheet != onSheetFilter.Value)
                    continue;

                string templateName = null;
                if (!v.IsTemplate && RevitCompat.IsValidId(v.ViewTemplateId))
                {
                    templateName = doc.GetElement(v.ViewTemplateId)?.Name;
                }

                matches.Add(new JObject
                {
                    ["id"] = vid,
                    ["name"] = v.Name,
                    ["type"] = shortType,
                    ["viewType"] = v.ViewType.ToString(),
                    ["level"] = lvlName,
                    ["scale"] = v.Scale,
                    ["isTemplate"] = v.IsTemplate,
                    ["template"] = templateName,
                    ["onSheet"] = onSheet,
                    ["sheetNumber"] = onSheet ? sheetNumber : null
                });
            }

            PagedResult<JObject> page = Pagination.Paginate(matches, offset, limit, ResultSizer.DefaultMaxBytes);
            var warnings = new List<string>();
            if (page.TruncatedBySize)
                warnings.Add($"Page trimmed to {page.Returned} view(s) to stay within the 16 KB response cap.");

            var data = new JObject
            {
                ["items"] = new JArray(page.Items),
                ["total"] = page.Total,
                ["returned"] = page.Returned,
                ["offset"] = page.Offset,
                ["limit"] = page.Limit,
                ["hasMore"] = page.HasMore,
                ["nextCursor"] = page.NextCursor
            };

            return ToolResult.Ok($"Found {page.Total} view(s); returning {page.Returned} (offset {page.Offset}).", data, warnings);
        }

        // =====================================================================
        // 2. open_view
        // =====================================================================
        private static ToolResult HandleOpenView(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            UIDocument activeUiDoc = uiApp.ActiveUIDocument;
            if (activeUiDoc == null || activeUiDoc.Document == null || !activeUiDoc.Document.Equals(doc))
            {
                return ToolResult.Error(
                    "DOCUMENT_NOT_ACTIVE",
                    $"Document '{doc.Title}' is not the active UI document.",
                    "Activate that document in Revit first, then call open_view.");
            }

            long? id = args?["id"]?.Value<long?>();
            string name = args?["name"]?.Value<string>();
            if (!id.HasValue && string.IsNullOrWhiteSpace(name))
            {
                return ToolResult.Error("INVALID_PARAMS", "Provide either 'id' or 'name'.", "Call list_views to find valid view ids or names.");
            }

            View view = ResolveView(doc, uiApp, id, name, allowActiveDefault: false, out ToolResult viewErr);
            if (view == null) return viewErr;

            if (view.IsTemplate)
            {
                return ToolResult.Error("INVALID_VIEW", $"'{view.Name}' is a view template and cannot be opened.", "Choose a non-template view from list_views (isTemplate: false).");
            }

            activeUiDoc.RequestViewChange(view);

            return ToolResult.Ok(
                $"Requested activation of view '{view.Name}' ({view.ViewType}, id {RevitCompat.GetIdValue(view.Id)}).",
                new JObject
                {
                    ["id"] = RevitCompat.GetIdValue(view.Id),
                    ["name"] = view.Name,
                    ["type"] = MapShortViewType(view.ViewType),
                    ["viewType"] = view.ViewType.ToString()
                });
        }

        // =====================================================================
        // 3. create_view
        // =====================================================================
        private static ToolResult HandleCreateView(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string kind = args?["kind"]?.Value<string>()?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(kind))
                return ToolResult.Error("INVALID_PARAMS", "'kind' is required.", "Use floor_plan, ceiling_plan, structural_plan, section, elevation, 3d, or drafting.");

            string desiredName = args?["name"]?.Value<string>()?.Trim();
            bool uniqueName = args?["unique_name"]?.Value<bool?>() ?? false;
            string vftName = args?["viewFamilyType"]?.Value<string>()?.Trim();
            int? scaleArg = args?["scale"]?.Value<int?>();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            // Pre-check desired name collision against existing views.
            string resolvedName = null;
            if (!string.IsNullOrEmpty(desiredName))
            {
                var existingNames = new FilteredElementCollector(doc)
                    .OfClass(typeof(View))
                    .Cast<View>()
                    .Where(v => v != null)
                    .Select(v => v.Name)
                    .ToList();

                UniqueNameResolution nameRes = UniqueNameHelper.Resolve(desiredName, existingNames, uniqueName);
                if (!nameRes.Ok)
                {
                    return ToolResult.Error(
                        "VIEW_NAME_EXISTS",
                        $"View named '{desiredName}' already exists.",
                        $"Use '{nameRes.SuggestedName}' or pass unique_name: true to append a suffix automatically.");
                }
                resolvedName = nameRes.ResolvedName;
            }

            ViewFamily targetFamily;
            switch (kind)
            {
                case "floor_plan": targetFamily = ViewFamily.FloorPlan; break;
                case "ceiling_plan": targetFamily = ViewFamily.CeilingPlan; break;
                case "structural_plan": targetFamily = ViewFamily.StructuralPlan; break;
                case "section": targetFamily = ViewFamily.Section; break;
                case "elevation": targetFamily = ViewFamily.Elevation; break;
                case "3d": targetFamily = ViewFamily.ThreeDimensional; break;
                case "drafting": targetFamily = ViewFamily.Drafting; break;
                default:
                    return ToolResult.Error("INVALID_PARAMS", $"Unsupported view kind '{kind}'.", "Use floor_plan, ceiling_plan, structural_plan, section, elevation, 3d, or drafting.");
            }

            ViewFamilyType vft = ResolveViewFamilyType(doc, targetFamily, vftName, out ToolResult vftErr);
            if (vft == null) return vftErr;

            string undoName = $"ZG: create {kind} view" + (resolvedName != null ? $" '{resolvedName}'" : "");

            return RevitTransactionHelper.RunWrite(doc, undoName, dryRun, warnings =>
            {
                View created = null;

                if (kind == "floor_plan" || kind == "ceiling_plan" || kind == "structural_plan")
                {
                    string levelArg = args?["level"]?.Value<string>();
                    Level lvl = ResolveLevel(doc, levelArg, out ToolResult lvlErr);
                    if (lvl == null) return lvlErr;
                    created = ViewPlan.Create(doc, vft.Id, lvl.Id);
                }
                else if (kind == "section")
                {
                    BoundingBoxXYZ sectionBox = BuildSectionBox(doc, args, out ToolResult boxErr);
                    if (sectionBox == null) return boxErr;
                    created = ViewSection.CreateSection(doc, vft.Id, sectionBox);
                }
                else if (kind == "elevation")
                {
                    if (!TryParseVec3Mm(args?["pointMm"], out Vec3Mm ptMm))
                    {
                        return ToolResult.Error("INVALID_PARAMS", "Elevation requires 'pointMm': [x, y, z] in mm.", "Pass e.g. pointMm: [5000, 5000, 0], direction: \"north\".");
                    }

                    View activeView = uiApp.ActiveUIDocument?.ActiveView;
                    ViewPlan hostPlan = (activeView is ViewPlan activePlan && activePlan.Document != null && activePlan.Document.Equals(doc))
                        ? activePlan
                        : new FilteredElementCollector(doc)
                            .OfClass(typeof(ViewPlan))
                            .Cast<ViewPlan>()
                            .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);

                    if (hostPlan == null)
                    {
                        return ToolResult.Error("NO_HOST_PLAN", "An elevation marker requires at least one Floor Plan view in the model.", "Create a floor_plan view first.");
                    }

                    int elevScale = scaleArg.HasValue && scaleArg.Value > 0 ? scaleArg.Value : 100;
                    var originFeet = new XYZ(UnitConverter.MmToFeet(ptMm.X), UnitConverter.MmToFeet(ptMm.Y), UnitConverter.MmToFeet(ptMm.Z));
                    ElevationMarker marker = ElevationMarker.CreateElevationMarker(doc, vft.Id, originFeet, elevScale);

                    string dir = (args?["direction"]?.Value<string>() ?? "north").Trim().ToLowerInvariant();
                    int index;
                    switch (dir)
                    {
                        case "west": index = 0; break;
                        case "north": index = 1; break;
                        case "east": index = 2; break;
                        case "south": index = 3; break;
                        default:
                            return ToolResult.Error("INVALID_PARAMS", $"Invalid elevation direction '{dir}'.", "Use north, south, east, or west.");
                    }

                    created = marker.CreateElevation(doc, hostPlan.Id, index);
                }
                else if (kind == "3d")
                {
                    View3D v3d = View3D.CreateIsometric(doc, vft.Id);
                    if (TryResolveWorldBboxFromArgs(doc, args, out BboxMm boxMm, out bool hasBox, out ToolResult boxErr))
                    {
                        if (hasBox)
                        {
                            v3d.SetSectionBox(ToRevitWorldBbox(boxMm));
                            v3d.IsSectionBoxActive = true;
                        }
                    }
                    else
                    {
                        return boxErr;
                    }
                    created = v3d;
                }
                else if (kind == "drafting")
                {
                    created = ViewDrafting.Create(doc, vft.Id);
                }

                if (created == null)
                {
                    return ToolResult.Error("CREATE_FAILED", $"Revit failed to create {kind} view.", "Check level/geometry parameters and try again.");
                }

                if (resolvedName != null)
                {
                    created.Name = resolvedName;
                }

                if (scaleArg.HasValue && scaleArg.Value > 0)
                {
                    created.Scale = scaleArg.Value;
                }

                var data = new JObject
                {
                    ["id"] = RevitCompat.GetIdValue(created.Id),
                    ["name"] = created.Name,
                    ["kind"] = kind,
                    ["viewType"] = created.ViewType.ToString(),
                    ["level"] = created.GenLevel?.Name,
                    ["scale"] = created.Scale,
                    ["viewFamilyType"] = vft.Name
                };

                return ToolResult.Ok($"Created {kind} view '{created.Name}' (id {RevitCompat.GetIdValue(created.Id)}).", data, warnings);
            });
        }

        // =====================================================================
        // 4. set_view_range
        // =====================================================================
        private static ToolResult HandleSetViewRange(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            View view = ResolveView(doc, uiApp, args?["viewId"]?.Value<long?>(), args?["viewName"]?.Value<string>(), allowActiveDefault: true, out ToolResult viewErr);
            if (view == null) return viewErr;

            if (!(view is ViewPlan plan) || plan.IsTemplate)
            {
                return ToolResult.Error("NOT_A_PLAN_VIEW", $"View '{view.Name}' ({view.ViewType}) is not a plan view.", "Target a FloorPlan, CeilingPlan, or StructuralPlan view.");
            }

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: set view range on '{plan.Name}'", dryRun, warnings =>
            {
                PlanViewRange vr = plan.GetViewRange();

                if (!ApplyPlaneUpdate(doc, vr, PlanViewPlane.TopClipPlane, args?["topLevel"]?.Value<string>(), args?["topOffsetMm"]?.Value<double?>(), allowUnlimited: true, out ToolResult err)) return err;
                if (!ApplyPlaneUpdate(doc, vr, PlanViewPlane.CutPlane, args?["cutLevel"]?.Value<string>(), args?["cutOffsetMm"]?.Value<double?>(), allowUnlimited: false, out err)) return err;
                if (!ApplyPlaneUpdate(doc, vr, PlanViewPlane.BottomClipPlane, args?["bottomLevel"]?.Value<string>(), args?["bottomOffsetMm"]?.Value<double?>(), allowUnlimited: false, out err)) return err;
                if (!ApplyPlaneUpdate(doc, vr, PlanViewPlane.ViewDepthPlane, args?["depthLevel"]?.Value<string>(), args?["depthOffsetMm"]?.Value<double?>(), allowUnlimited: true, out err)) return err;

                plan.SetViewRange(vr);

                JObject rangeObj = ExtractViewRange(doc, plan);
                return ToolResult.Ok(
                    $"Updated view range on '{plan.Name}' (id {RevitCompat.GetIdValue(plan.Id)}).",
                    new JObject
                    {
                        ["viewId"] = RevitCompat.GetIdValue(plan.Id),
                        ["viewName"] = plan.Name,
                        ["viewRange"] = rangeObj
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 5. crop_view
        // =====================================================================
        private static ToolResult HandleCropView(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            View view = ResolveView(doc, uiApp, args?["viewId"]?.Value<long?>(), args?["viewName"]?.Value<string>(), allowActiveDefault: true, out ToolResult viewErr);
            if (view == null) return viewErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;
            bool? cropActive = args?["cropActive"]?.Value<bool?>();
            bool? cropVisible = args?["cropVisible"]?.Value<bool?>();
            bool? annotationCrop = args?["annotationCrop"]?.Value<bool?>();
            bool detachScopeBox = args?["detachScopeBox"]?.Value<bool?>() ?? false;

            if (!TryResolveWorldBboxFromArgs(doc, args, out BboxMm worldBoxMm, out bool hasBox, out ToolResult boxErr))
                return boxErr;

            if (!hasBox && !cropActive.HasValue && !cropVisible.HasValue && !annotationCrop.HasValue && !detachScopeBox)
            {
                return ToolResult.Error("INVALID_PARAMS", "Provide bboxMinMm/bboxMaxMm, elementIds, cropActive, cropVisible, annotationCrop, or detachScopeBox.", "Pass e.g. elementIds: [12345], paddingMm: 500.");
            }

            // Detect Scope Box (and whether a View Template controls it) before modifying anything.
            Parameter scopeParam = view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP);
            ElementId scopeId = (scopeParam != null && scopeParam.StorageType == StorageType.ElementId)
                ? scopeParam.AsElementId()
                : ElementId.InvalidElementId;
            bool hasScopeBox = RevitCompat.IsValidId(scopeId);
            string scopeBoxName = hasScopeBox ? (doc.GetElement(scopeId)?.Name ?? $"id {RevitCompat.GetIdValue(scopeId)}") : null;
            bool scopeControlledByTemplate = IsParameterControlledByViewTemplate(doc, view, scopeParam, out string templateName);

            if (hasBox && hasScopeBox && !detachScopeBox)
            {
                string tplNote = scopeControlledByTemplate
                    ? $" The Scope Box parameter is controlled by view template '{templateName}'."
                    : string.Empty;
                string fix = scopeControlledByTemplate
                    ? $"Clear or edit view template '{templateName}' (e.g. apply_view_template with clear:true) and retry crop_view with detachScopeBox:true."
                    : "Pass detachScopeBox: true to detach the scope box and apply the requested crop.";
                return ToolResult.Error(
                    "SCOPE_BOX_CONTROLS_CROP",
                    $"View '{view.Name}' crop is controlled by Scope Box '{scopeBoxName}' (id {RevitCompat.GetIdValue(scopeId)}).{tplNote}",
                    fix);
            }

            if (detachScopeBox && hasScopeBox && (scopeControlledByTemplate || scopeParam == null || scopeParam.IsReadOnly))
            {
                string tplNote = scopeControlledByTemplate
                    ? $" because view template '{templateName}' controls the Scope Box parameter"
                    : " because the Scope Box parameter is read-only on this view";
                return ToolResult.Error(
                    "SCOPE_BOX_CONTROLS_CROP",
                    $"Cannot detach Scope Box '{scopeBoxName}' (id {RevitCompat.GetIdValue(scopeId)}) from '{view.Name}'{tplNote}.",
                    scopeControlledByTemplate
                        ? $"Clear or edit view template '{templateName}' (e.g. apply_view_template with clear:true), then retry crop_view with detachScopeBox:true."
                        : "Unlock the Scope Box parameter on the view and retry.");
            }

            return RevitTransactionHelper.RunWrite(doc, $"ZG: crop view '{view.Name}'", dryRun, warnings =>
            {
                bool detached = false;
                if (detachScopeBox && hasScopeBox)
                {
                    if (!scopeParam.Set(ElementId.InvalidElementId))
                    {
                        return ToolResult.Error(
                            "SCOPE_BOX_CONTROLS_CROP",
                            $"Revit refused to detach Scope Box '{scopeBoxName}' from '{view.Name}'.",
                            "Check whether a view template or workset lock controls this view's Scope Box.");
                    }
                    doc.Regenerate();
                    detached = true;
                }

                if (hasBox)
                {
                    ApplyWorldCropToView(view, worldBoxMm, out BboxMm requestedLocalXy, out AffineFrameMm requestedFrame);
                    view.CropBoxActive = cropActive ?? true;
                    doc.Regenerate();

                    BoundingBoxXYZ actual = view.CropBox;
                    if (!ViewMath.TryVerifyCropMatch(
                        requestedLocalXy,
                        requestedFrame,
                        actual != null ? ToLocalBboxMm(actual) : null,
                        actual != null ? ToAffineFrameMm(actual.Transform) : null,
                        ViewMath.CropCompareToleranceMm,
                        out _,
                        out string verifyErr))
                    {
                        string tplHint = scopeControlledByTemplate || (!view.IsTemplate && RevitCompat.IsValidId(view.ViewTemplateId))
                            ? " Check whether a view template or non-rectangular crop shape controls this view."
                            : " Check whether a scope box, non-rectangular crop shape, or view constraint prevented the crop change.";
                        return ToolResult.Error(
                            "CROP_NOT_APPLIED",
                            verifyErr,
                            "Nothing was changed in the model." + tplHint);
                    }
                }
                else if (cropActive.HasValue)
                {
                    view.CropBoxActive = cropActive.Value;
                }

                if (cropVisible.HasValue)
                {
                    view.CropBoxVisible = cropVisible.Value;
                }

                if (annotationCrop.HasValue)
                {
                    Parameter p = view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE);
                    if (p != null && !p.IsReadOnly)
                        p.Set(annotationCrop.Value ? 1 : 0);
                    else
                        warnings.Add("Annotation crop parameter is not editable on this view.");
                }

                var data = new JObject
                {
                    ["viewId"] = RevitCompat.GetIdValue(view.Id),
                    ["viewName"] = view.Name,
                    ["cropActive"] = view.CropBoxActive,
                    ["cropVisible"] = view.CropBoxVisible,
                    ["scopeBoxDetached"] = detached,
                    ["cropBoxMm"] = ExtractCropBoxMm(view)
                };

                return ToolResult.Ok($"Updated crop settings on '{view.Name}' (id {RevitCompat.GetIdValue(view.Id)}).", data, warnings);
            });
        }

        // =====================================================================
        // 6. set_view_properties
        // =====================================================================
        private static ToolResult HandleSetViewProperties(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            View view = ResolveView(doc, uiApp, args?["viewId"]?.Value<long?>(), args?["viewName"]?.Value<string>(), allowActiveDefault: true, out ToolResult viewErr);
            if (view == null) return viewErr;

            int? scale = args?["scale"]?.Value<int?>();
            string detailLevelStr = args?["detailLevel"]?.Value<string>()?.Trim().ToLowerInvariant();
            string disciplineStr = args?["discipline"]?.Value<string>()?.Trim().ToLowerInvariant();
            string visualStyleStr = args?["visualStyle"]?.Value<string>()?.Trim().ToLowerInvariant();
            string phaseStr = args?["phase"]?.Value<string>()?.Trim();
            string phaseFilterStr = args?["phaseFilter"]?.Value<string>()?.Trim();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            if (!scale.HasValue && detailLevelStr == null && disciplineStr == null && visualStyleStr == null && phaseStr == null && phaseFilterStr == null)
            {
                return ToolResult.Error("INVALID_PARAMS", "Provide at least one view property to update.", "Specify scale, detailLevel, discipline, visualStyle, phase, or phaseFilter.");
            }

            return RevitTransactionHelper.RunWrite(doc, $"ZG: set properties on '{view.Name}'", dryRun, warnings =>
            {
                var updated = new List<string>();

                if (scale.HasValue)
                {
                    if (scale.Value <= 0)
                        return ToolResult.Error("INVALID_PARAMS", "scale must be a positive integer.", "Pass e.g. scale: 100 for 1:100.");
                    view.Scale = scale.Value;
                    updated.Add($"scale=1:{scale.Value}");
                }

                if (detailLevelStr != null)
                {
                    ViewDetailLevel dl;
                    switch (detailLevelStr)
                    {
                        case "coarse": dl = ViewDetailLevel.Coarse; break;
                        case "medium": dl = ViewDetailLevel.Medium; break;
                        case "fine": dl = ViewDetailLevel.Fine; break;
                        default: return ToolResult.Error("INVALID_PARAMS", $"Invalid detailLevel '{detailLevelStr}'.", "Use coarse, medium, or fine.");
                    }
                    view.DetailLevel = dl;
                    updated.Add($"detailLevel={dl}");
                }

                if (disciplineStr != null)
                {
                    ViewDiscipline disc;
                    switch (disciplineStr)
                    {
                        case "architectural": disc = ViewDiscipline.Architectural; break;
                        case "structural": disc = ViewDiscipline.Structural; break;
                        case "mechanical": disc = ViewDiscipline.Mechanical; break;
                        case "electrical": disc = ViewDiscipline.Electrical; break;
                        case "plumbing": disc = ViewDiscipline.Plumbing; break;
                        case "coordination": disc = ViewDiscipline.Coordination; break;
                        default: return ToolResult.Error("INVALID_PARAMS", $"Invalid discipline '{disciplineStr}'.", "Use architectural, structural, mechanical, electrical, plumbing, or coordination.");
                    }
                    view.Discipline = disc;
                    updated.Add($"discipline={disc}");
                }

                if (visualStyleStr != null)
                {
                    DisplayStyle ds;
                    switch (visualStyleStr)
                    {
                        case "wireframe": ds = DisplayStyle.Wireframe; break;
                        case "hidden_line": ds = DisplayStyle.HLR; break;
                        case "shaded": ds = DisplayStyle.ShadingWithEdges; break;
                        case "consistent_colors": ds = DisplayStyle.FlatColors; break;
                        case "realistic": ds = DisplayStyle.Realistic; break;
                        default: return ToolResult.Error("INVALID_PARAMS", $"Invalid visualStyle '{visualStyleStr}'.", "Use wireframe, hidden_line, shaded, consistent_colors, or realistic.");
                    }
                    view.DisplayStyle = ds;
                    updated.Add($"visualStyle={ds}");
                }

                if (phaseStr != null)
                {
                    Phase phase = doc.Phases.Cast<Phase>().FirstOrDefault(p => p.Name.Equals(phaseStr, StringComparison.OrdinalIgnoreCase));
                    if (phase == null)
                    {
                        string avail = string.Join(", ", doc.Phases.Cast<Phase>().Select(p => p.Name));
                        return ToolResult.Error("PHASE_NOT_FOUND", $"Phase '{phaseStr}' not found.", $"Available phases: {avail}.");
                    }
                    Parameter p = view.get_Parameter(BuiltInParameter.VIEW_PHASE);
                    if (p == null || p.IsReadOnly)
                        return ToolResult.Error("READ_ONLY_PARAMETER", "View phase parameter is read-only on this view.", "Detach any controlling view template first.");
                    p.Set(phase.Id);
                    updated.Add($"phase={phase.Name}");
                }

                if (phaseFilterStr != null)
                {
                    PhaseFilter pf = new FilteredElementCollector(doc)
                        .OfClass(typeof(PhaseFilter))
                        .Cast<PhaseFilter>()
                        .FirstOrDefault(f => f.Name.Equals(phaseFilterStr, StringComparison.OrdinalIgnoreCase));
                    if (pf == null)
                    {
                        string avail = string.Join(", ", new FilteredElementCollector(doc).OfClass(typeof(PhaseFilter)).Cast<PhaseFilter>().Select(f => f.Name));
                        return ToolResult.Error("PHASE_FILTER_NOT_FOUND", $"Phase filter '{phaseFilterStr}' not found.", $"Available phase filters: {avail}.");
                    }
                    Parameter p = view.get_Parameter(BuiltInParameter.VIEW_PHASE_FILTER);
                    if (p == null || p.IsReadOnly)
                        return ToolResult.Error("READ_ONLY_PARAMETER", "View phase filter parameter is read-only on this view.", "Detach any controlling view template first.");
                    p.Set(pf.Id);
                    updated.Add($"phaseFilter={pf.Name}");
                }

                var data = new JObject
                {
                    ["viewId"] = RevitCompat.GetIdValue(view.Id),
                    ["viewName"] = view.Name,
                    ["scale"] = view.Scale,
                    ["detailLevel"] = view.DetailLevel.ToString(),
                    ["discipline"] = SafeGetDiscipline(view),
                    ["visualStyle"] = view.DisplayStyle.ToString(),
                    ["updated"] = new JArray(updated)
                };

                return ToolResult.Ok($"Updated {updated.Count} property(ies) on '{view.Name}': {string.Join(", ", updated)}.", data, warnings);
            });
        }

        // =====================================================================
        // 7. apply_view_template
        // =====================================================================
        private static ToolResult HandleApplyViewTemplate(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            View view = ResolveView(doc, uiApp, args?["viewId"]?.Value<long?>(), args?["viewName"]?.Value<string>(), allowActiveDefault: true, out ToolResult viewErr);
            if (view == null) return viewErr;

            bool clear = args?["clear"]?.Value<bool?>() ?? false;
            long? templateIdArg = args?["templateId"]?.Value<long?>();
            string templateNameArg = args?["templateName"]?.Value<string>()?.Trim();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            View targetTemplate = null;
            if (!clear)
            {
                if (!templateIdArg.HasValue && string.IsNullOrEmpty(templateNameArg))
                {
                    return ToolResult.Error("INVALID_PARAMS", "Provide templateName, templateId, or clear: true.", "Pass e.g. templateName: \"Mechanical Plan\".");
                }

                var templates = new FilteredElementCollector(doc)
                    .OfClass(typeof(View))
                    .Cast<View>()
                    .Where(v => v != null && v.IsTemplate)
                    .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (templateIdArg.HasValue)
                {
                    targetTemplate = templates.FirstOrDefault(t => RevitCompat.GetIdValue(t.Id) == templateIdArg.Value);
                }
                else
                {
                    targetTemplate = templates.FirstOrDefault(t => t.Name.Equals(templateNameArg, StringComparison.OrdinalIgnoreCase));
                }

                if (targetTemplate == null)
                {
                    string avail = templates.Count > 0
                        ? string.Join(", ", templates.Take(25).Select(t => t.Name)) + (templates.Count > 25 ? $" (+{templates.Count - 25} more)" : "")
                        : "(none in document)";
                    string key = templateIdArg.HasValue ? $"id {templateIdArg.Value}" : $"'{templateNameArg}'";
                    return ToolResult.Error("TEMPLATE_NOT_FOUND", $"View template {key} not found.", $"Available templates: {avail}.");
                }
            }

            string txName = clear ? $"ZG: clear view template on '{view.Name}'" : $"ZG: apply template '{targetTemplate.Name}' to '{view.Name}'";
            return RevitTransactionHelper.RunWrite(doc, txName, dryRun, warnings =>
            {
                view.ViewTemplateId = clear ? ElementId.InvalidElementId : targetTemplate.Id;

                var data = new JObject
                {
                    ["viewId"] = RevitCompat.GetIdValue(view.Id),
                    ["viewName"] = view.Name,
                    ["templateId"] = clear ? (JToken)JValue.CreateNull() : RevitCompat.GetIdValue(targetTemplate.Id),
                    ["templateName"] = clear ? null : targetTemplate.Name
                };

                string summary = clear
                    ? $"Cleared view template on '{view.Name}'."
                    : $"Applied view template '{targetTemplate.Name}' to '{view.Name}'.";
                return ToolResult.Ok(summary, data, warnings);
            });
        }

        // =====================================================================
        // 8. isolate_elements
        // =====================================================================
        private static ToolResult HandleIsolateElements(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            View view = ResolveView(doc, uiApp, args?["viewId"]?.Value<long?>(), args?["viewName"]?.Value<string>(), allowActiveDefault: true, out ToolResult viewErr);
            if (view == null) return viewErr;

            string mode = (args?["mode"]?.Value<string>() ?? "isolate").Trim().ToLowerInvariant();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            if (mode != "isolate" && mode != "hide" && mode != "reset")
                return ToolResult.Error("INVALID_PARAMS", $"Invalid mode '{mode}'.", "Use isolate, hide, or reset.");

            if (!RevitModellingHelpers.TryParseElementIds(args?["elementIds"], "elementIds", out List<ElementId> elemIds, out bool hasElemIds, out ToolResult idErr))
                return idErr;

            if (hasElemIds && elemIds.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "'elementIds' was provided as an empty array; refusing to fall back to categories.", "Provide at least one element id or omit 'elementIds'.");

            if (elemIds.Count > 0)
            {
                var missingIds = elemIds.Where(id => doc.GetElement(id) == null).Select(RevitCompat.GetIdValue).ToList();
                if (missingIds.Count > 0)
                    return RevitModellingHelpers.BuildMissingElementsError(missingIds, "elementIds");
            }

            var catIds = new List<ElementId>();
            var unresolvedCats = new List<string>();
            if (args?["categories"] is JArray catArr)
            {
                foreach (JToken t in catArr)
                {
                    string catStr = t.Value<string>();
                    if (string.IsNullOrWhiteSpace(catStr)) continue;
                    if (Z0Tools.TryResolveCategoryId(doc, catStr, out ElementId cid))
                        catIds.Add(cid);
                    else
                        unresolvedCats.Add(catStr);
                }
            }

            if (mode != "reset" && elemIds.Count == 0 && catIds.Count == 0)
            {
                return ToolResult.Error("INVALID_PARAMS", $"mode '{mode}' requires elementIds and/or categories.", "Pass elementIds: [12345] or categories: [\"Pipes\"].");
            }

            return RevitTransactionHelper.RunWrite(doc, $"ZG: {mode} temporary elements in '{view.Name}'", dryRun, warnings =>
            {
                foreach (string bad in unresolvedCats)
                    warnings.Add($"Category '{bad}' was not found and was skipped.");

                if (mode == "reset")
                {
                    if (view.IsTemporaryHideIsolateActive())
                        view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                }
                else if (mode == "isolate")
                {
                    if (elemIds.Count > 0) view.IsolateElementsTemporary(elemIds);
                    if (catIds.Count > 0) view.IsolateCategoriesTemporary(catIds);
                }
                else if (mode == "hide")
                {
                    if (elemIds.Count > 0) view.HideElementsTemporary(elemIds);
                    if (catIds.Count > 0) view.HideCategoriesTemporary(catIds);
                }

                var data = new JObject
                {
                    ["viewId"] = RevitCompat.GetIdValue(view.Id),
                    ["viewName"] = view.Name,
                    ["mode"] = mode,
                    ["elementCount"] = elemIds.Count,
                    ["categoryCount"] = catIds.Count,
                    ["temporaryHideIsolateActive"] = view.IsTemporaryHideIsolateActive()
                };

                return ToolResult.Ok($"Applied temporary '{mode}' on '{view.Name}' ({elemIds.Count} element(s), {catIds.Count} category(ies)).", data, warnings);
            });
        }

        // =====================================================================
        // 9. view_capture (ReadOnly — PNG base64 + text summary)
        // =====================================================================
        private static ToolResult HandleViewCapture(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            View view = ResolveView(doc, uiApp, args?["viewId"]?.Value<long?>(), args?["viewName"]?.Value<string>(), allowActiveDefault: true, out ToolResult viewErr);
            if (view == null) return viewErr;

            if (view.IsTemplate)
                return ToolResult.Error("INVALID_VIEW", $"'{view.Name}' is a view template and cannot be exported.", "Choose a printable/exportable view.");

            int widthPx = args?["widthPx"]?.Value<int?>() ?? 1280;
            if (widthPx < 256) widthPx = 256;
            if (widthPx > 2048) widthPx = 2048;

            if (!RevitModellingHelpers.TryParseElementIds(args?["highlight_ids"], "highlight_ids", out List<ElementId> highlightIds, out bool hasHighlightIds, out ToolResult idErr))
                return idErr;

            if (hasHighlightIds && highlightIds.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "'highlight_ids' was provided as an empty array.", "Provide at least one element id or omit 'highlight_ids'.");

            if (highlightIds.Count > 0)
            {
                var missingIds = highlightIds.Where(id => doc.GetElement(id) == null).Select(RevitCompat.GetIdValue).ToList();
                if (missingIds.Count > 0)
                    return RevitModellingHelpers.BuildMissingElementsError(missingIds, "highlight_ids");
            }

            BboxMm regionMm = null;
            JToken regMinTok = args?["regionMinMm"];
            JToken regMaxTok = args?["regionMaxMm"];
            if (regMinTok != null || regMaxTok != null)
            {
                if (!TryParseVec3Mm(regMinTok, out Vec3Mm rMin) || !TryParseVec3Mm(regMaxTok, out Vec3Mm rMax))
                {
                    return ToolResult.Error("INVALID_PARAMS", "Both regionMinMm and regionMaxMm must be [x,y,z] numeric arrays in mm.", "Pass e.g. regionMinMm: [0,0,0], regionMaxMm: [10000,10000,4000].");
                }
                regionMm = new BboxMm(rMin, rMax);
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "zg-mcp-capture-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            var warnings = new List<string>();
            try
            {
                string filePrefix = Path.Combine(tempDir, "capture");
                var opts = new ImageExportOptions
                {
                    ExportRange = ExportRange.SetOfViews,
                    ZoomType = ZoomFitType.FitToPage,
                    PixelSize = widthPx,
                    HLRandWFViewsFileType = ImageFileType.PNG,
                    ShadowViewsFileType = ImageFileType.PNG,
                    ImageResolution = ImageResolution.DPI_150,
                    FilePath = filePrefix
                };
                opts.SetViewsAndSheets(new List<ElementId> { view.Id });

                bool needsTempOverrides = highlightIds.Count > 0 || regionMm != null;
                if (needsTempOverrides)
                {
                    // Apply temporary highlight overrides / crop inside a failure-protected rolled-back transaction so
                    // the model and undo stack are 100% untouched afterward.
                    RevitTransactionHelper.RunRolledBack(doc, "ZG: view capture temporary graphics", txWarnings =>
                    {
                        if (highlightIds.Count > 0)
                        {
                            OverrideGraphicSettings ogs = BuildHighlightOverrides(doc);
                            foreach (ElementId hid in highlightIds)
                            {
                                if (doc.GetElement(hid) != null)
                                    view.SetElementOverrides(hid, ogs);
                                else
                                    txWarnings.Add($"Highlight element {RevitCompat.GetIdValue(hid)} not found.");
                            }
                        }

                        if (regionMm != null)
                        {
                            // Temporarily detach any Scope Box inside this rolled-back transaction so region crop takes effect.
                            Parameter scopeParam = view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP);
                            ElementId scopeId = (scopeParam != null && scopeParam.StorageType == StorageType.ElementId)
                                ? scopeParam.AsElementId()
                                : ElementId.InvalidElementId;
                            if (RevitCompat.IsValidId(scopeId))
                            {
                                if (scopeParam.IsReadOnly && !view.IsTemplate && RevitCompat.IsValidId(view.ViewTemplateId))
                                {
                                    string tplName = doc.GetElement(view.ViewTemplateId)?.Name ?? "view template";
                                    view.ViewTemplateId = ElementId.InvalidElementId;
                                    doc.Regenerate();
                                    txWarnings.Add($"Temporarily cleared view template '{tplName}' during rolled-back region capture to detach scope box (view restored afterward).");
                                    scopeParam = view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP);
                                }
                                if (scopeParam != null && !scopeParam.IsReadOnly)
                                {
                                    scopeParam.Set(ElementId.InvalidElementId);
                                    doc.Regenerate();
                                }
                            }

                            ApplyWorldCropToView(view, regionMm, out _, out _);
                            view.CropBoxActive = true;
                        }

                        doc.Regenerate();
                        doc.ExportImage(opts);
                    }, warnings);
                }
                else
                {
                    doc.ExportImage(opts);
                }

                string pngFile = Directory.GetFiles(tempDir, "*.png").FirstOrDefault();
                if (string.IsNullOrEmpty(pngFile) || !File.Exists(pngFile))
                {
                    return ToolResult.Error(
                        "EXPORT_FAILED",
                        $"Revit did not produce a PNG file for view '{view.Name}'.",
                        "Verify the view is exportable (plan, section, elevation, 3D, drafting, legend, or sheet).");
                }

                byte[] pngBytes = File.ReadAllBytes(pngFile);
                string base64 = Convert.ToBase64String(pngBytes);

                var data = new JObject
                {
                    ["viewId"] = RevitCompat.GetIdValue(view.Id),
                    ["viewName"] = view.Name,
                    ["type"] = MapShortViewType(view.ViewType),
                    ["viewType"] = view.ViewType.ToString(),
                    ["widthPx"] = widthPx,
                    ["imageBytes"] = pngBytes.Length,
                    ["highlightedCount"] = highlightIds.Count,
                    ["regionCropped"] = regionMm != null
                };

                string summary = $"Captured PNG of '{view.Name}' ({view.ViewType}, {widthPx}px, {Math.Round(pngBytes.Length / 1024.0, 1)} KB).";
                return ToolResult.OkWithImage(summary, data, base64, "image/png", warnings);
            }
            catch (Exception ex)
            {
                return ToolResult.Error("EXPORT_FAILED", $"view_capture failed: {ex.Message}", "Check that the view can be exported as an image.");
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir))
                        Directory.Delete(tempDir, recursive: true);
                }
                catch { }
            }
        }

        // =====================================================================
        // Shared View Inspection Helper (also used by revit://view/active)
        // =====================================================================
        internal static JObject BuildActiveViewPayload(Document doc, View view)
        {
            if (view == null) return null;

            string templateName = !view.IsTemplate && RevitCompat.IsValidId(view.ViewTemplateId)
                ? doc.GetElement(view.ViewTemplateId)?.Name
                : null;

            var obj = new JObject
            {
                ["id"] = RevitCompat.GetIdValue(view.Id),
                ["name"] = view.Name,
                ["type"] = MapShortViewType(view.ViewType),
                ["viewType"] = view.ViewType.ToString(),
                ["level"] = view.GenLevel?.Name,
                ["scale"] = view.Scale,
                ["detailLevel"] = view.DetailLevel.ToString(),
                ["discipline"] = SafeGetDiscipline(view),
                ["visualStyle"] = view.DisplayStyle.ToString(),
                ["template"] = templateName,
                ["cropActive"] = view.CropBoxActive,
                ["cropVisible"] = view.CropBoxVisible,
                ["cropBoxMm"] = ExtractCropBoxMm(view),
                ["viewRange"] = view is ViewPlan vp && !vp.IsTemplate ? ExtractViewRange(doc, vp) : null
            };
            return obj;
        }

        // =====================================================================
        // Internal Helpers
        // =====================================================================
        private static View ResolveView(
            Document doc,
            UIApplication uiApp,
            long? id,
            string name,
            bool allowActiveDefault,
            out ToolResult error)
        {
            error = null;
            if (id.HasValue)
            {
                View byId = doc.GetElement(RevitCompat.CreateElementId(id.Value)) as View;
                if (byId != null) return byId;
                error = ToolResult.Error("VIEW_NOT_FOUND", $"View id {id.Value} not found in '{doc.Title}'.", "Call list_views to list valid view ids.");
                return null;
            }

            if (!string.IsNullOrWhiteSpace(name))
            {
                string trimmed = name.Trim();
                View byName = new FilteredElementCollector(doc)
                    .OfClass(typeof(View))
                    .Cast<View>()
                    .FirstOrDefault(v => v != null && !v.IsTemplate && v.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
                if (byName != null) return byName;

                error = ToolResult.Error("VIEW_NOT_FOUND", $"View named '{trimmed}' not found in '{doc.Title}'.", "Call list_views to check exact view names.");
                return null;
            }

            if (allowActiveDefault)
            {
                View active = uiApp.ActiveUIDocument?.ActiveView;
                if (active != null && active.Document != null && active.Document.Equals(doc))
                    return active;
            }

            error = ToolResult.Error("NO_ACTIVE_VIEW", "No active view found and neither viewId nor viewName was provided.", "Open a view in Revit or pass viewId/viewName.");
            return null;
        }

        private static Level ResolveLevel(Document doc, string levelName, out ToolResult error)
        {
            error = null;
            var levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();

            if (string.IsNullOrWhiteSpace(levelName))
            {
                string avail = string.Join(", ", levels.Select(l => l.Name));
                error = ToolResult.Error("INVALID_PARAMS", "Plan views require 'level'.", $"Pass one of the model's levels: {avail}.");
                return null;
            }

            Level match = levels.FirstOrDefault(l => l.Name.Equals(levelName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            string existing = levels.Count > 0 ? string.Join(", ", levels.Select(l => l.Name)) : "(none)";
            error = ToolResult.Error("LEVEL_NOT_FOUND", $"Level '{levelName}' not found.", $"Existing levels: {existing}.");
            return null;
        }

        private static ViewFamilyType ResolveViewFamilyType(Document doc, ViewFamily family, string requestedName, out ToolResult error)
        {
            error = null;
            var types = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .Where(t => t.ViewFamily == family)
                .ToList();

            if (types.Count == 0)
            {
                error = ToolResult.Error("VIEW_FAMILY_TYPE_NOT_FOUND", $"No ViewFamilyType found for {family} in '{doc.Title}'.", "Load or create a matching ViewFamilyType in Revit.");
                return null;
            }

            if (string.IsNullOrWhiteSpace(requestedName))
                return types[0];

            ViewFamilyType match = types.FirstOrDefault(t => t.Name.Equals(requestedName, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            string avail = string.Join(", ", types.Select(t => t.Name));
            error = ToolResult.Error("VIEW_FAMILY_TYPE_NOT_FOUND", $"ViewFamilyType '{requestedName}' not found for {family}.", $"Available: {avail}.");
            return null;
        }

        private static BoundingBoxXYZ BuildSectionBox(Document doc, JObject args, out ToolResult error)
        {
            error = null;
            double paddingMm = args?["paddingMm"]?.Value<double?>() ?? ViewMath.DefaultPaddingMm;

            SectionBoxSpecMm spec;
            string mathErr;

            if (args?["startMm"] != null || args?["endMm"] != null)
            {
                if (!TryParseVec3Mm(args?["startMm"], out Vec3Mm startMm) || !TryParseVec3Mm(args?["endMm"], out Vec3Mm endMm))
                {
                    error = ToolResult.Error("INVALID_PARAMS", "Section requires both startMm and endMm as [x,y,z] mm arrays.", "Pass e.g. startMm: [0,0,0], endMm: [10000,0,0].");
                    return null;
                }

                double depthMm = args?["depthMm"]?.Value<double?>() ?? ViewMath.DefaultSectionDepthMm;
                double heightMm = args?["heightMm"]?.Value<double?>() ?? ViewMath.DefaultSectionHeightMm;
                double bottomOffsetMm = args?["bottomOffsetMm"]?.Value<double?>() ?? ViewMath.DefaultSectionBottomOffsetMm;

                if (!ViewMath.TryComputeSectionBoxFromTwoPoints(startMm, endMm, depthMm, heightMm, bottomOffsetMm, paddingMm, out spec, out mathErr))
                {
                    error = ToolResult.Error("INVALID_PARAMS", mathErr, "Ensure startMm and endMm are distinct points in XY and depthMm/heightMm > 1.");
                    return null;
                }
            }
            else
            {
                if (!TryResolveWorldBboxFromArgs(doc, args, out BboxMm bboxMm, out bool hasBox, out error))
                    return null;

                if (!hasBox)
                {
                    error = ToolResult.Error("INVALID_PARAMS", "Section requires startMm+endMm OR elementIds OR bboxMinMm+bboxMaxMm.", "Provide two points in mm or elementIds to frame.");
                    return null;
                }

                // Undo padding added by TryResolveWorldBboxFromArgs? No — pass padding=0 since bboxMm is already padded!
                string dir = args?["direction"]?.Value<string>() ?? "north";
                if (!ViewMath.TryComputeSectionBoxFromBbox(bboxMm, paddingMm: 0.0, dir, out spec, out mathErr))
                {
                    error = ToolResult.Error("INVALID_PARAMS", mathErr, "Use direction: north, south, east, or west.");
                    return null;
                }
            }

            Transform t = Transform.Identity;
            t.Origin = ToXyzFeet(spec.OriginMm);
            t.BasisX = new XYZ(spec.BasisX.X, spec.BasisX.Y, spec.BasisX.Z);
            t.BasisY = new XYZ(spec.BasisY.X, spec.BasisY.Y, spec.BasisY.Z);
            t.BasisZ = new XYZ(spec.BasisZ.X, spec.BasisZ.Y, spec.BasisZ.Z);

            return new BoundingBoxXYZ
            {
                Transform = t,
                Min = ToXyzFeet(spec.LocalMinMm),
                Max = ToXyzFeet(spec.LocalMaxMm)
            };
        }

        private static bool TryResolveWorldBboxFromArgs(Document doc, JObject args, out BboxMm bboxMm, out bool hasBox, out ToolResult error)
        {
            bboxMm = null;
            hasBox = false;
            error = null;

            double paddingMm = args?["paddingMm"]?.Value<double?>() ?? ViewMath.DefaultPaddingMm;
            if (paddingMm < 0)
            {
                error = ToolResult.Error("INVALID_PARAMS", "paddingMm must be >= 0.", "Pass a non-negative padding in mm.");
                return false;
            }

            JToken minTok = args?["bboxMinMm"];
            JToken maxTok = args?["bboxMaxMm"];
            if (minTok != null || maxTok != null)
            {
                if (!TryParseVec3Mm(minTok, out Vec3Mm minV) || !TryParseVec3Mm(maxTok, out Vec3Mm maxV))
                {
                    error = ToolResult.Error("INVALID_PARAMS", "Both bboxMinMm and bboxMaxMm must be [x,y,z] numeric arrays in mm.", "Pass e.g. bboxMinMm: [0,0,0], bboxMaxMm: [5000,5000,3000].");
                    return false;
                }
                bboxMm = ViewMath.ExpandBbox(new BboxMm(minV, maxV), paddingMm);
                hasBox = true;
                return true;
            }

            if (!RevitModellingHelpers.TryParseElementIds(args?["elementIds"], "elementIds", out List<ElementId> elemIds, out bool hasElemIds, out ToolResult idErr))
            {
                error = idErr;
                return false;
            }
            if (hasElemIds && elemIds.Count == 0)
            {
                error = ToolResult.Error("INVALID_PARAMS", "'elementIds' was provided as an empty array.", "Provide at least one element id or omit 'elementIds'.");
                return false;
            }
            if (elemIds.Count == 0)
                return true;

            var missingIds = elemIds.Where(id => doc.GetElement(id) == null).Select(RevitCompat.GetIdValue).ToList();
            if (missingIds.Count > 0)
            {
                error = RevitModellingHelpers.BuildMissingElementsError(missingIds, "elementIds");
                return false;
            }

            var boxes = new List<BboxMm>();
            foreach (ElementId eid in elemIds)
            {
                Element el = doc.GetElement(eid);
                BoundingBoxXYZ bb = el?.get_BoundingBox(null);
                if (bb == null) continue;
                boxes.Add(new BboxMm(
                    new Vec3Mm(UnitConverter.FeetToMm(bb.Min.X), UnitConverter.FeetToMm(bb.Min.Y), UnitConverter.FeetToMm(bb.Min.Z)),
                    new Vec3Mm(UnitConverter.FeetToMm(bb.Max.X), UnitConverter.FeetToMm(bb.Max.Y), UnitConverter.FeetToMm(bb.Max.Z))));
            }

            if (!ViewMath.TryUnionBboxes(boxes, paddingMm, out bboxMm, out string unionErr))
            {
                error = ToolResult.Error("NO_GEOMETRY", unionErr, "Verify elementIds refer to placed model elements with bounding boxes.");
                return false;
            }

            hasBox = true;
            return true;
        }

        private static bool IsParameterControlledByViewTemplate(Document doc, View view, Parameter param, out string templateName)
        {
            templateName = null;
            if (view == null || view.IsTemplate || param == null) return false;
            if (!RevitCompat.IsValidId(view.ViewTemplateId)) return false;

            View template = doc.GetElement(view.ViewTemplateId) as View;
            if (template == null) return false;
            templateName = template.Name;

            ICollection<ElementId> nonControlled = template.GetNonControlledTemplateParameterIds();
            if (nonControlled != null && nonControlled.Contains(param.Id))
                return false;

            return param.IsReadOnly || nonControlled != null;
        }

        private static AffineFrameMm ToAffineFrameMm(Transform t)
        {
            if (t == null) return AffineFrameMm.Identity;
            return new AffineFrameMm(
                new Vec3Mm(UnitConverter.FeetToMm(t.Origin.X, 4), UnitConverter.FeetToMm(t.Origin.Y, 4), UnitConverter.FeetToMm(t.Origin.Z, 4)),
                new Vec3Mm(t.BasisX.X, t.BasisX.Y, t.BasisX.Z),
                new Vec3Mm(t.BasisY.X, t.BasisY.Y, t.BasisY.Z),
                new Vec3Mm(t.BasisZ.X, t.BasisZ.Y, t.BasisZ.Z));
        }

        private static BboxMm ToLocalBboxMm(BoundingBoxXYZ bb)
        {
            return new BboxMm(
                new Vec3Mm(UnitConverter.FeetToMm(bb.Min.X, 4), UnitConverter.FeetToMm(bb.Min.Y, 4), UnitConverter.FeetToMm(bb.Min.Z, 4)),
                new Vec3Mm(UnitConverter.FeetToMm(bb.Max.X, 4), UnitConverter.FeetToMm(bb.Max.Y, 4), UnitConverter.FeetToMm(bb.Max.Z, 4)));
        }

        private static void ApplyWorldCropToView(View view, BboxMm worldBoxMm, out BboxMm requestedLocalXy, out AffineFrameMm frameMm)
        {
            BoundingBoxXYZ current = view.CropBox;
            frameMm = ToAffineFrameMm(current.Transform);
            BboxMm localMm = ViewMath.TransformWorldBoxToViewLocal(worldBoxMm, frameMm);

            double curMinZMm = UnitConverter.FeetToMm(current.Min.Z, 4);
            double curMaxZMm = UnitConverter.FeetToMm(current.Max.Z, 4);
            requestedLocalXy = new BboxMm(
                new Vec3Mm(localMm.Min.X, localMm.Min.Y, curMinZMm),
                new Vec3Mm(localMm.Max.X, localMm.Max.Y, curMaxZMm));

            current.Min = new XYZ(UnitConverter.MmToFeet(localMm.Min.X), UnitConverter.MmToFeet(localMm.Min.Y), current.Min.Z);
            current.Max = new XYZ(UnitConverter.MmToFeet(localMm.Max.X), UnitConverter.MmToFeet(localMm.Max.Y), current.Max.Z);
            view.CropBox = current;
        }

        private static bool ApplyPlaneUpdate(
            Document doc,
            PlanViewRange vr,
            PlanViewPlane plane,
            string levelName,
            double? offsetMm,
            bool allowUnlimited,
            out ToolResult error)
        {
            error = null;
            if (!string.IsNullOrWhiteSpace(levelName))
            {
                if (allowUnlimited && levelName.Trim().Equals("unlimited", StringComparison.OrdinalIgnoreCase))
                {
                    vr.SetLevelId(plane, PlanViewRange.Unlimited);
                }
                else
                {
                    Level lvl = ResolveLevel(doc, levelName, out error);
                    if (lvl == null) return false;
                    vr.SetLevelId(plane, lvl.Id);
                }
            }

            if (offsetMm.HasValue)
            {
                vr.SetOffset(plane, UnitConverter.MmToFeet(offsetMm.Value));
            }
            return true;
        }

        private static JObject ExtractViewRange(Document doc, ViewPlan plan)
        {
            try
            {
                PlanViewRange vr = plan.GetViewRange();
                return new JObject
                {
                    ["top"] = FormatRangePlane(doc, vr, PlanViewPlane.TopClipPlane),
                    ["cut"] = FormatRangePlane(doc, vr, PlanViewPlane.CutPlane),
                    ["bottom"] = FormatRangePlane(doc, vr, PlanViewPlane.BottomClipPlane),
                    ["depth"] = FormatRangePlane(doc, vr, PlanViewPlane.ViewDepthPlane)
                };
            }
            catch
            {
                return null;
            }
        }

        private static JObject FormatRangePlane(Document doc, PlanViewRange vr, PlanViewPlane plane)
        {
            ElementId lid = vr.GetLevelId(plane);
            string levelLabel;
            if (lid == PlanViewRange.Unlimited)
                levelLabel = "Unlimited";
            else if (lid == PlanViewRange.Current)
                levelLabel = "Associated Level";
            else if (lid == PlanViewRange.LevelAbove)
                levelLabel = "Level Above";
            else if (lid == PlanViewRange.LevelBelow)
                levelLabel = "Level Below";
            else
                levelLabel = RevitCompat.IsValidId(lid) ? (doc.GetElement(lid)?.Name ?? RevitCompat.GetIdValue(lid).ToString()) : "None";

            return new JObject
            {
                ["level"] = levelLabel,
                ["offsetMm"] = UnitConverter.FeetToMm(vr.GetOffset(plane))
            };
        }

        private static JObject ExtractCropBoxMm(View view)
        {
            try
            {
                BoundingBoxXYZ bb = view.CropBox;
                if (bb == null) return null;
                BboxMm world = ViewMath.TransformViewBoxToWorld(ToLocalBboxMm(bb), ToAffineFrameMm(bb.Transform));
                return new JObject
                {
                    ["min"] = new JArray(world.Min.ToArray()),
                    ["max"] = new JArray(world.Max.ToArray())
                };
            }
            catch
            {
                return null;
            }
        }

        private static OverrideGraphicSettings BuildHighlightOverrides(Document doc)
        {
            var red = new Color(239, 68, 68);
            var ogs = new OverrideGraphicSettings();
            ogs.SetProjectionLineColor(red);
            ogs.SetCutLineColor(red);
            ogs.SetProjectionLineWeight(6);
            ogs.SetCutLineWeight(6);

            FillPatternElement solidFill = new FilteredElementCollector(doc)
                .OfClass(typeof(FillPatternElement))
                .Cast<FillPatternElement>()
                .FirstOrDefault(f => f.GetFillPattern().IsSolidFill);

            if (solidFill != null)
            {
                ogs.SetSurfaceForegroundPatternId(solidFill.Id);
                ogs.SetSurfaceForegroundPatternColor(red);
                ogs.SetCutForegroundPatternId(solidFill.Id);
                ogs.SetCutForegroundPatternColor(red);
            }

            return ogs;
        }

        private static Dictionary<long, string> BuildViewSheetMap(Document doc)
        {
            var sheetNumbers = new Dictionary<long, string>();
            foreach (ViewSheet s in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
            {
                sheetNumbers[RevitCompat.GetIdValue(s.Id)] = s.SheetNumber;
            }

            var map = new Dictionary<long, string>();
            foreach (Viewport vp in new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>())
            {
                long sid = RevitCompat.GetIdValue(vp.SheetId);
                if (sheetNumbers.TryGetValue(sid, out string num))
                    map[RevitCompat.GetIdValue(vp.ViewId)] = num;
            }

            foreach (ScheduleSheetInstance ssi in new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>())
            {
                long sid = RevitCompat.GetIdValue(ssi.OwnerViewId);
                if (sheetNumbers.TryGetValue(sid, out string num))
                    map[RevitCompat.GetIdValue(ssi.ScheduleId)] = num;
            }

            return map;
        }

        private static bool IsInternalSystemView(View v)
        {
            return v.ViewType == ViewType.ProjectBrowser ||
                   v.ViewType == ViewType.SystemBrowser ||
                   v.ViewType == ViewType.Internal ||
                   v.ViewType == ViewType.Undefined;
        }

        private static string MapShortViewType(ViewType vt)
        {
            switch (vt)
            {
                case ViewType.FloorPlan:
                case ViewType.EngineeringPlan:
                case ViewType.AreaPlan:
                    return "floor";
                case ViewType.CeilingPlan:
                    return "ceiling";
                case ViewType.Section:
                case ViewType.Detail:
                    return "section";
                case ViewType.Elevation:
                    return "elevation";
                case ViewType.ThreeD:
                    return "3d";
                case ViewType.DraftingView:
                    return "drafting";
                case ViewType.Legend:
                    return "legend";
                case ViewType.Schedule:
                case ViewType.ColumnSchedule:
                case ViewType.PanelSchedule:
                    return "schedule";
                case ViewType.DrawingSheet:
                    return "sheet";
                default:
                    return vt.ToString().ToLowerInvariant();
            }
        }

        private static string SafeGetDiscipline(View v)
        {
            try { return v.Discipline.ToString(); }
            catch { return null; }
        }

        private static bool TryParseVec3Mm(JToken token, out Vec3Mm vec)
        {
            vec = default;
            if (!(token is JArray arr) || arr.Count != 3) return false;
            try
            {
                vec = new Vec3Mm(arr[0].Value<double>(), arr[1].Value<double>(), arr[2].Value<double>());
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static XYZ ToXyzFeet(Vec3Mm mm) =>
            new XYZ(UnitConverter.MmToFeet(mm.X), UnitConverter.MmToFeet(mm.Y), UnitConverter.MmToFeet(mm.Z));

        private static BoundingBoxXYZ ToRevitWorldBbox(BboxMm mm) => new BoundingBoxXYZ
        {
            Min = ToXyzFeet(mm.Min),
            Max = ToXyzFeet(mm.Max)
        };
    }
}
