using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z4AnnotationTools
    {
        public static void RegisterAll(ToolRegistry registry, RevitDispatcher dispatcher)
        {
            Register(registry, dispatcher, Z4ToolSchemas.TagElements, HandleTagElements);
            Register(registry, dispatcher, Z4ToolSchemas.CreateRoomTags, HandleCreateRoomTags);
            Register(registry, dispatcher, Z4ToolSchemas.DimensionElements, HandleDimensionElements);
            Register(registry, dispatcher, Z4ToolSchemas.CreateTextNote, HandleCreateTextNote);
            Register(registry, dispatcher, Z4ToolSchemas.RevisionCloud, HandleRevisionCloud);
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
        // 4. tag_elements
        // =====================================================================
        private static ToolResult HandleTagElements(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            View view = ResolveTargetView(doc, uiApp, args?["viewId"]?.Value<long?>(), args?["viewName"]?.Value<string>(), out ToolResult vErr);
            if (view == null) return vErr;

            List<Element> targets = new List<Element>();
            if (!RevitModellingHelpers.TryParseElementIds(args?["elementIds"], "elementIds", out List<ElementId> explicitIds, out bool hasElemIds, out ToolResult idErr))
                return idErr;
            string categoryFilter = args?["category"]?.Value<string>()?.Trim();

            if (hasElemIds)
            {
                if (explicitIds.Count == 0)
                    return ToolResult.Error("INVALID_PARAMS", "'elementIds' was provided as an empty array; refusing to fall back to category.", "Provide at least one element id or omit 'elementIds'.");

                var missingIds = new List<long>();
                foreach (ElementId id in explicitIds)
                {
                    Element el = doc.GetElement(id);
                    if (el == null) missingIds.Add(RevitCompat.GetIdValue(id));
                    else targets.Add(el);
                }
                if (missingIds.Count > 0)
                    return RevitModellingHelpers.BuildMissingElementsError(missingIds, "elementIds");
            }
            else if (!string.IsNullOrEmpty(categoryFilter))
            {
                if (!Z0Tools.TryResolveCategoryId(doc, categoryFilter, out ElementId catId))
                    return ToolResult.Error("CATEGORY_NOT_FOUND", $"Category '{categoryFilter}' not found.", "Pass a valid Revit category name (e.g. 'Doors', 'Walls', 'Pipes').");

                targets = new FilteredElementCollector(doc, view.Id)
                    .OfCategoryId(catId)
                    .WhereElementIsNotElementType()
                    .ToList();
            }
            else
            {
                return ToolResult.Error("INVALID_PARAMS", "Provide 'elementIds' or 'category'.", "Example: {\"category\":\"Doors\",\"placement\":\"avoid_overlaps\"}.");
            }

            if (targets.Count == 0)
                return ToolResult.Error("NOT_FOUND", "No taggable elements found in the target view.", "Check view visibility or elementIds.");

            if (!RevitModellingHelpers.CheckBatchLimit(targets.Count, "elements to tag", out ToolResult batchErr))
                return batchErr;

            string tagTypeName = args?["tagType"]?.Value<string>()?.Trim();
            FamilySymbol tagSymbol = null;
            if (!string.IsNullOrEmpty(tagTypeName) && !tagTypeName.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                tagSymbol = RevitModellingHelpers.ResolveElementType<FamilySymbol>(doc, null, tagTypeName, null, out ToolResult symErr);
                if (tagSymbol == null) return symErr;
            }

            bool addLeader = args?["leader"]?.Value<bool?>() ?? false;
            string placement = (args?["placement"]?.Value<string>() ?? "avoid_overlaps").Trim().ToLowerInvariant();
            bool retag = args?["retag"]?.Value<bool?>() ?? false;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            Vec3Mm offsetMm = RevitModellingHelpers.TryParseVec3Mm(args?["offsetMm"], out Vec3Mm parsedOff)
                ? parsedOff
                : new Vec3Mm(0, 0, 0);

            return ExecuteTagBatch(doc, view, targets, tagSymbol, addLeader, placement, offsetMm, retag, dryRun);
        }

        // =====================================================================
        // 4b. create_room_tags
        // =====================================================================
        private static ToolResult HandleCreateRoomTags(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            View view = ResolveTargetView(doc, uiApp, args?["viewId"]?.Value<long?>(), args?["viewName"]?.Value<string>(), out ToolResult vErr);
            if (view == null) return vErr;

            List<Element> targets = new List<Element>();
            if (!RevitModellingHelpers.TryParseElementIds(args?["roomIds"], "roomIds", out List<ElementId> explicitIds, out bool hasRoomIds, out ToolResult idErr))
                return idErr;

            if (hasRoomIds)
            {
                if (explicitIds.Count == 0)
                    return ToolResult.Error("INVALID_PARAMS", "'roomIds' was provided as an empty array; refusing to fall back to all rooms.", "Provide at least one room id or omit 'roomIds'.");

                var missingIds = new List<long>();
                foreach (ElementId id in explicitIds)
                {
                    Element el = doc.GetElement(id);
                    if (el == null)
                    {
                        missingIds.Add(RevitCompat.GetIdValue(id));
                    }
                    else if (!(el is Room))
                    {
                        return ToolResult.Error(
                            "INVALID_ELEMENT",
                            $"Element {RevitCompat.GetIdValue(id)} ('{el.Category?.Name ?? el.GetType().Name}') is not a Room.",
                            "Pass Room element ids in 'roomIds' or use tag_elements for other categories.");
                    }
                    else
                    {
                        targets.Add(el);
                    }
                }
                if (missingIds.Count > 0)
                    return RevitModellingHelpers.BuildMissingElementsError(missingIds, "roomIds");
            }
            else
            {
                targets = new FilteredElementCollector(doc, view.Id)
                    .OfCategory(BuiltInCategory.OST_Rooms)
                    .WhereElementIsNotElementType()
                    .OfType<Room>()
                    .Where(r => r.Location is LocationPoint lp && lp.Point != null)
                    .Cast<Element>()
                    .ToList();
            }

            if (targets.Count == 0)
                return ToolResult.Error("NOT_FOUND", $"No placed rooms found in view '{view.Name}'.", "Verify rooms are placed and visible in the target view, or pass explicit roomIds.");

            if (!RevitModellingHelpers.CheckBatchLimit(targets.Count, "rooms to tag", out ToolResult batchErr))
                return batchErr;

            string tagTypeName = args?["tagType"]?.Value<string>()?.Trim();
            FamilySymbol tagSymbol = null;
            if (!string.IsNullOrEmpty(tagTypeName) && !tagTypeName.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                tagSymbol = RevitModellingHelpers.ResolveElementType<FamilySymbol>(
                    doc, null, tagTypeName, BuiltInCategory.OST_RoomTags, out ToolResult symErr); // OfClass rejects RoomTagType: it is not a native class.
                if (tagSymbol == null) return symErr;
            }

            bool retag = args?["retag"]?.Value<bool?>() ?? false;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return ExecuteTagBatch(doc, view, targets, tagSymbol, addLeader: false, placement: "center", offsetMm: new Vec3Mm(0, 0, 0), retag: retag, dryRun: dryRun);
        }

        private static ToolResult ExecuteTagBatch(
            Document doc,
            View view,
            List<Element> targets,
            FamilySymbol tagSymbol,
            bool addLeader,
            string placement,
            Vec3Mm offsetMm,
            bool retag,
            bool dryRun)
        {
            // Find already-tagged element IDs & existing tag boxes in this view (IndependentTag + SpatialElementTag).
            var alreadyTagged = new HashSet<long>();
            var occupiedBoxesMm = new List<Rect2Mm>();
            double approxTagW = Math.Max(400.0, view.Scale * 18.0);
            double approxTagH = Math.Max(180.0, view.Scale * 6.0);

            foreach (IndependentTag existingTag in new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>())
            {
                foreach (ElementId tid in existingTag.GetTaggedLocalElementIds())
                    alreadyTagged.Add(RevitCompat.GetIdValue(tid));

                XYZ hp = existingTag.TagHeadPosition;
                if (hp != null)
                    occupiedBoxesMm.Add(Rect2Mm.FromCenter(UnitConverter.FeetToMm(hp.X), UnitConverter.FeetToMm(hp.Y), approxTagW, approxTagH));
            }

            foreach (SpatialElementTag spatialTag in new FilteredElementCollector(doc, view.Id).OfClass(typeof(SpatialElementTag)).Cast<SpatialElementTag>())
            {
                ElementId taggedId = ElementId.InvalidElementId;
                if (spatialTag is RoomTag rt && rt.Room != null) taggedId = rt.Room.Id;
                else if (spatialTag is AreaTag at && at.Area != null) taggedId = at.Area.Id;
                else if (spatialTag is SpaceTag spt && spt.Space != null) taggedId = spt.Space.Id;

                if (RevitCompat.IsValidId(taggedId))
                    alreadyTagged.Add(RevitCompat.GetIdValue(taggedId));

                XYZ hp = spatialTag.TagHeadPosition;
                if (hp != null)
                    occupiedBoxesMm.Add(Rect2Mm.FromCenter(UnitConverter.FeetToMm(hp.X), UnitConverter.FeetToMm(hp.Y), approxTagW, approxTagH));
            }

            return RevitTransactionHelper.RunWrite(doc, $"ZG: tag {targets.Count} element(s) in '{view.Name}'", dryRun, warnings =>
            {
                var tagIds = new List<long>();
                var alreadySkipped = new List<TagSkipInfo>();
                var failed = new List<TagSkipInfo>();

                foreach (Element el in targets)
                {
                    long eid = RevitCompat.GetIdValue(el.Id);
                    if (!retag && alreadyTagged.Contains(eid))
                    {
                        alreadySkipped.Add(new TagSkipInfo(eid, "Already tagged in view (pass retag:true to add another)."));
                        continue;
                    }

                    if (el is Room || el is Area || el is Space)
                    {
                        if (!(el.Location is LocationPoint lp) || lp.Point == null)
                        {
                            string kindLabel = el is Room ? "Room" : (el is Area ? "Area" : "Space");
                            failed.Add(new TagSkipInfo(eid, $"{kindLabel} is unplaced (no location point)."));
                            continue;
                        }

                        XYZ tagPtFt = ComputeTagPointFeet(lp.Point, offsetMm, placement, approxTagW, approxTagH, occupiedBoxesMm);
                        UV uv = new UV(tagPtFt.X, tagPtFt.Y);

                        try
                        {
                            SpatialElementTag createdTag = null;
                            if (el is Room room)
                            {
                                createdTag = doc.Create.NewRoomTag(new LinkElementId(room.Id), uv, view.Id);
                            }
                            else if (el is Area area)
                            {
                                if (!(view is ViewPlan areaPlan))
                                {
                                    failed.Add(new TagSkipInfo(eid, $"Areas can only be tagged in a plan view (target '{view.Name}' is {view.ViewType})."));
                                    continue;
                                }
                                createdTag = doc.Create.NewAreaTag(areaPlan, area, uv);
                            }
                            else if (el is Space space)
                            {
                                createdTag = doc.Create.NewSpaceTag(space, uv, view);
                            }

                            if (createdTag == null)
                            {
                                failed.Add(new TagSkipInfo(eid, "Revit returned null spatial tag (check loaded Room/Area/Space tag family)."));
                                continue;
                            }

                            if (tagSymbol != null)
                            {
                                if (!TryApplySpatialTagType(createdTag, tagSymbol, out string typeErr))
                                {
                                    doc.Delete(createdTag.Id);
                                    failed.Add(new TagSkipInfo(eid, typeErr));
                                    continue;
                                }
                            }

                            try { createdTag.HasLeader = addLeader; } catch { }
                            tagIds.Add(RevitCompat.GetIdValue(createdTag.Id));
                            alreadyTagged.Add(eid);
                        }
                        catch (Exception ex)
                        {
                            failed.Add(new TagSkipInfo(eid, ex.Message));
                        }
                        continue;
                    }

                    XYZ anchorFt = GetElementAnchorFeet(el, view);
                    if (anchorFt == null)
                    {
                        failed.Add(new TagSkipInfo(eid, "Element has no bounding box or location in this view."));
                        continue;
                    }

                    XYZ indPtFt = ComputeTagPointFeet(anchorFt, offsetMm, placement, approxTagW, approxTagH, occupiedBoxesMm);
                    try
                    {
                        IndependentTag tag = tagSymbol != null
                            ? IndependentTag.Create(doc, tagSymbol.Id, view.Id, new Reference(el), addLeader, TagOrientation.Horizontal, indPtFt)
                            : IndependentTag.Create(doc, view.Id, new Reference(el), addLeader, TagMode.TM_ADDBY_CATEGORY, TagOrientation.Horizontal, indPtFt);

                        if (tag != null)
                        {
                            tagIds.Add(RevitCompat.GetIdValue(tag.Id));
                            alreadyTagged.Add(eid);
                        }
                        else
                        {
                            failed.Add(new TagSkipInfo(eid, "Revit returned null tag (check loaded tag family for this category)."));
                        }
                    }
                    catch (Exception ex)
                    {
                        failed.Add(new TagSkipInfo(eid, ex.Message));
                    }
                }

                return TagBatchEvaluator.BuildResult(view.Name, tagIds, alreadySkipped, failed, warnings);
            });
        }

        private static XYZ ComputeTagPointFeet(
            XYZ anchorFt,
            Vec3Mm offsetMm,
            string placement,
            double approxTagW,
            double approxTagH,
            List<Rect2Mm> occupiedBoxesMm)
        {
            double axMm = UnitConverter.FeetToMm(anchorFt.X) + offsetMm.X;
            double ayMm = UnitConverter.FeetToMm(anchorFt.Y) + offsetMm.Y;
            double azMm = UnitConverter.FeetToMm(anchorFt.Z) + offsetMm.Z;

            if (placement == "avoid_overlaps")
            {
                Rect2Mm placedBox = DocumentationMath.FindNonOverlappingTagBox(axMm, ayMm, approxTagW, approxTagH, occupiedBoxesMm, paddingMm: approxTagH * 0.25);
                occupiedBoxesMm.Add(placedBox);
                axMm = placedBox.CenterX;
                ayMm = placedBox.CenterY;
            }
            else
            {
                occupiedBoxesMm.Add(Rect2Mm.FromCenter(axMm, ayMm, approxTagW, approxTagH));
            }

            return new XYZ(UnitConverter.MmToFeet(axMm), UnitConverter.MmToFeet(ayMm), UnitConverter.MmToFeet(azMm));
        }

        private static bool TryApplySpatialTagType(SpatialElementTag tag, FamilySymbol tagSymbol, out string error)
        {
            error = null;
            if (tag is RoomTag rt && tagSymbol is RoomTagType rtt)
            {
                rt.RoomTagType = rtt;
                return true;
            }
            if (tag is AreaTag at && tagSymbol is AreaTagType att)
            {
                at.AreaTagType = att;
                return true;
            }
            if (tag is SpaceTag spt && tagSymbol is SpaceTagType stt)
            {
                spt.SpaceTagType = stt;
                return true;
            }

            ICollection<ElementId> validTypes = tag.GetValidTypes();
            if (validTypes != null && validTypes.Contains(tagSymbol.Id))
            {
                tag.ChangeTypeId(tagSymbol.Id);
                return true;
            }

            error = $"Tag type '{RevitModellingHelpers.FormatTypeLabel(tagSymbol)}' is not valid for {tag.GetType().Name}.";
            return false;
        }

        // =====================================================================
        // 5. dimension_elements
        // =====================================================================
        private static ToolResult HandleDimensionElements(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            View view = ResolveTargetView(doc, uiApp, args?["viewId"]?.Value<long?>(), args?["viewName"]?.Value<string>(), out ToolResult vErr);
            if (view == null) return vErr;

            if (!RevitModellingHelpers.TryParseElementIds(args?["elementIds"], "elementIds", out List<ElementId> ids, out _, out ToolResult idErr))
                return idErr;
            if (ids.Count < 2)
                return ToolResult.Error("INVALID_PARAMS", "Provide at least 2 elementIds to dimension.", "Pass e.g. elementIds: [101, 102, 103].");

            if (!RevitModellingHelpers.CheckBatchLimit(ids.Count, "dimension references", out ToolResult batchErr))
                return batchErr;

            var missingIds = ids.Where(id => doc.GetElement(id) == null).Select(RevitCompat.GetIdValue).ToList();
            if (missingIds.Count > 0)
                return RevitModellingHelpers.BuildMissingElementsError(missingIds, "elementIds");

            Vec3Mm dirVec = RevitModellingHelpers.TryParseVec3Mm(args?["direction"], out Vec3Mm parsedDir)
                ? parsedDir
                : new Vec3Mm(1, 0, 0);
            XYZ dir = new XYZ(dirVec.X, dirVec.Y, dirVec.Z);
            if (dir.GetLength() < 1e-6)
                return ToolResult.Error("INVALID_PARAMS", "direction vector cannot be zero-length.", "Use e.g. [1,0,0] or [0,1,0].");
            dir = dir.Normalize();

            double offsetMm = args?["offsetMm"]?.Value<double?>() ?? 800.0;
            string wallRefMode = (args?["wallReference"]?.Value<string>() ?? "centerline").Trim().ToLowerInvariant();
            string dimTypeName = args?["dimensionType"]?.Value<string>()?.Trim();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            DimensionType dimType = null;
            if (!string.IsNullOrEmpty(dimTypeName))
            {
                dimType = RevitModellingHelpers.ResolveElementType<DimensionType>(doc, null, dimTypeName, null, out ToolResult dtErr);
                if (dimType == null) return dtErr;
            }

            var refArray = new ReferenceArray();
            var anchorPoints = new List<XYZ>();
            var refused = new JArray();

            foreach (ElementId eid in ids)
            {
                Element el = doc.GetElement(eid);
                long idVal = RevitCompat.GetIdValue(eid);
                if (el == null)
                {
                    refused.Add(new JObject { ["elementId"] = idVal, ["reason"] = "Element not found." });
                    continue;
                }

                Reference r = ExtractDimensionReference(el, wallRefMode, dir, out string refErr);
                if (r == null)
                {
                    refused.Add(new JObject { ["elementId"] = idVal, ["reason"] = refErr });
                    continue;
                }

                refArray.Append(r);
                XYZ pt = GetElementAnchorFeet(el, view);
                if (pt != null) anchorPoints.Add(pt);
            }

            if (refArray.Size < 2)
            {
                return ToolResult.Error(
                    "INSUFFICIENT_REFERENCES",
                    $"Only {refArray.Size} valid dimension reference(s) extracted (minimum 2 required).",
                    "Ensure elements are parallel grids, walls, or family instances visible in this view. Refused: " + refused.ToString(Newtonsoft.Json.Formatting.None));
            }

            // Build dimension line offset perpendicular to direction.
            XYZ avg = anchorPoints.Count > 0
                ? new XYZ(anchorPoints.Average(p => p.X), anchorPoints.Average(p => p.Y), anchorPoints.Average(p => p.Z))
                : XYZ.Zero;
            XYZ viewNormal = view.ViewDirection != null && view.ViewDirection.GetLength() > 1e-6 ? view.ViewDirection.Normalize() : XYZ.BasisZ;
            XYZ perp = viewNormal.CrossProduct(dir);
            if (perp.GetLength() < 1e-6) perp = XYZ.BasisY;
            else perp = perp.Normalize();

            XYZ lineOrigin = avg + perp * UnitConverter.MmToFeet(offsetMm);
            Line dimLine = Line.CreateBound(lineOrigin - dir * 5.0, lineOrigin + dir * 5.0);

            return RevitTransactionHelper.RunWrite(doc, $"ZG: dimension {refArray.Size} element(s) in '{view.Name}'", dryRun, warnings =>
            {
                if (refused.Count > 0)
                    warnings.Add($"{refused.Count} element reference(s) were skipped (see data.refused).");

                Dimension dim = dimType != null
                    ? doc.Create.NewDimension(view, dimLine, refArray, dimType)
                    : doc.Create.NewDimension(view, dimLine, refArray);

                if (dim == null)
                {
                    return ToolResult.Error(
                        "DIMENSION_FAILED",
                        "Revit could not create a dimension string from the given references.",
                        "Verify references are parallel to each other and perpendicular to 'direction'.");
                }

                long did = RevitCompat.GetIdValue(dim.Id);
                return ToolResult.Ok(
                    $"Created dimension (id {did}) across {refArray.Size} reference(s) in '{view.Name}'.",
                    new JObject
                    {
                        ["ids"] = new JArray(did),
                        ["id"] = did,
                        ["referenceCount"] = refArray.Size,
                        ["refused"] = refused
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 6. create_text_note
        // =====================================================================
        private static ToolResult HandleCreateTextNote(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            View view = ResolveTargetView(doc, uiApp, args?["viewId"]?.Value<long?>(), args?["viewName"]?.Value<string>(), out ToolResult vErr);
            if (view == null) return vErr;

            if (!RevitModellingHelpers.TryParseVec3Mm(args?["pointMm"], out Vec3Mm ptMm))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'pointMm': [x,y,z] in mm.", "Pass a valid placement point.");

            string text = args?["text"]?.Value<string>();
            if (string.IsNullOrWhiteSpace(text))
                return ToolResult.Error("INVALID_PARAMS", "Provide non-empty 'text'.", "Pass the note text string.");

            TextNoteType noteType = RevitModellingHelpers.ResolveElementType<TextNoteType>(
                doc, null, args?["type"]?.Value<string>(), null, out ToolResult ntErr);
            if (noteType == null) return ntErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create text note in '{view.Name}'", dryRun, warnings =>
            {
                TextNote note = TextNote.Create(doc, view.Id, RevitModellingHelpers.ToXyzFeet(ptMm), text, noteType.Id);
                long nid = RevitCompat.GetIdValue(note.Id);
                return ToolResult.Ok(
                    $"Created text note (id {nid}) in '{view.Name}'.",
                    new JObject
                    {
                        ["ids"] = new JArray(nid),
                        ["id"] = nid,
                        ["type"] = noteType.Name,
                        ["viewName"] = view.Name
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 7. revision_cloud
        // =====================================================================
        private static ToolResult HandleRevisionCloud(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            View view = ResolveTargetView(doc, uiApp, args?["viewId"]?.Value<long?>(), args?["viewName"]?.Value<string>(), out ToolResult vErr);
            if (view == null) return vErr;

            if (!RevitModellingHelpers.TryParsePointListMm(args?["boundaryMm"], out List<Vec3Mm> rawPts))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'boundaryMm' as a closed polygon of [x,y,z] mm points.", "Pass at least 3 vertices.");

            if (!ModellingMath.TryValidateClosedPolygon(rawPts, out List<Vec3Mm> loop, out string polyErr, ModellingMath.MinEdgeLengthMm))
                return ToolResult.Error("INVALID_GEOMETRY", polyErr, "Ensure polygon edges are >= 1.2 mm and do not self-intersect.");

            bool createRev = args?["createRevision"]?.Value<bool?>() ?? false;
            int? revSeq = args?["revisionSequence"]?.Value<int?>();
            string revName = args?["revisionName"]?.Value<string>()?.Trim();
            string revCode = args?["revisionCode"]?.Value<string>()?.Trim().ToUpperInvariant();
            string revDesc = args?["revisionDescription"]?.Value<string>()?.Trim();
            string comments = args?["comments"]?.Value<string>();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create revision cloud in '{view.Name}'", dryRun, warnings =>
            {
                Revision targetRev = null;
                if (createRev)
                {
                    targetRev = Revision.Create(doc);
                    string fullDesc = !string.IsNullOrEmpty(revCode)
                        ? (string.IsNullOrEmpty(revDesc) ? revCode : $"{revCode} - {revDesc}")
                        : (revDesc ?? "ZG MCP Revision");
                    targetRev.Description = fullDesc;
                    targetRev.RevisionDate = DateTime.Now.ToString("yyyy-MM-dd");
                }
                else
                {
                    var revisions = new FilteredElementCollector(doc)
                        .OfClass(typeof(Revision))
                        .Cast<Revision>()
                        .OrderBy(r => r.SequenceNumber)
                        .ToList();

                    if (revSeq.HasValue)
                        targetRev = revisions.FirstOrDefault(r => r.SequenceNumber == revSeq.Value);
                    else if (!string.IsNullOrEmpty(revName))
                        targetRev = revisions.FirstOrDefault(r => r.Description != null && r.Description.IndexOf(revName, StringComparison.OrdinalIgnoreCase) >= 0);
                    else
                        targetRev = revisions.LastOrDefault();

                    if (targetRev == null)
                    {
                        return ToolResult.Error(
                            "REVISION_NOT_FOUND",
                            "No matching Revision found in the document.",
                            "Pass createRevision: true (with revisionCode e.g. 'P01' or 'C01') or specify a valid revisionSequence.");
                    }
                }

                double zFt = UnitConverter.MmToFeet(loop[0].Z);
                var curves = new List<Curve>(loop.Count);
                for (int i = 0; i < loop.Count; i++)
                {
                    XYZ a = RevitModellingHelpers.ToXyzFeetAtZ(loop[i], zFt);
                    XYZ b = RevitModellingHelpers.ToXyzFeetAtZ(loop[(i + 1) % loop.Count], zFt);
                    curves.Add(Line.CreateBound(a, b));
                }

                RevisionCloud cloud = RevisionCloud.Create(doc, view, targetRev.Id, curves);
                if (!string.IsNullOrWhiteSpace(comments))
                {
                    Parameter cp = cloud.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                    if (cp != null && !cp.IsReadOnly) cp.Set(comments);
                }

                long cid = RevitCompat.GetIdValue(cloud.Id);
                return ToolResult.Ok(
                    $"Created revision cloud (id {cid}) linked to revision #{targetRev.SequenceNumber} ('{targetRev.Description}').",
                    new JObject
                    {
                        ["ids"] = new JArray(cid),
                        ["id"] = cid,
                        ["revisionId"] = RevitCompat.GetIdValue(targetRev.Id),
                        ["revisionSequence"] = targetRev.SequenceNumber,
                        ["revisionDescription"] = targetRev.Description
                    },
                    warnings);
            });
        }

        private static View ResolveTargetView(Document doc, UIApplication uiApp, long? viewId, string viewName, out ToolResult error)
        {
            error = null;
            if (viewId.HasValue)
            {
                View v = doc.GetElement(RevitCompat.CreateElementId(viewId.Value)) as View;
                if (v != null) return v;
                error = ToolResult.Error("VIEW_NOT_FOUND", $"View id {viewId.Value} not found.", "Call list_views to get valid view ids.");
                return null;
            }
            if (!string.IsNullOrWhiteSpace(viewName))
            {
                View v = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                    .FirstOrDefault(x => x != null && !x.IsTemplate && x.Name.Equals(viewName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (v != null) return v;
                error = ToolResult.Error("VIEW_NOT_FOUND", $"View '{viewName}' not found.", "Call list_views to check exact names.");
                return null;
            }
            View active = uiApp.ActiveUIDocument?.ActiveView;
            if (active != null && active.Document != null && active.Document.Equals(doc))
                return active;

            error = ToolResult.Error("NO_ACTIVE_VIEW", "No active view found.", "Open a view or pass viewId/viewName.");
            return null;
        }

        private static XYZ GetElementAnchorFeet(Element el, View view)
        {
            if (el.Location is LocationPoint lp && lp.Point != null) return lp.Point;
            if (el.Location is LocationCurve lc && lc.Curve != null) return lc.Curve.Evaluate(0.5, normalized: true);
            BoundingBoxXYZ bb = el.get_BoundingBox(view) ?? el.get_BoundingBox(null);
            return bb != null ? (bb.Min + bb.Max) * 0.5 : null;
        }

        private static Reference ExtractDimensionReference(Element el, string wallRefMode, XYZ dimDir, out string error)
        {
            error = null;
            if (el is Grid g)
                return new Reference(g);

            if (el is Wall w)
            {
                if (wallRefMode == "exterior")
                {
                    IList<Reference> faces = HostObjectUtils.GetSideFaces(w, ShellLayerType.Exterior);
                    if (faces != null && faces.Count > 0) return faces[0];
                }
                else if (wallRefMode == "interior")
                {
                    IList<Reference> faces = HostObjectUtils.GetSideFaces(w, ShellLayerType.Interior);
                    if (faces != null && faces.Count > 0) return faces[0];
                }
                return new Reference(w);
            }

            if (el is FamilyInstance fi)
            {
                // Pick center reference plane perpendicular to the dimension direction when available.
                bool alongX = Math.Abs(dimDir.X) >= Math.Abs(dimDir.Y);
                FamilyInstanceReferenceType primary = alongX ? FamilyInstanceReferenceType.CenterLeftRight : FamilyInstanceReferenceType.CenterFrontBack;
                FamilyInstanceReferenceType secondary = alongX ? FamilyInstanceReferenceType.CenterFrontBack : FamilyInstanceReferenceType.CenterLeftRight;

                IList<Reference> refs = fi.GetReferences(primary);
                if (refs != null && refs.Count > 0) return refs[0];
                refs = fi.GetReferences(secondary);
                if (refs != null && refs.Count > 0) return refs[0];

                error = $"FamilyInstance '{fi.Name}' exposes no center reference planes for dimensioning.";
                return null;
            }

            if (el is ReferencePlane rp)
                return rp.GetReference();

            error = $"Category '{el.Category?.Name ?? el.GetType().Name}' does not expose a supported linear dimension reference.";
            return null;
        }
    }
}
