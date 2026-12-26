using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Shared tool schemas for Z4 documentation, scheduling, and ISO 19650 export tools.
    /// </summary>
    public static class Z4ToolSchemas
    {
        private static JObject Point3Schema(string desc) => new JObject
        {
            ["type"] = "array",
            ["items"] = new JObject { ["type"] = "number" },
            ["minItems"] = 3,
            ["maxItems"] = 3,
            ["description"] = desc
        };

        private static JObject PointListSchema(string desc) => new JObject
        {
            ["type"] = "array",
            ["items"] = new JObject
            {
                ["type"] = "array",
                ["items"] = new JObject { ["type"] = "number" },
                ["minItems"] = 3,
                ["maxItems"] = 3
            },
            ["description"] = desc
        };

        private static JObject IntArraySchema(string desc) => new JObject
        {
            ["type"] = "array",
            ["items"] = new JObject { ["type"] = "integer" },
            ["description"] = desc
        };

        private static JObject DryRunProp() => new JObject
        {
            ["type"] = "boolean",
            ["default"] = false,
            ["description"] = "If true, preview changes in a rolled-back transaction without modifying the model (default false)."
        };

        public static readonly ToolSchemaSpec CreateSheets = new ToolSchemaSpec(
            name: "create_sheets",
            description: "Create one or more drawing sheets with unique numbers, names, and title block family type. Example: {\"sheets\":[{\"number\":\"M-101\",\"name\":\"Level 1 HVAC Plan\"}]}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["sheets"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["number"] = new JObject { ["type"] = "string", ["description"] = "Unique sheet number (e.g. 'M-101')." },
                                ["name"] = new JObject { ["type"] = "string", ["description"] = "Sheet title/name." },
                                ["titleBlock"] = new JObject { ["type"] = "string", ["description"] = "Optional title block type ('Family: Type' or Type name)." },
                                ["titleBlockId"] = new JObject { ["type"] = "integer", ["description"] = "Optional title block FamilySymbol ElementId." }
                            },
                            ["required"] = new JArray("number", "name"),
                            ["additionalProperties"] = false
                        },
                        ["description"] = "Sheets to create (max 500)."
                    },
                    ["titleBlock"] = new JObject { ["type"] = "string", ["description"] = "Default title block type applied when omitted on individual sheet items." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("sheets"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec PlaceViewsOnSheet = new ToolSchemaSpec(
            name: "place_views_on_sheet",
            description: "Place views onto a sheet at explicit [x,y] mm positions or automatic grid layout inside the title block usable area; refuses views already on another sheet. Example: {\"sheetNumber\":\"M-101\",\"views\":[{\"viewId\":12345}],\"layout\":\"auto\"}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["sheetId"] = new JObject { ["type"] = "integer", ["description"] = "Target ViewSheet ElementId." },
                    ["sheetNumber"] = new JObject { ["type"] = "string", ["description"] = "Target sheet number (alternative to sheetId)." },
                    ["views"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "View ElementId." },
                                ["viewName"] = new JObject { ["type"] = "string", ["description"] = "View name (alternative to viewId)." },
                                ["xMm"] = new JObject { ["type"] = "number", ["description"] = "Optional center X position on sheet in mm." },
                                ["yMm"] = new JObject { ["type"] = "number", ["description"] = "Optional center Y position on sheet in mm." }
                            },
                            ["additionalProperties"] = false
                        },
                        ["description"] = "Views to place on the sheet."
                    },
                    ["layout"] = new JObject { ["type"] = "string", ["enum"] = new JArray("auto", "explicit"), ["description"] = "Use 'auto' shelf-packing inside title block usable area or 'explicit' xMm/yMm (default 'auto')." },
                    ["viewportType"] = new JObject { ["type"] = "string", ["description"] = "Optional viewport type name (e.g. 'Title w/ Line', 'No Title')." },
                    ["gapMm"] = new JObject { ["type"] = "number", ["description"] = "Gap between auto-packed viewports in mm (default 15)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("views"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec ListSheets = new ToolSchemaSpec(
            name: "list_sheets",
            description: "List drawing sheets in the model with number, name, title block, placed viewports, and revision info (paginated). Example: {\"limit\":50}",
            requiredPermission: PermissionProfile.ReadOnly,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["numberContains"] = new JObject { ["type"] = "string", ["description"] = "Optional substring filter on sheet number." },
                    ["nameContains"] = new JObject { ["type"] = "string", ["description"] = "Optional substring filter on sheet name." },
                    ["limit"] = new JObject { ["type"] = "integer", ["description"] = "Max sheets per page (default 50, max 200)." },
                    ["cursor"] = new JObject { ["type"] = "string", ["description"] = "Pagination cursor." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec TagElements = new ToolSchemaSpec(
            name: "tag_elements",
            description: "Tag elements in a view by element ids or category with optional leader, offset or overlap-avoiding nudging, skipping already-tagged elements unless retag:true. Example: {\"category\":\"Pipes\",\"leader\":true,\"placement\":\"avoid_overlaps\"}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Target view id (defaults to active view)." },
                    ["viewName"] = new JObject { ["type"] = "string", ["description"] = "Target view name (defaults to active view)." },
                    ["elementIds"] = IntArraySchema("Explicit element ids to tag (max 500)."),
                    ["category"] = new JObject { ["type"] = "string", ["description"] = "Tag all visible elements of this category in the view (e.g. 'Doors', 'Pipes')." },
                    ["tagType"] = new JObject { ["type"] = "string", ["description"] = "Tag FamilySymbol ('Family: Type' or Type name); omit or pass 'default' to use category default." },
                    ["leader"] = new JObject { ["type"] = "boolean", ["description"] = "Show leader line (default false)." },
                    ["placement"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("center", "offset", "avoid_overlaps"),
                        ["description"] = "Tag placement mode (default 'avoid_overlaps')."
                    },
                    ["offsetMm"] = Point3Schema("Optional [dx,dy,dz] offset in mm from element center."),
                    ["retag"] = new JObject { ["type"] = "boolean", ["description"] = "If true, tag even if element is already tagged in this view (default false)." },
                    ["dry_run"] = DryRunProp()
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateRoomTags = new ToolSchemaSpec(
            name: "create_room_tags",
            description: "Create room tags in a view for specific roomIds or all placed rooms visible in that view, skipping already-tagged rooms unless retag:true. Example: {\"viewName\":\"Level 1\",\"retag\":false}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Target view id (defaults to active view)." },
                    ["viewName"] = new JObject { ["type"] = "string", ["description"] = "Target view name (defaults to active view)." },
                    ["roomIds"] = IntArraySchema("Optional explicit Room element ids to tag (defaults to all placed rooms visible in the view)."),
                    ["tagType"] = new JObject { ["type"] = "string", ["description"] = "Optional RoomTagType ('Family: Type' or Type name)." },
                    ["retag"] = new JObject { ["type"] = "boolean", ["description"] = "If true, tag even if a room is already tagged in this view (default false)." },
                    ["dry_run"] = DryRunProp()
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec DimensionElements = new ToolSchemaSpec(
            name: "dimension_elements",
            description: "Create a continuous dimension string in a view across grids, wall faces/centerlines, or element centers along a direction with offset (mm). Example: {\"elementIds\":[101,102,103],\"direction\":[1,0,0],\"offsetMm\":1000}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Target view id (defaults to active view)." },
                    ["viewName"] = new JObject { ["type"] = "string", ["description"] = "Target view name (defaults to active view)." },
                    ["elementIds"] = IntArraySchema("Ordered element ids (grids, walls, columns, fixtures) to dimension (>=2)."),
                    ["wallReference"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("centerline", "exterior", "interior"),
                        ["description"] = "Reference face/centerline used for Wall elements (default 'centerline')."
                    },
                    ["direction"] = Point3Schema("Dimension string direction vector [dx,dy,dz] (default [1,0,0] horizontal X)."),
                    ["offsetMm"] = new JObject { ["type"] = "number", ["description"] = "Perpendicular offset of dimension line from reference centers in mm (default 800)." },
                    ["dimensionType"] = new JObject { ["type"] = "string", ["description"] = "Optional DimensionType name." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("elementIds"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateTextNote = new ToolSchemaSpec(
            name: "create_text_note",
            description: "Place a text note annotation in a view at [x,y,z] mm with optional TextNoteType. Example: {\"pointMm\":[2000,3000,0],\"text\":\"ALL PIPES SLOPED 1% TO DRAIN\"}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Target view id (defaults to active view)." },
                    ["viewName"] = new JObject { ["type"] = "string", ["description"] = "Target view name (defaults to active view)." },
                    ["pointMm"] = Point3Schema("Placement point [x,y,z] in mm."),
                    ["text"] = new JObject { ["type"] = "string", ["description"] = "Text note content." },
                    ["type"] = new JObject { ["type"] = "string", ["description"] = "Optional TextNoteType name." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("pointMm", "text"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec RevisionCloud = new ToolSchemaSpec(
            name: "revision_cloud",
            description: "Create a revision cloud polygon (mm) in a view linked to an existing revision (by sequence/name) or a newly created revision with ISO 19650 code (e.g. P01/C01). Example: {\"boundaryMm\":[[0,0,0],[3000,0,0],[3000,2000,0],[0,2000,0]],\"createRevision\":true,\"revisionCode\":\"P01\",\"revisionDescription\":\"Issued for Coordination\"}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Target view/sheet id (defaults to active view)." },
                    ["viewName"] = new JObject { ["type"] = "string", ["description"] = "Target view/sheet name." },
                    ["boundaryMm"] = PointListSchema("Closed polygon vertices [x,y,z] in mm for the revision cloud."),
                    ["revisionSequence"] = new JObject { ["type"] = "integer", ["description"] = "Existing Revision sequence number (1-based)." },
                    ["revisionName"] = new JObject { ["type"] = "string", ["description"] = "Existing Revision description substring." },
                    ["createRevision"] = new JObject { ["type"] = "boolean", ["description"] = "If true, create a new Revision first (default false)." },
                    ["revisionCode"] = new JObject { ["type"] = "string", ["description"] = "ISO 19650 revision code (e.g. 'P01', 'P01.01', 'C01') embedded in the new revision description." },
                    ["revisionDescription"] = new JObject { ["type"] = "string", ["description"] = "Description for a newly created revision." },
                    ["comments"] = new JObject { ["type"] = "string", ["description"] = "Optional Comments parameter on the revision cloud." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("boundaryMm"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateSchedule = new ToolSchemaSpec(
            name: "create_schedule",
            description: "Create a Revit schedule for a category with parameter fields, filters (param/op/value), sorting/grouping, and name. Example: {\"category\":\"Doors\",\"name\":\"Door Schedule - ZG\",\"fields\":[\"Mark\",\"Level\",\"Family and Type\",\"Width\",\"Height\"]}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["category"] = new JObject { ["type"] = "string", ["description"] = "Category name (e.g. 'Doors', 'Pipes') or BuiltInCategory (e.g. 'OST_Doors')." },
                    ["name"] = new JObject { ["type"] = "string", ["description"] = "Schedule view name." },
                    ["fields"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject { ["type"] = "string" },
                        ["description"] = "Ordered list of schedulable parameter names."
                    },
                    ["filters"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["field"] = new JObject { ["type"] = "string", ["description"] = "Field name (must be in fields)." },
                                ["op"] = new JObject { ["type"] = "string", ["description"] = "Operator: equals, not_equals, greater_than, greater_or_equal, less_than, less_or_equal, contains, not_contains, begins_with, ends_with, has_value, has_no_value." },
                                ["value"] = new JObject { ["type"] = "string", ["description"] = "Filter comparison value (omit for has_value/has_no_value)." }
                            },
                            ["required"] = new JArray("field", "op"),
                            ["additionalProperties"] = false
                        },
                        ["description"] = "Optional schedule filter rules."
                    },
                    ["sortBy"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["field"] = new JObject { ["type"] = "string", ["description"] = "Field name to sort/group by." },
                                ["descending"] = new JObject { ["type"] = "boolean", ["description"] = "Descending sort order (default false)." },
                                ["header"] = new JObject { ["type"] = "boolean", ["description"] = "Show group header (default false)." },
                                ["footer"] = new JObject { ["type"] = "boolean", ["description"] = "Show group footer with count/totals (default false)." }
                            },
                            ["required"] = new JArray("field"),
                            ["additionalProperties"] = false
                        },
                        ["description"] = "Optional sorting/grouping fields."
                    },
                    ["itemizeEveryInstance"] = new JObject { ["type"] = "boolean", ["description"] = "Itemize every instance (default true)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("category", "name", "fields"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec ExportScheduleCsv = new ToolSchemaSpec(
            name: "export_schedule_csv",
            description: "Export a Revit schedule to paginated CSV text or write a full UTF-8 CSV file to disk. Example: {\"scheduleName\":\"Door Schedule - ZG\",\"limit\":50}",
            requiredPermission: PermissionProfile.ReadOnly,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["scheduleId"] = new JObject { ["type"] = "integer", ["description"] = "ViewSchedule ElementId." },
                    ["scheduleName"] = new JObject { ["type"] = "string", ["description"] = "Schedule name (case-insensitive)." },
                    ["outputPath"] = new JObject { ["type"] = "string", ["description"] = "Optional file path to write the full CSV file to." },
                    ["limit"] = new JObject { ["type"] = "integer", ["description"] = "Rows per page when returning inline CSV text (default 50, max 200)." },
                    ["cursor"] = new JObject { ["type"] = "string", ["description"] = "Pagination cursor for inline CSV rows." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec Export = new ToolSchemaSpec(
            name: "export",
            description: "Export sheets or views to PDF, DWG, IFC, or NWC using validated ISO 19650-2 container file names (Project-Originator-Volume-Level-Type-Role-Number[_Status_Revision]). Example: {\"format\":\"pdf\",\"allSheets\":true,\"naming\":{\"project\":\"PRJ1\",\"originator\":\"ZGM\",\"volume\":\"ZZ\",\"level\":\"01\",\"type\":\"DR\",\"role\":\"M\",\"number\":\"0001\",\"status\":\"S2\",\"revision\":\"P01\"}}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["format"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("pdf", "dwg", "ifc", "nwc"),
                        ["description"] = "Export format."
                    },
                    ["viewIds"] = IntArraySchema("Sheet or view ids to export (omit if allSheets:true or for full-model IFC/NWC)."),
                    ["allSheets"] = new JObject { ["type"] = "boolean", ["description"] = "If true, export all drawing sheets in the model (default false)." },
                    ["folder"] = new JObject { ["type"] = "string", ["description"] = "Output folder path (defaults to <model folder>\\ZG-MCP\\exports\\)." },
                    ["ifcSetup"] = new JObject { ["type"] = "string", ["description"] = "Optional IFC version/setup preset ('IFC2x3' or 'IFC4', default 'IFC4')." },
                    ["naming"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["project"] = new JObject { ["type"] = "string", ["description"] = "ISO 19650 project code (2-6 uppercase alphanumeric)." },
                            ["originator"] = new JObject { ["type"] = "string", ["description"] = "ISO 19650 originator code (3-6 uppercase alphanumeric)." },
                            ["volume"] = new JObject { ["type"] = "string", ["description"] = "ISO 19650 volume code (2 chars, e.g. 'ZZ')." },
                            ["level"] = new JObject { ["type"] = "string", ["description"] = "ISO 19650 level code (e.g. '01', 'ZZ', 'XX', 'RF')." },
                            ["type"] = new JObject { ["type"] = "string", ["description"] = "ISO 19650 type code (e.g. 'DR', 'M3', 'SH', 'CR')." },
                            ["role"] = new JObject { ["type"] = "string", ["description"] = "ISO 19650-2 UK NA role code (e.g. 'A', 'S', 'M', 'E', 'P', 'Z')." },
                            ["number"] = new JObject { ["type"] = "string", ["description"] = "4-6 digit base number (auto-incremented or overridden per sheet)." },
                            ["status"] = new JObject { ["type"] = "string", ["description"] = "Optional suitability status code (S0..S4, A1..A7, CR)." },
                            ["revision"] = new JObject { ["type"] = "string", ["description"] = "Optional revision code (P01.01, P01, C01)." }
                        },
                        ["additionalProperties"] = false,
                        ["description"] = "ISO 19650-2 naming fields (fallback values also read from sheet parameters ISO_Project/ISO_Originator/etc. when present)."
                    },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("format"),
                ["additionalProperties"] = false
            });

        public static IReadOnlyList<ToolSchemaSpec> All { get; } = new[]
        {
            CreateSheets,
            PlaceViewsOnSheet,
            ListSheets,
            TagElements,
            CreateRoomTags,
            DimensionElements,
            CreateTextNote,
            RevisionCloud,
            CreateSchedule,
            ExportScheduleCsv,
            Export
        };
    }
}
