using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Shared tool schemas for Z3 MEP modelling and inspection tools.
    /// </summary>
    public static class Z3ToolSchemas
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

        public static readonly ToolSchemaSpec CreatePipes = new ToolSchemaSpec(
            name: "create_pipes",
            description: "Create a pipe polyline route (>=2 mm points) with automatic elbows from Routing Preferences, system type, nominal diameter (mm or 'Ø100'), level+offset or absolute Z, and optional slope (‰ or %). Example: {\"pointsMm\":[[0,0,2800],[5000,0,2800],[5000,3000,2800]],\"systemType\":\"Domestic Cold Water\",\"size\":\"Ø50\",\"level\":\"Level 1\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["pointsMm"] = PointListSchema("Ordered route vertices [x,y,z] in mm (>=2 points)."),
                    ["systemType"] = new JObject { ["type"] = "string", ["description"] = "PipingSystemType name (e.g. 'Domestic Cold Water', 'Sanitary')." },
                    ["systemTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional PipingSystemType ElementId." },
                    ["pipeType"] = new JObject { ["type"] = "string", ["description"] = "PipeType name (optional; prefers a type with elbow rules when the route has bends)." },
                    ["pipeTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional PipeType ElementId." },
                    ["size"] = new JObject { ["type"] = "string", ["description"] = "Nominal pipe diameter in mm or inches (e.g. 'Ø100', 'DN50', '50', '6\"', '1 1/2\"')." },
                    ["diameterMm"] = new JObject { ["type"] = "number", ["description"] = "Nominal pipe diameter in mm (alternative to 'size')." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Reference level name." },
                    ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional Level ElementId." },
                    ["offsetMm"] = new JObject { ["type"] = "number", ["description"] = "Optional uniform height offset above level in mm (overrides point Z when specified)." },
                    ["slopePermille"] = new JObject { ["type"] = "number", ["description"] = "Optional pipe slope in permille (‰, mm/m; negative = falling along route)." },
                    ["slopePercent"] = new JObject { ["type"] = "number", ["description"] = "Optional pipe slope in percent (%; e.g. -1 = -10‰)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("pointsMm"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateDucts = new ToolSchemaSpec(
            name: "create_ducts",
            description: "Create a duct polyline route (>=2 mm points) with automatic elbows, system type, round Ø or rectangular WxH size (e.g. '300x200' or 'Ø250'), and level+offset or absolute Z. Example: {\"pointsMm\":[[0,0,3000],[6000,0,3000],[6000,4000,3000]],\"systemType\":\"Supply Air\",\"size\":\"400x250\",\"level\":\"Level 1\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["pointsMm"] = PointListSchema("Ordered route vertices [x,y,z] in mm (>=2 points)."),
                    ["systemType"] = new JObject { ["type"] = "string", ["description"] = "MechanicalSystemType name (e.g. 'Supply Air', 'Return Air', 'Exhaust Air')." },
                    ["systemTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional MechanicalSystemType ElementId." },
                    ["ductType"] = new JObject { ["type"] = "string", ["description"] = "DuctType name (optional; matched to shape and elbow rules when omitted)." },
                    ["ductTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional DuctType ElementId." },
                    ["size"] = new JObject { ["type"] = "string", ["description"] = "Duct size in mm or inches: '300x200', '12\"x10\"', '12x10in', 'Ø250', or '10\"'." },
                    ["diameterMm"] = new JObject { ["type"] = "number", ["description"] = "Round duct diameter in mm (alternative to 'size')." },
                    ["widthMm"] = new JObject { ["type"] = "number", ["description"] = "Rectangular duct width in mm (use with heightMm)." },
                    ["heightMm"] = new JObject { ["type"] = "number", ["description"] = "Rectangular duct height in mm (use with widthMm)." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Reference level name." },
                    ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional Level ElementId." },
                    ["offsetMm"] = new JObject { ["type"] = "number", ["description"] = "Optional uniform height offset above level in mm (overrides point Z when specified)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("pointsMm"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateCableTrays = new ToolSchemaSpec(
            name: "create_cable_trays",
            description: "Create a cable tray polyline route (>=2 mm points) with automatic elbows, tray type, WxH size (e.g. '300x100'), and level+offset or absolute Z. Example: {\"pointsMm\":[[0,0,2900],[5000,0,2900]],\"size\":\"300x100\",\"level\":\"Level 1\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["pointsMm"] = PointListSchema("Ordered route vertices [x,y,z] in mm (>=2 points)."),
                    ["trayType"] = new JObject { ["type"] = "string", ["description"] = "CableTrayType name." },
                    ["trayTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional CableTrayType ElementId." },
                    ["size"] = new JObject { ["type"] = "string", ["description"] = "Tray size WxH in mm (e.g. '300x100')." },
                    ["diameterMm"] = new JObject { ["type"] = "number", ["description"] = "Optional fallback nominal width in mm (prefer size or widthMm/heightMm)." },
                    ["widthMm"] = new JObject { ["type"] = "number", ["description"] = "Tray width in mm." },
                    ["heightMm"] = new JObject { ["type"] = "number", ["description"] = "Tray height in mm." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Reference level name." },
                    ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional Level ElementId." },
                    ["offsetMm"] = new JObject { ["type"] = "number", ["description"] = "Optional uniform height offset above level in mm." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("pointsMm"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateConduits = new ToolSchemaSpec(
            name: "create_conduits",
            description: "Create a conduit polyline route (>=2 mm points) with automatic elbows, conduit type, diameter (mm or 'Ø25'), and level+offset or absolute Z. Example: {\"pointsMm\":[[0,0,2850],[4000,0,2850]],\"size\":\"Ø25\",\"level\":\"Level 1\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["pointsMm"] = PointListSchema("Ordered route vertices [x,y,z] in mm (>=2 points)."),
                    ["conduitType"] = new JObject { ["type"] = "string", ["description"] = "ConduitType name." },
                    ["conduitTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional ConduitType ElementId." },
                    ["size"] = new JObject { ["type"] = "string", ["description"] = "Conduit diameter (e.g. 'Ø25' or '25')." },
                    ["diameterMm"] = new JObject { ["type"] = "number", ["description"] = "Conduit diameter in mm." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Reference level name." },
                    ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional Level ElementId." },
                    ["offsetMm"] = new JObject { ["type"] = "number", ["description"] = "Optional uniform height offset above level in mm." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("pointsMm"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec ConnectElements = new ToolSchemaSpec(
            name: "connect_elements",
            description: "Connect two MEP elements (by connector index or nearest open end to a point) using direct connect, union, transition, elbow, or tee fitting. Example: {\"firstId\":12345,\"secondId\":12346}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["firstId"] = new JObject { ["type"] = "integer", ["description"] = "First MEP element id." },
                    ["secondId"] = new JObject { ["type"] = "integer", ["description"] = "Second MEP element id." },
                    ["thirdId"] = new JObject { ["type"] = "integer", ["description"] = "Optional third branch element id for tee fitting." },
                    ["firstConnector"] = new JObject { ["type"] = "integer", ["description"] = "Optional connector id on firstId (defaults to nearest open connector)." },
                    ["secondConnector"] = new JObject { ["type"] = "integer", ["description"] = "Optional connector id on secondId (defaults to nearest open connector)." },
                    ["nearPointMm"] = Point3Schema("Optional [x,y,z] mm hint to choose the nearest open connector on each element."),
                    ["fitting"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("auto", "direct", "union", "transition", "elbow", "tee"),
                        ["description"] = "Connection strategy (default 'auto')."
                    },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("firstId", "secondId"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec Disconnect = new ToolSchemaSpec(
            name: "disconnect",
            description: "Disconnect MEP connectors between two elements, or disconnect all connectors on one element. Example: {\"firstId\":12345,\"secondId\":12346}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["firstId"] = new JObject { ["type"] = "integer", ["description"] = "First MEP element id." },
                    ["secondId"] = new JObject { ["type"] = "integer", ["description"] = "Optional second MEP element id (if omitted, disconnects all connectors on firstId)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("firstId"),
                ["additionalProperties"] = false
            });

        private static JObject BuildMepPlacementSchema(string kindDesc, bool includeHostFace)
        {
            var props = new JObject
            {
                ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                ["type"] = new JObject { ["type"] = "string", ["description"] = $"Family type name ('Family: Type' or Type name) for {kindDesc}." },
                ["typeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional FamilySymbol ElementId." },
                ["pointMm"] = Point3Schema("Placement point [x,y,z] in mm."),
                ["level"] = new JObject { ["type"] = "string", ["description"] = "Reference level name." },
                ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional Level ElementId." },
                ["elevationOffsetMm"] = new JObject { ["type"] = "number", ["description"] = "Optional offset above level in mm." },
                ["rotationDeg"] = new JObject { ["type"] = "number", ["description"] = "Rotation about vertical Z axis in degrees (default 0)." },
                ["connectToId"] = new JObject { ["type"] = "integer", ["description"] = "Optional pipe/duct ElementId to connect the placed element's nearest open connector to." },
                ["dry_run"] = DryRunProp()
            };

            if (includeHostFace)
            {
                props["hostId"] = new JObject { ["type"] = "integer", ["description"] = "Optional host Ceiling/Wall/Floor ElementId to place a face-hosted terminal on." };
            }

            return new JObject
            {
                ["type"] = "object",
                ["properties"] = props,
                ["required"] = new JArray("pointMm"),
                ["additionalProperties"] = false
            };
        }

        public static readonly ToolSchemaSpec PlaceMepEquipment = new ToolSchemaSpec(
            name: "place_mep_equipment",
            description: "Place mechanical, electrical, or plumbing equipment (AHU, FCU, pump, water heater, panel, etc.) at [x,y,z] mm with level, rotation, and optional connection to a pipe/duct. Example: {\"type\":\"FCU: 600 CFM\",\"pointMm\":[3000,2000,2800],\"level\":\"Level 1\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: BuildMepPlacementSchema("MEP equipment", includeHostFace: true));

        public static readonly ToolSchemaSpec PlaceFixtures = new ToolSchemaSpec(
            name: "place_fixtures",
            description: "Place plumbing, lighting, or sprinkler fixtures at [x,y,z] mm with level, rotation, and optional connection to a pipe/conduit. Example: {\"pointMm\":[2500,1500,0],\"level\":\"Level 1\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: BuildMepPlacementSchema("plumbing/lighting/fire fixture", includeHostFace: true));

        public static readonly ToolSchemaSpec PlaceTerminals = new ToolSchemaSpec(
            name: "place_terminals",
            description: "Place HVAC air terminals (diffusers, grilles) at [x,y,z] mm with level, rotation, optional ceiling hostId face placement, and optional duct connection. Example: {\"pointMm\":[3000,3000,2700],\"level\":\"Level 1\",\"hostId\":54321}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: BuildMepPlacementSchema("air terminal", includeHostFace: true));

        public static readonly ToolSchemaSpec SizeAndSlope = new ToolSchemaSpec(
            name: "size_and_slope",
            description: "Resize pipes/ducts/trays/conduits (ids or whole connected run) and/or apply a pipe slope (‰ or %) keeping the start elevation fixed. Example: {\"elementIds\":[12345],\"wholeRun\":true,\"size\":\"Ø100\",\"slopePermille\":-10}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["elementIds"] = IntArraySchema("MEP curve element ids (max 500)."),
                    ["wholeRun"] = new JObject { ["type"] = "boolean", ["description"] = "If true, walk connected segments in the same run starting from elementIds[0] (default false)." },
                    ["size"] = new JObject { ["type"] = "string", ["description"] = "Target size ('Ø100', '300x200', etc.)." },
                    ["diameterMm"] = new JObject { ["type"] = "number", ["description"] = "Target round diameter in mm." },
                    ["widthMm"] = new JObject { ["type"] = "number", ["description"] = "Target rectangular width in mm." },
                    ["heightMm"] = new JObject { ["type"] = "number", ["description"] = "Target rectangular height in mm." },
                    ["slopePermille"] = new JObject { ["type"] = "number", ["description"] = "Target pipe slope in permille (‰, mm/m; keeps start elevation fixed)." },
                    ["slopePercent"] = new JObject { ["type"] = "number", ["description"] = "Target pipe slope in percent (%)." },
                    ["allowPartial"] = new JObject { ["type"] = "boolean", ["description"] = "If true, keep valid segment updates when some fail; default false rolls back all changes if any segment fails." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("elementIds"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec TraceSystem = new ToolSchemaSpec(
            name: "trace_system",
            description: "Walk connected MEP connectors starting from an element; returns ordered elements, branches, open ends, and system name (paginated). Example: {\"startId\":12345}",
            requiredPermission: PermissionProfile.ReadOnly,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["startId"] = new JObject { ["type"] = "integer", ["description"] = "Starting MEP element id." },
                    ["maxDepth"] = new JObject { ["type"] = "integer", ["description"] = "Maximum traversal hops (default 500, max 2000)." },
                    ["limit"] = new JObject { ["type"] = "integer", ["description"] = "Page size (default 50, max 200)." },
                    ["cursor"] = new JObject { ["type"] = "string", ["description"] = "Pagination cursor." }
                },
                ["required"] = new JArray("startId"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec DisconnectedEnds = new ToolSchemaSpec(
            name: "disconnected_ends",
            description: "Find open/unconnected MEP connectors in the active view, a level, a system, or the whole model (paginated). Example: {\"scope\":\"view\",\"category\":\"Pipes\"}",
            requiredPermission: PermissionProfile.ReadOnly,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["scope"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("view", "level", "system", "all"),
                        ["description"] = "Search scope (default 'all')."
                    },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Level name (used when scope='level')." },
                    ["system"] = new JObject { ["type"] = "string", ["description"] = "MEP system name substring (used when scope='system')." },
                    ["category"] = new JObject { ["type"] = "string", ["description"] = "Optional category filter (e.g. 'Pipes', 'Ducts', 'Cable Trays', 'Conduits')." },
                    ["limit"] = new JObject { ["type"] = "integer", ["description"] = "Page size (default 50, max 200)." },
                    ["cursor"] = new JObject { ["type"] = "string", ["description"] = "Pagination cursor." }
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec RouteBetween = new ToolSchemaSpec(
            name: "route_between",
            description: "Plan and build a simple orthogonal MEP route (max 3 legs, Z-first or XY-first) between two open connectors with obstacle bbox clearance checking (mm); dry_run previews planned legs. Example: {\"fromId\":12345,\"toId\":12346,\"order\":\"xy_first\",\"clearanceMm\":50}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["fromId"] = new JObject { ["type"] = "integer", ["description"] = "Start MEP element id." },
                    ["toId"] = new JObject { ["type"] = "integer", ["description"] = "End MEP element id." },
                    ["fromConnector"] = new JObject { ["type"] = "integer", ["description"] = "Optional start connector index." },
                    ["toConnector"] = new JObject { ["type"] = "integer", ["description"] = "Optional end connector index." },
                    ["order"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("xy_first", "z_first"),
                        ["description"] = "Routing leg priority (default 'xy_first')."
                    },
                    ["clearanceMm"] = new JObject { ["type"] = "number", ["description"] = "Minimum bbox clearance from other model elements in mm (default 50)." },
                    ["systemType"] = new JObject { ["type"] = "string", ["description"] = "Optional system type override (inferred from endpoints when omitted)." },
                    ["ductType"] = new JObject { ["type"] = "string", ["description"] = "Optional DuctType name for HVAC routes (inferred from start duct or auto-selected with elbow rules when omitted)." },
                    ["pipeType"] = new JObject { ["type"] = "string", ["description"] = "Optional PipeType name for piping routes (inferred from start pipe or auto-selected with elbow rules when omitted)." },
                    ["size"] = new JObject { ["type"] = "string", ["description"] = "Optional size override in mm or inches (e.g. '300x200', '12\"x10\"', '6\"'; inferred from start connector when omitted)." },
                    ["diameterMm"] = new JObject { ["type"] = "number", ["description"] = "Optional round diameter override in mm (alternative to 'size')." },
                    ["widthMm"] = new JObject { ["type"] = "number", ["description"] = "Optional rectangular width override in mm (use with heightMm)." },
                    ["heightMm"] = new JObject { ["type"] = "number", ["description"] = "Optional rectangular height override in mm (use with widthMm)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("fromId", "toId"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec Insulate = new ToolSchemaSpec(
            name: "insulate",
            description: "Apply or remove pipe/duct insulation by element ids or system name, with insulation type and thickness (mm). Example: {\"elementIds\":[12345,12346],\"thicknessMm\":25}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["elementIds"] = IntArraySchema("Pipe/duct/fitting element ids (max 500)."),
                    ["system"] = new JObject { ["type"] = "string", ["description"] = "Alternative: apply/remove across all pipes/ducts in this system name." },
                    ["insulationType"] = new JObject { ["type"] = "string", ["description"] = "PipeInsulationType or DuctInsulationType name (optional; defaults to first loaded)." },
                    ["thicknessMm"] = new JObject { ["type"] = "number", ["description"] = "Insulation thickness in mm (required unless remove=true)." },
                    ["remove"] = new JObject { ["type"] = "boolean", ["description"] = "If true, remove existing insulation instead of adding it (default false)." },
                    ["dry_run"] = DryRunProp()
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec PlaceSupports = new ToolSchemaSpec(
            name: "place_supports",
            description: "Place generic point-based hangers/supports along pipe or duct runs using a size-based spacing table (mm) while skipping exclusion zones near fittings/reducers. Example: {\"elementIds\":[12345],\"wholeRun\":true,\"exclusionMm\":300}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["elementIds"] = IntArraySchema("Pipe/duct element ids to support."),
                    ["wholeRun"] = new JObject { ["type"] = "boolean", ["description"] = "If true, walk connected straight segments in the run from elementIds[0] (default false)." },
                    ["supportType"] = new JObject { ["type"] = "string", ["description"] = "Support/hanger FamilySymbol ('Family: Type' or Type name); errors list loaded hanger/support families." },
                    ["supportTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional support FamilySymbol ElementId." },
                    ["spacingMm"] = new JObject { ["type"] = "number", ["description"] = "Optional fixed spacing override in mm (otherwise uses default size-based spacing table)." },
                    ["exclusionMm"] = new JObject { ["type"] = "number", ["description"] = "Distance in mm to skip near ends/fittings/reducers (default 300)." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Optional reference level override (defaults to segment level)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("elementIds"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec TeeInto = new ToolSchemaSpec(
            name: "tee_into",
            description: "Split a header pipe/duct and connect a perpendicular branch with a tee (or a takeoff tap without splitting when duct routing prefers taps) in one atomic transaction. Example: {\"headerId\":12345,\"branchPointMm\":[4000,3000,2800],\"size\":\"Ø50\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["headerId"] = new JObject { ["type"] = "integer", ["description"] = "Header Pipe or Duct ElementId to branch off." },
                    ["branchPointMm"] = Point3Schema("Free end point [x,y,z] in mm of a new perpendicular branch to create (mutually exclusive with branchId)."),
                    ["branchId"] = new JObject { ["type"] = "integer", ["description"] = "Existing Pipe or Duct ElementId with an open end meeting the header at 90 deg (mutually exclusive with branchPointMm)." },
                    ["size"] = new JObject { ["type"] = "string", ["description"] = "Optional size for a newly created branch (e.g. 'Ø50', '300x200', '6\"')." },
                    ["pipeType"] = new JObject { ["type"] = "string", ["description"] = "Optional PipeType name for a new pipe branch." },
                    ["ductType"] = new JObject { ["type"] = "string", ["description"] = "Optional DuctType name for a new duct branch." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("headerId"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec AssignCircuit = new ToolSchemaSpec(
            name: "assign_circuit",
            description: "Create an electrical circuit from elements and optionally assign it to a distribution panel, validating connectors, existing circuits, and voltages first. Example: {\"elementIds\":[12345,12346],\"systemType\":\"Power\",\"panelId\":98765}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["elementIds"] = IntArraySchema("Electrical element ids to include in the circuit (max 500)."),
                    ["systemType"] = new JObject { ["type"] = "string", ["description"] = "Electrical system type: Power (default), Data, Telephone, Security, FireAlarm, NurseCall, Controls, Communication." },
                    ["panelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional panel (Electrical Equipment FamilyInstance) ElementId to assign the circuit to." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("elementIds"),
                ["additionalProperties"] = false
            });

        public static IReadOnlyList<ToolSchemaSpec> All { get; } = new[]
        {
            CreatePipes,
            CreateDucts,
            CreateCableTrays,
            CreateConduits,
            ConnectElements,
            Disconnect,
            TeeInto,
            AssignCircuit,
            PlaceMepEquipment,
            PlaceFixtures,
            PlaceTerminals,
            SizeAndSlope,
            TraceSystem,
            DisconnectedEnds,
            RouteBetween,
            Insulate,
            PlaceSupports
        };
    }
}
