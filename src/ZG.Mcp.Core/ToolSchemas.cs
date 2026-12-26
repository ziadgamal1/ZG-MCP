using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    public sealed class ToolSchemaSpec
    {
        public string Name { get; }
        public string Description { get; }
        public PermissionProfile RequiredPermission { get; }
        public JObject InputSchema { get; }

        public ToolSchemaSpec(string name, string description, PermissionProfile requiredPermission, JObject inputSchema)
        {
            Name = name;
            Description = description;
            RequiredPermission = requiredPermission;
            InputSchema = inputSchema;
        }
    }

    /// <summary>
    /// Shared tool schemas for Z1 view tools so Revit tool registration and Core xUnit schema
    /// validation tests stay 100% in sync without referencing RevitAPI.
    /// </summary>
    public static class Z1ToolSchemas
    {
        private static JObject Point3Schema(string desc) => new JObject
        {
            ["type"] = "array",
            ["items"] = new JObject { ["type"] = "number" },
            ["minItems"] = 3,
            ["maxItems"] = 3,
            ["description"] = desc
        };

        private static JObject IntArraySchema(string desc) => new JObject
        {
            ["type"] = "array",
            ["items"] = new JObject { ["type"] = "integer" },
            ["description"] = desc
        };

        public static readonly ToolSchemaSpec ListViews = new ToolSchemaSpec(
            name: "list_views",
            description: "List views in the model filtered by type, level, name, template flag, or sheet placement (paginated). Example: {\"type\":\"floor\",\"isTemplate\":false}",
            requiredPermission: PermissionProfile.ReadOnly,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["type"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("floor", "ceiling", "section", "elevation", "3d", "drafting", "legend", "schedule", "sheet"),
                        ["description"] = "Filter by view type."
                    },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Case-insensitive substring match on associated level name." },
                    ["nameContains"] = new JObject { ["type"] = "string", ["description"] = "Case-insensitive substring match on view name." },
                    ["isTemplate"] = new JObject { ["type"] = "boolean", ["description"] = "Filter view templates (true) or non-templates (false)." },
                    ["onSheet"] = new JObject { ["type"] = "boolean", ["description"] = "Filter views placed on a sheet (true) or not on a sheet (false)." },
                    ["limit"] = new JObject { ["type"] = "integer", ["description"] = "Max views per page (default 50, max 200)." },
                    ["cursor"] = new JObject { ["type"] = "string", ["description"] = "Pagination cursor from a previous list_views call." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec OpenView = new ToolSchemaSpec(
            name: "open_view",
            description: "Activate and bring a view to the front in Revit by id or exact name. Example: {\"name\":\"Level 1\"}",
            requiredPermission: PermissionProfile.ReadOnly,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title (must be the active document to change view)." },
                    ["id"] = new JObject { ["type"] = "integer", ["description"] = "View ElementId." },
                    ["name"] = new JObject { ["type"] = "string", ["description"] = "View name (case-insensitive)." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateView = new ToolSchemaSpec(
            name: "create_view",
            description: "Create a floor/ceiling/structural plan, section, elevation, 3D isometric, or drafting view (supports dry_run and unique_name). Example: {\"kind\":\"floor_plan\",\"level\":\"Level 1\",\"name\":\"L1 - HVAC\",\"unique_name\":true}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["kind"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("floor_plan", "ceiling_plan", "structural_plan", "section", "elevation", "3d", "drafting"),
                        ["description"] = "Kind of view to create."
                    },
                    ["name"] = new JObject { ["type"] = "string", ["description"] = "Optional view name; collisions return a suggested name unless unique_name is true." },
                    ["unique_name"] = new JObject { ["type"] = "boolean", ["description"] = "If true, append ' (2)', ' (3)' automatically when name already exists (default false)." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Level name (required for floor_plan, ceiling_plan, structural_plan)." },
                    ["viewFamilyType"] = new JObject { ["type"] = "string", ["description"] = "Optional ViewFamilyType name." },
                    ["startMm"] = Point3Schema("Section cut-line start [x,y,z] in mm (use with endMm)."),
                    ["endMm"] = Point3Schema("Section cut-line end [x,y,z] in mm (use with startMm)."),
                    ["depthMm"] = new JObject { ["type"] = "number", ["description"] = "Section far-clip depth in mm (default 3000)." },
                    ["heightMm"] = new JObject { ["type"] = "number", ["description"] = "Section vertical height in mm (default 4000)." },
                    ["bottomOffsetMm"] = new JObject { ["type"] = "number", ["description"] = "Section bottom offset relative to start/end Z in mm (default -500)." },
                    ["pointMm"] = Point3Schema("Elevation marker origin [x,y,z] in mm (for kind='elevation')."),
                    ["direction"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("north", "south", "east", "west"),
                        ["description"] = "Look direction for bbox-based section or elevation (default 'north')."
                    },
                    ["elementIds"] = IntArraySchema("Element ids to frame (for section bbox or 3D section box)."),
                    ["bboxMinMm"] = Point3Schema("Bounding box min [x,y,z] in mm (for section or 3D section box)."),
                    ["bboxMaxMm"] = Point3Schema("Bounding box max [x,y,z] in mm (for section or 3D section box)."),
                    ["paddingMm"] = new JObject { ["type"] = "number", ["description"] = "Padding around element/bbox bounds in mm (default 500)." },
                    ["scale"] = new JObject { ["type"] = "integer", ["description"] = "Optional view scale denominator (e.g. 50 or 100)." },
                    ["dry_run"] = new JObject { ["type"] = "boolean", ["description"] = "If true, preview in a rolled-back transaction without saving changes (default false)." }
                },
                ["required"] = new JArray("kind"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec SetViewRange = new ToolSchemaSpec(
            name: "set_view_range",
            description: "Set a plan view's top, cut, bottom, and view-depth planes (offsets in mm and optional level names). Example: {\"viewName\":\"Level 1\",\"cutOffsetMm\":1200,\"topOffsetMm\":2500}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Target plan view id (defaults to active view)." },
                    ["viewName"] = new JObject { ["type"] = "string", ["description"] = "Target plan view name (defaults to active view)." },
                    ["topOffsetMm"] = new JObject { ["type"] = "number", ["description"] = "Top clip plane offset in mm." },
                    ["cutOffsetMm"] = new JObject { ["type"] = "number", ["description"] = "Cut plane offset in mm." },
                    ["bottomOffsetMm"] = new JObject { ["type"] = "number", ["description"] = "Bottom clip plane offset in mm." },
                    ["depthOffsetMm"] = new JObject { ["type"] = "number", ["description"] = "View depth plane offset in mm." },
                    ["topLevel"] = new JObject { ["type"] = "string", ["description"] = "Optional level name for top clip plane (or 'unlimited')." },
                    ["cutLevel"] = new JObject { ["type"] = "string", ["description"] = "Optional level name for cut plane." },
                    ["bottomLevel"] = new JObject { ["type"] = "string", ["description"] = "Optional level name for bottom clip plane." },
                    ["depthLevel"] = new JObject { ["type"] = "string", ["description"] = "Optional level name for view depth plane (or 'unlimited')." },
                    ["dry_run"] = new JObject { ["type"] = "boolean", ["description"] = "If true, validate and roll back without committing (default false)." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CropView = new ToolSchemaSpec(
            name: "crop_view",
            description: "Set a view's crop region from a world bbox (mm) or element ids + padding, and toggle crop/annotation crop visibility. Example: {\"elementIds\":[12345,12346],\"paddingMm\":600,\"cropVisible\":true}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Target view id (defaults to active view)." },
                    ["viewName"] = new JObject { ["type"] = "string", ["description"] = "Target view name (defaults to active view)." },
                    ["bboxMinMm"] = Point3Schema("World crop min [x,y,z] in mm (use with bboxMaxMm)."),
                    ["bboxMaxMm"] = Point3Schema("World crop max [x,y,z] in mm (use with bboxMinMm)."),
                    ["elementIds"] = IntArraySchema("Element ids whose combined bounding box sets the crop."),
                    ["paddingMm"] = new JObject { ["type"] = "number", ["description"] = "Padding around crop box in mm (default 500)." },
                    ["cropActive"] = new JObject { ["type"] = "boolean", ["description"] = "Enable/disable crop box." },
                    ["cropVisible"] = new JObject { ["type"] = "boolean", ["description"] = "Show/hide crop region boundary." },
                    ["annotationCrop"] = new JObject { ["type"] = "boolean", ["description"] = "Enable/disable annotation crop." },
                    ["detachScopeBox"] = new JObject { ["type"] = "boolean", ["description"] = "If true, detach any assigned Scope Box from the view before cropping (default false)." },
                    ["dry_run"] = new JObject { ["type"] = "boolean", ["description"] = "If true, preview and roll back (default false)." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec SetViewProperties = new ToolSchemaSpec(
            name: "set_view_properties",
            description: "Update a view's scale, detail level, discipline, visual style, phase, or phase filter. Example: {\"scale\":50,\"detailLevel\":\"fine\",\"visualStyle\":\"shaded\"}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Target view id (defaults to active view)." },
                    ["viewName"] = new JObject { ["type"] = "string", ["description"] = "Target view name (defaults to active view)." },
                    ["scale"] = new JObject { ["type"] = "integer", ["description"] = "View scale denominator (e.g. 50 for 1:50)." },
                    ["detailLevel"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("coarse", "medium", "fine"),
                        ["description"] = "View detail level."
                    },
                    ["discipline"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("architectural", "structural", "mechanical", "electrical", "plumbing", "coordination"),
                        ["description"] = "View discipline."
                    },
                    ["visualStyle"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("wireframe", "hidden_line", "shaded", "consistent_colors", "realistic"),
                        ["description"] = "View visual/display style."
                    },
                    ["phase"] = new JObject { ["type"] = "string", ["description"] = "Phase name." },
                    ["phaseFilter"] = new JObject { ["type"] = "string", ["description"] = "Phase filter name." },
                    ["dry_run"] = new JObject { ["type"] = "boolean", ["description"] = "If true, preview and roll back (default false)." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec ApplyViewTemplate = new ToolSchemaSpec(
            name: "apply_view_template",
            description: "Apply a view template by name or id to a view (or pass clear:true to detach). Lists available templates on error. Example: {\"viewName\":\"Level 1\",\"templateName\":\"Mechanical Plan\"}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Target view id (defaults to active view)." },
                    ["viewName"] = new JObject { ["type"] = "string", ["description"] = "Target view name (defaults to active view)." },
                    ["templateId"] = new JObject { ["type"] = "integer", ["description"] = "View template ElementId." },
                    ["templateName"] = new JObject { ["type"] = "string", ["description"] = "View template name (case-insensitive)." },
                    ["clear"] = new JObject { ["type"] = "boolean", ["description"] = "If true, remove the assigned view template from the view (default false)." },
                    ["dry_run"] = new JObject { ["type"] = "boolean", ["description"] = "If true, preview and roll back (default false)." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec IsolateElements = new ToolSchemaSpec(
            name: "isolate_elements",
            description: "Temporarily isolate or hide elements/categories in a view, or reset temporary hide/isolate mode. Example: {\"mode\":\"isolate\",\"categories\":[\"Pipes\",\"Pipe Fittings\"]}",
            requiredPermission: PermissionProfile.Document,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Target view id (defaults to active view)." },
                    ["viewName"] = new JObject { ["type"] = "string", ["description"] = "Target view name (defaults to active view)." },
                    ["mode"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("isolate", "hide", "reset"),
                        ["description"] = "Temporary visibility action (default 'isolate')."
                    },
                    ["elementIds"] = IntArraySchema("Element ids to temporarily isolate or hide."),
                    ["categories"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject { ["type"] = "string" },
                        ["description"] = "Category names (e.g. 'Pipes') or BuiltInCategory names (e.g. 'OST_PipeCurves')."
                    },
                    ["dry_run"] = new JObject { ["type"] = "boolean", ["description"] = "If true, preview and roll back (default false)." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec ViewCapture = new ToolSchemaSpec(
            name: "view_capture",
            description: "Export a view (plan, section, 3D, or sheet) as a PNG image so the agent can inspect it visually; supports optional element highlighting and region crop (mm). Example: {\"widthPx\":1280,\"highlight_ids\":[12345]}",
            requiredPermission: PermissionProfile.ReadOnly,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Target view id (defaults to active view)." },
                    ["viewName"] = new JObject { ["type"] = "string", ["description"] = "Target view name (defaults to active view)." },
                    ["widthPx"] = new JObject { ["type"] = "integer", ["description"] = "Output image width in pixels (256..2048, default 1280)." },
                    ["highlight_ids"] = IntArraySchema("Optional element ids highlighted in bright red during capture (restored immediately after)."),
                    ["regionMinMm"] = Point3Schema("Optional temporary crop region min [x,y,z] in mm (use with regionMaxMm)."),
                    ["regionMaxMm"] = Point3Schema("Optional temporary crop region max [x,y,z] in mm (use with regionMinMm).")
                },
                ["additionalProperties"] = false
            });

        public static IReadOnlyList<ToolSchemaSpec> All { get; } = new[]
        {
            ListViews,
            OpenView,
            CreateView,
            SetViewRange,
            CropView,
            SetViewProperties,
            ApplyViewTemplate,
            IsolateElements,
            ViewCapture
        };
    }
}
