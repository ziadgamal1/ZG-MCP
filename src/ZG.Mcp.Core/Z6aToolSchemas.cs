using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Shared tool schemas for Z6a loadable family tools.
    /// </summary>
    public static class Z6aToolSchemas
    {
        private static JObject Point3Schema(string desc) => new JObject
        {
            ["type"] = "array",
            ["items"] = new JObject { ["type"] = "number" },
            ["minItems"] = 3,
            ["maxItems"] = 3,
            ["description"] = desc
        };

        private static JObject DryRunProp(bool defaultTrue = false) => new JObject
        {
            ["type"] = "boolean",
            ["default"] = defaultTrue,
            ["description"] = defaultTrue
                ? "If true (default), preview unused family types that would be purged without deleting. Pass dry_run:false to commit."
                : "If true, preview changes in a rolled-back transaction without modifying the model (default false)."
        };

        public static readonly ToolSchemaSpec FindFamilyFiles = new ToolSchemaSpec(
            name: "find_family_files",
            description: "Search .rfa family files in Revit library paths, default year libraries, and configured Family folders (max depth 6, 5000 files, 10s budget; paginated). Example: {\"nameContains\":\"Door\",\"categoryGuess\":\"Doors\"}",
            requiredPermission: PermissionProfile.ReadOnly,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["nameContains"] = new JObject { ["type"] = "string", ["description"] = "Case-insensitive substring match on family filename." },
                    ["categoryGuess"] = new JObject { ["type"] = "string", ["description"] = "Optional category/folder hint (e.g. 'Doors', 'Pipe Fittings', 'Mechanical')." },
                    ["limit"] = new JObject { ["type"] = "integer", ["description"] = "Max files per page (default 50, max 200)." },
                    ["cursor"] = new JObject { ["type"] = "string", ["description"] = "Pagination cursor." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec LoadFamily = new ToolSchemaSpec(
            name: "load_family",
            description: "Load a .rfa family by absolute path or name search, with overwrite mode and optional type-catalog symbol subset; blocks newer Revit versions. Example: {\"name\":\"Single-Flush\",\"overwrite_existing\":\"none\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["path"] = new JObject { ["type"] = "string", ["description"] = "Absolute path to a .rfa file (no URLs; UNC allowed only if configured in Family folders)." },
                    ["name"] = new JObject { ["type"] = "string", ["description"] = "Alternative: family name to locate via find_family_files (ambiguous matches return candidates)." },
                    ["categoryGuess"] = new JObject { ["type"] = "string", ["description"] = "Optional category hint when searching by 'name'." },
                    ["overwrite_existing"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("none", "types_only", "types_and_parameters"),
                        ["description"] = "Behavior if family is already loaded (default 'none')."
                    },
                    ["types"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject { ["type"] = "string" },
                        ["description"] = "Optional list of type names to load from a type-catalog (.txt) family."
                    },
                    ["dry_run"] = DryRunProp()
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec ListLoadedFamilies = new ToolSchemaSpec(
            name: "list_loaded_families",
            description: "List families currently loaded in the model filtered by category, name, or in-place flag, with each family's types, ids, and instance counts (paginated). Example: {\"category\":\"Doors\",\"inPlace\":false}",
            requiredPermission: PermissionProfile.ReadOnly,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["category"] = new JObject { ["type"] = "string", ["description"] = "Optional category name or BuiltInCategory filter." },
                    ["nameContains"] = new JObject { ["type"] = "string", ["description"] = "Optional case-insensitive substring filter on family name." },
                    ["inPlace"] = new JObject { ["type"] = "boolean", ["description"] = "Filter in-place families (true) or loadable families (false)." },
                    ["limit"] = new JObject { ["type"] = "integer", ["description"] = "Max families per page (default 50, max 200)." },
                    ["cursor"] = new JObject { ["type"] = "string", ["description"] = "Pagination cursor." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec PlaceFamilyInstance = new ToolSchemaSpec(
            name: "place_family_instance",
            description: "Place any loadable family type automatically matching its FamilyPlacementType: level point, two-level, hosted on wall/floor/ceiling, nearest face, line-based (start/end), or view-based. Example: {\"type\":\"Desk: 1525 x 762mm\",\"pointMm\":[3000,2000,0],\"level\":\"Level 1\",\"rotationDeg\":90}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["type"] = new JObject { ["type"] = "string", ["description"] = "Family type ('Family: Type' or Type name)." },
                    ["typeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional FamilySymbol ElementId." },
                    ["pointMm"] = Point3Schema("Placement point [x,y,z] in mm (for point, hosted, face, work-plane, or view-based families)."),
                    ["startMm"] = Point3Schema("Start point [x,y,z] in mm (for line-based families)."),
                    ["endMm"] = Point3Schema("End point [x,y,z] in mm (for line-based families)."),
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Base level name." },
                    ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional base level ElementId." },
                    ["topLevel"] = new JObject { ["type"] = "string", ["description"] = "Optional top level name (for TwoLevelsBased families)." },
                    ["elevationOffsetMm"] = new JObject { ["type"] = "number", ["description"] = "Optional elevation offset above level in mm." },
                    ["hostId"] = new JObject { ["type"] = "integer", ["description"] = "Optional host element id (wall/floor/ceiling or element for nearest-face hosting)." },
                    ["viewId"] = new JObject { ["type"] = "integer", ["description"] = "Optional view id (for 2D view-based / curve-detail families; defaults to active view)." },
                    ["rotationDeg"] = new JObject { ["type"] = "number", ["description"] = "Rotation about vertical Z axis in degrees (default 0)." },
                    ["dry_run"] = DryRunProp()
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec DuplicateFamilyType = new ToolSchemaSpec(
            name: "duplicate_family_type",
            description: "Duplicate an existing family/element type with a new name and optional type parameter values (mm/m²/m³/deg auto-converted). Example: {\"sourceType\":\"Basic Wall: Generic - 200mm\",\"newTypeName\":\"Generic - 250mm\",\"parameters\":{\"Comments\":\"New type\"}}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["sourceType"] = new JObject { ["type"] = "string", ["description"] = "Source type ('Family: Type' or Type name)." },
                    ["sourceTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional source ElementType ElementId." },
                    ["newTypeName"] = new JObject { ["type"] = "string", ["description"] = "Name for the duplicated type." },
                    ["parameters"] = new JObject
                    {
                        ["type"] = "object",
                        ["description"] = "Optional map of parameter name -> value (string, number in mm/m²/m³/deg, or bool) applied to the new type."
                    },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("newTypeName"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec ReloadFamily = new ToolSchemaSpec(
            name: "reload_family",
            description: "Reload an already-loaded family from a .rfa path (or locate matching .rfa in configured library paths). Example: {\"familyName\":\"Single-Flush\",\"overwrite_existing\":\"types_and_parameters\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["familyName"] = new JObject { ["type"] = "string", ["description"] = "Loaded family name." },
                    ["familyId"] = new JObject { ["type"] = "integer", ["description"] = "Optional loaded Family ElementId." },
                    ["path"] = new JObject { ["type"] = "string", ["description"] = "Optional explicit .rfa file path (auto-searched if omitted)." },
                    ["overwrite_existing"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("types_only", "types_and_parameters"),
                        ["description"] = "Overwrite behavior on reload (default 'types_only')."
                    },
                    ["dry_run"] = DryRunProp()
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec PurgeUnusedFamilyTypes = new ToolSchemaSpec(
            name: "purge_unused_family_types",
            description: "Purge loadable family types with zero placed instances (Full permission required; dry_run defaults to TRUE). Example: {\"category\":\"Furniture\",\"dry_run\":true}",
            requiredPermission: PermissionProfile.Full,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["category"] = new JObject { ["type"] = "string", ["description"] = "Optional category filter (e.g. 'Doors', 'Furniture')." },
                    ["familyName"] = new JObject { ["type"] = "string", ["description"] = "Optional family name substring filter." },
                    ["dry_run"] = DryRunProp(defaultTrue: true)
                },
                ["additionalProperties"] = false
            });

        public static IReadOnlyList<ToolSchemaSpec> All { get; } = new[]
        {
            FindFamilyFiles,
            LoadFamily,
            ListLoadedFamilies,
            PlaceFamilyInstance,
            DuplicateFamilyType,
            ReloadFamily,
            PurgeUnusedFamilyTypes
        };
    }
}
