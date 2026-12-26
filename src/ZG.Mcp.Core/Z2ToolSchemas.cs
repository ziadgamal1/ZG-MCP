using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Shared tool schemas for Z2 architecture &amp; structure modelling tools.
    /// </summary>
    public static class Z2ToolSchemas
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

        private static JObject DryRunProp(bool defaultTrue = false) => new JObject
        {
            ["type"] = "boolean",
            ["default"] = defaultTrue,
            ["description"] = defaultTrue
                ? "If true (default), preview what would be deleted in a rolled-back transaction. Pass dry_run:false to commit."
                : "If true, preview changes in a rolled-back transaction without modifying the model (default false)."
        };

        public static readonly ToolSchemaSpec CreateLevels = new ToolSchemaSpec(
            name: "create_levels",
            description: "Create one or more building levels at specified elevations (mm), optionally creating floor plan views. Example: {\"levels\":[{\"name\":\"Level 2\",\"elevationMm\":4000}],\"createPlanViews\":true}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["levels"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["name"] = new JObject { ["type"] = "string", ["description"] = "Level name." },
                                ["elevationMm"] = new JObject { ["type"] = "number", ["description"] = "Elevation in mm." }
                            },
                            ["required"] = new JArray("name", "elevationMm"),
                            ["additionalProperties"] = false
                        },
                        ["description"] = "List of levels to create (max 500)."
                    },
                    ["createPlanViews"] = new JObject { ["type"] = "boolean", ["description"] = "If true, also create a Floor Plan view for each new level (default false)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("levels"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateGrids = new ToolSchemaSpec(
            name: "create_grids",
            description: "Create straight or arc structural grid lines from start/end (and optional arc midPoint) in mm. Example: {\"grids\":[{\"name\":\"A\",\"startMm\":[0,0,0],\"endMm\":[0,12000,0]}]}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["grids"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["name"] = new JObject { ["type"] = "string", ["description"] = "Grid bubble name (e.g. 'A', '1')." },
                                ["startMm"] = Point3Schema("Start point [x,y,z] in mm."),
                                ["endMm"] = Point3Schema("End point [x,y,z] in mm."),
                                ["midPointMm"] = Point3Schema("Optional point on arc [x,y,z] in mm to create a curved grid.")
                            },
                            ["required"] = new JArray("startMm", "endMm"),
                            ["additionalProperties"] = false
                        },
                        ["description"] = "List of grids to create (max 500)."
                    },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("grids"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateWalls = new ToolSchemaSpec(
            name: "create_walls",
            description: "Create walls along a polyline of [x,y,z] mm points (open or closed) with wall type, base/top constraints or unconnected height, structural flag, and location line. Example: {\"pointsMm\":[[0,0,0],[10000,0,0],[10000,6000,0],[0,6000,0]],\"closed\":true,\"level\":\"Level 1\",\"heightMm\":3000}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["pointsMm"] = PointListSchema("Ordered polyline vertices [x,y,z] in mm."),
                    ["closed"] = new JObject { ["type"] = "boolean", ["description"] = "If true, connect the last point back to the first point (default false)." },
                    ["wallType"] = new JObject { ["type"] = "string", ["description"] = "Wall type name ('Family: Type' or Type name); defaults to first basic wall type." },
                    ["wallTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional WallType ElementId." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Base level name." },
                    ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional base level ElementId." },
                    ["baseOffsetMm"] = new JObject { ["type"] = "number", ["description"] = "Base offset from base level in mm (default 0)." },
                    ["topLevel"] = new JObject { ["type"] = "string", ["description"] = "Optional top constraint level name." },
                    ["topLevelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional top constraint level ElementId." },
                    ["topOffsetMm"] = new JObject { ["type"] = "number", ["description"] = "Top offset in mm when topLevel is set (default 0)." },
                    ["heightMm"] = new JObject { ["type"] = "number", ["description"] = "Unconnected wall height in mm when topLevel is omitted (default 3000)." },
                    ["structural"] = new JObject { ["type"] = "boolean", ["description"] = "True for structural wall, false for architectural (default false)." },
                    ["locationLine"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("wall_centerline", "core_centerline", "finish_exterior", "finish_interior", "core_exterior", "core_interior"),
                        ["description"] = "Wall location line (default 'wall_centerline')."
                    },
                    ["flip"] = new JObject { ["type"] = "boolean", ["description"] = "Flip exterior/interior orientation (default false)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("pointsMm"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateFloors = new ToolSchemaSpec(
            name: "create_floors",
            description: "Create a floor from an outer closed boundary polygon (mm) and optional inner hole polygons, with floor type, level, offset, and structural flag. Example: {\"boundaryMm\":[[0,0,0],[10000,0,0],[10000,6000,0],[0,6000,0]],\"level\":\"Level 1\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["boundaryMm"] = PointListSchema("Outer closed boundary polygon vertices [x,y,z] in mm."),
                    ["holesMm"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = PointListSchema("Inner hole polygon vertices [x,y,z] in mm."),
                        ["description"] = "Optional list of inner hole polygons (each strictly inside boundaryMm)."
                    },
                    ["floorType"] = new JObject { ["type"] = "string", ["description"] = "Floor type name ('Family: Type' or Type name)." },
                    ["floorTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional FloorType ElementId." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Level name." },
                    ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional Level ElementId." },
                    ["offsetMm"] = new JObject { ["type"] = "number", ["description"] = "Height offset from level in mm (default 0)." },
                    ["structural"] = new JObject { ["type"] = "boolean", ["description"] = "True for structural floor (default false)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("boundaryMm"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateCeilings = new ToolSchemaSpec(
            name: "create_ceilings",
            description: "Create a ceiling from a closed boundary polygon (mm) with optional holes, ceiling type, level, and height above level (mm). Example: {\"boundaryMm\":[[0,0,0],[10000,0,0],[10000,6000,0],[0,6000,0]],\"level\":\"Level 1\",\"heightMm\":2700}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["boundaryMm"] = PointListSchema("Outer closed boundary polygon vertices [x,y,z] in mm."),
                    ["holesMm"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = PointListSchema("Inner hole polygon vertices [x,y,z] in mm."),
                        ["description"] = "Optional inner cutout polygons."
                    },
                    ["ceilingType"] = new JObject { ["type"] = "string", ["description"] = "Ceiling type name ('Family: Type' or Type name)." },
                    ["ceilingTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional CeilingType ElementId." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Level name." },
                    ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional Level ElementId." },
                    ["heightMm"] = new JObject { ["type"] = "number", ["description"] = "Height offset above level in mm (default 2600)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("boundaryMm"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateRoofs = new ToolSchemaSpec(
            name: "create_roofs",
            description: "Create a footprint roof from a closed polygon (mm) with flat or per-edge slopes (deg), roof type, and level. Example: {\"boundaryMm\":[[0,0,0],[10000,0,0],[10000,6000,0],[0,6000,0]],\"level\":\"Level 2\",\"slopeDeg\":20}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["boundaryMm"] = PointListSchema("Closed footprint polygon vertices [x,y,z] in mm."),
                    ["slopeDeg"] = new JObject { ["type"] = "number", ["description"] = "Uniform slope in degrees applied to all edges (0 = flat roof; ignored if edgeSlopesDeg is provided)." },
                    ["edgeSlopesDeg"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject { ["type"] = "number" },
                        ["description"] = "Optional slope in degrees per footprint edge (0 = gable/flat edge, length must match edge count)."
                    },
                    ["roofType"] = new JObject { ["type"] = "string", ["description"] = "Roof type name ('Family: Type' or Type name)." },
                    ["roofTypeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional RoofType ElementId." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Base level name." },
                    ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional Level ElementId." },
                    ["offsetMm"] = new JObject { ["type"] = "number", ["description"] = "Base offset from level in mm (default 0)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("boundaryMm"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec PlaceDoorsWindows = new ToolSchemaSpec(
            name: "place_doors_windows",
            description: "Place one or more doors or windows in host wall(s) by offset along wall (mm) or world point (mm), with optional sill height and hand/facing flips. Example: {\"items\":[{\"wallId\":12345,\"kind\":\"door\",\"offsetMm\":2000}]}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["items"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["wallId"] = new JObject { ["type"] = "integer", ["description"] = "Host Wall ElementId." },
                                ["kind"] = new JObject { ["type"] = "string", ["enum"] = new JArray("door", "window"), ["description"] = "Category hint when type is omitted ('door' or 'window')." },
                                ["type"] = new JObject { ["type"] = "string", ["description"] = "Family type name ('Family: Type' or Type name)." },
                                ["typeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional FamilySymbol ElementId." },
                                ["offsetMm"] = new JObject { ["type"] = "number", ["description"] = "Distance along the host wall from its start endpoint in mm." },
                                ["pointMm"] = Point3Schema("Alternative world placement point [x,y,z] in mm (projected onto host wall)."),
                                ["sillHeightMm"] = new JObject { ["type"] = "number", ["description"] = "Sill height in mm (typical for windows, e.g. 900)." },
                                ["flipHand"] = new JObject { ["type"] = "boolean", ["description"] = "Flip left/right swing hand (default false)." },
                                ["flipFacing"] = new JObject { ["type"] = "boolean", ["description"] = "Flip interior/exterior facing (default false)." }
                            },
                            ["required"] = new JArray("wallId"),
                            ["additionalProperties"] = false
                        },
                        ["description"] = "Doors/windows to place (max 500)."
                    },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("items"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateRooms = new ToolSchemaSpec(
            name: "create_rooms",
            description: "Create rooms on a level at specific [x,y,z] mm points or automatically in all enclosed unlocated circuits on that level. Example: {\"level\":\"Level 1\",\"allEnclosed\":true}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Level name." },
                    ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional Level ElementId." },
                    ["allEnclosed"] = new JObject { ["type"] = "boolean", ["description"] = "If true, place rooms in every enclosed unlocated region on the level (default false)." },
                    ["rooms"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["pointMm"] = Point3Schema("Placement point [x,y,z] in mm inside an enclosed region."),
                                ["name"] = new JObject { ["type"] = "string", ["description"] = "Optional room name." },
                                ["number"] = new JObject { ["type"] = "string", ["description"] = "Optional room number." }
                            },
                            ["required"] = new JArray("pointMm"),
                            ["additionalProperties"] = false
                        },
                        ["description"] = "Specific room points to create (max 500)."
                    },
                    ["dry_run"] = DryRunProp()
                },
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec PlaceColumns = new ToolSchemaSpec(
            name: "place_columns",
            description: "Place structural or architectural columns at [x,y,z] mm points with base/top levels, offsets, and rotation (deg). Example: {\"pointsMm\":[[0,0,0],[6000,0,0]],\"baseLevel\":\"Level 1\",\"topLevel\":\"Level 2\",\"structural\":true}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["pointsMm"] = PointListSchema("Column placement points [x,y,z] in mm (max 500)."),
                    ["type"] = new JObject { ["type"] = "string", ["description"] = "Column family type ('Family: Type' or Type name)." },
                    ["typeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional FamilySymbol ElementId." },
                    ["baseLevel"] = new JObject { ["type"] = "string", ["description"] = "Base level name." },
                    ["baseLevelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional base level ElementId." },
                    ["baseOffsetMm"] = new JObject { ["type"] = "number", ["description"] = "Base offset in mm (default 0)." },
                    ["topLevel"] = new JObject { ["type"] = "string", ["description"] = "Optional top level name." },
                    ["topLevelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional top level ElementId." },
                    ["topOffsetMm"] = new JObject { ["type"] = "number", ["description"] = "Top offset in mm (default 0)." },
                    ["structural"] = new JObject { ["type"] = "boolean", ["description"] = "True for structural column, false for architectural column (default true)." },
                    ["rotationDeg"] = new JObject { ["type"] = "number", ["description"] = "Rotation about vertical Z axis in degrees (default 0)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("pointsMm"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateBeams = new ToolSchemaSpec(
            name: "create_beams",
            description: "Create one or more structural framing beams from start/end mm points with beam type, level, and z justification. Example: {\"beams\":[{\"startMm\":[0,0,4000],\"endMm\":[6000,0,4000]}],\"level\":\"Level 2\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["beams"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["startMm"] = Point3Schema("Beam start point [x,y,z] in mm."),
                                ["endMm"] = Point3Schema("Beam end point [x,y,z] in mm.")
                            },
                            ["required"] = new JArray("startMm", "endMm"),
                            ["additionalProperties"] = false
                        },
                        ["description"] = "Beam spans to create (max 500)."
                    },
                    ["type"] = new JObject { ["type"] = "string", ["description"] = "Structural framing type ('Family: Type' or Type name)." },
                    ["typeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional FamilySymbol ElementId." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Reference level name." },
                    ["levelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional reference level ElementId." },
                    ["zJustification"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("top", "center", "origin", "bottom"),
                        ["description"] = "Beam Z justification (default 'top')."
                    },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("beams"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateOpenings = new ToolSchemaSpec(
            name: "create_openings",
            description: "Create a shaft opening between two levels, a rectangular wall opening, or a polygon floor/roof/ceiling opening. Example: {\"kind\":\"shaft\",\"bottomLevel\":\"Level 1\",\"topLevel\":\"Level 2\",\"boundaryMm\":[[1000,1000,0],[2500,1000,0],[2500,2500,0],[1000,2500,0]]}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["kind"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("shaft", "wall", "floor"),
                        ["description"] = "Opening type: 'shaft' (between levels), 'wall' (rectangular on wallId), or 'floor' (polygon on floor/ceiling/roof hostId)."
                    },
                    ["hostId"] = new JObject { ["type"] = "integer", ["description"] = "Host Wall/Floor/Roof/Ceiling ElementId (required for kind='wall' or 'floor')." },
                    ["bottomLevel"] = new JObject { ["type"] = "string", ["description"] = "Bottom level name (for kind='shaft')." },
                    ["topLevel"] = new JObject { ["type"] = "string", ["description"] = "Top level name (for kind='shaft')." },
                    ["boundaryMm"] = PointListSchema("Closed polygon vertices [x,y,z] in mm (for kind='shaft' or 'floor')."),
                    ["corner1Mm"] = Point3Schema("First diagonal corner [x,y,z] in mm (for kind='wall')."),
                    ["corner2Mm"] = Point3Schema("Opposite diagonal corner [x,y,z] in mm (for kind='wall')."),
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("kind"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec ModifyElements = new ToolSchemaSpec(
            name: "modify_elements",
            description: "Move, rotate, mirror, copy, or linearly array elements (lengths mm, angles deg); returns new ids for copies/arrays. Example: {\"operation\":\"move\",\"elementIds\":[12345],\"vectorMm\":[1000,0,0]}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["operation"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("move", "rotate", "mirror", "copy", "array"),
                        ["description"] = "Transform operation to apply."
                    },
                    ["elementIds"] = IntArraySchema("Target element ids (max 500)."),
                    ["vectorMm"] = Point3Schema("Translation/copy/array step vector [dx,dy,dz] in mm (for move, copy, array)."),
                    ["originMm"] = Point3Schema("Rotation pivot or mirror plane origin [x,y,z] in mm."),
                    ["axis"] = Point3Schema("Rotation axis direction [x,y,z] (default [0,0,1] vertical Z)."),
                    ["angleDeg"] = new JObject { ["type"] = "number", ["description"] = "Rotation angle in degrees (for rotate)." },
                    ["planeNormal"] = Point3Schema("Mirror plane normal vector [nx,ny,nz] (for mirror)."),
                    ["copy"] = new JObject { ["type"] = "boolean", ["description"] = "For mirror: true keeps originals and mirrors copies (default true)." },
                    ["count"] = new JObject { ["type"] = "integer", ["description"] = "For array: total count including original (minimum 2)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("operation", "elementIds"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec SetParameters = new ToolSchemaSpec(
            name: "set_parameters",
            description: "Bulk-set instance or type parameters by name or BuiltInParameter with automatic unit conversion (mm, m², m³, deg); read-only parameters report per-item errors. Example: {\"updates\":[{\"id\":12345,\"name\":\"Comments\",\"value\":\"Checked\"}]}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["updates"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["id"] = new JObject { ["type"] = "integer", ["description"] = "ElementId." },
                                ["name"] = new JObject { ["type"] = "string", ["description"] = "Parameter display name or BuiltInParameter enum name." },
                                ["value"] = new JObject { ["type"] = new JArray("string", "number", "boolean"), ["description"] = "Value as string, number (mm/m²/m³/deg for doubles), or boolean." },
                                ["type"] = new JObject { ["type"] = "boolean", ["description"] = "If true, set the parameter on the element's ElementType instead of the instance (default false)." }
                            },
                            ["required"] = new JArray("id", "name", "value"),
                            ["additionalProperties"] = false
                        },
                        ["description"] = "Parameter updates to apply (max 500)."
                    },
                    ["allowPartial"] = new JObject { ["type"] = "boolean", ["description"] = "If true, commit successful updates even when some fail (default false: roll back all on any failure)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("updates"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec ChangeType = new ToolSchemaSpec(
            name: "change_type",
            description: "Change the family type of one or more elements to a new valid type by 'Family: Type' name or typeId. Example: {\"elementIds\":[12345],\"type\":\"Basic Wall: Generic - 200mm\"}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["elementIds"] = IntArraySchema("Target element ids (max 500)."),
                    ["type"] = new JObject { ["type"] = "string", ["description"] = "New type name ('Family: Type' or Type name)." },
                    ["typeId"] = new JObject { ["type"] = "integer", ["description"] = "Optional new ElementType ElementId." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("elementIds"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec JoinOrCut = new ToolSchemaSpec(
            name: "join_or_cut",
            description: "Join, unjoin, switch join order, cut, or uncut geometry between pairs of elements. Example: {\"operation\":\"join\",\"pairs\":[{\"firstId\":12345,\"secondId\":12346}]}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["operation"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("join", "unjoin", "switch_join_order", "cut", "uncut"),
                        ["description"] = "Geometry operation to perform on each pair."
                    },
                    ["pairs"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["firstId"] = new JObject { ["type"] = "integer", ["description"] = "First element id (solid to be cut for cut/uncut)." },
                                ["secondId"] = new JObject { ["type"] = "integer", ["description"] = "Second element id (cutting solid/void for cut/uncut)." }
                            },
                            ["required"] = new JArray("firstId", "secondId"),
                            ["additionalProperties"] = false
                        },
                        ["description"] = "Element pairs to process (max 500)."
                    },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("operation", "pairs"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec CreateStairs = new ToolSchemaSpec(
            name: "create_stairs",
            description: "Create a straight stair run (or two runs with a mid-height landing and straight/left/right turn) between two levels inside a failure-safe StairsEditScope. Example: {\"baseLevel\":\"Level 1\",\"topLevel\":\"Level 2\",\"startMm\":[0,0,0],\"direction\":[1,0,0],\"widthMm\":1200}",
            requiredPermission: PermissionProfile.Model,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["baseLevel"] = new JObject { ["type"] = "string", ["description"] = "Base level name." },
                    ["baseLevelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional base level ElementId." },
                    ["topLevel"] = new JObject { ["type"] = "string", ["description"] = "Top level name." },
                    ["topLevelId"] = new JObject { ["type"] = "integer", ["description"] = "Optional top level ElementId." },
                    ["startMm"] = Point3Schema("Run start point [x,y,z] in mm (XY used at baseLevel elevation)."),
                    ["direction"] = new JObject
                    {
                        ["type"] = new JArray("array", "number"),
                        ["items"] = new JObject { ["type"] = "number" },
                        ["minItems"] = 3,
                        ["maxItems"] = 3,
                        ["description"] = "Run direction as [x,y,z] vector or angle in degrees CCW from +X (default [1,0,0])."
                    },
                    ["widthMm"] = new JObject { ["type"] = "number", ["description"] = "Run width in mm (default 1000)." },
                    ["stairsType"] = new JObject { ["type"] = "string", ["description"] = "Optional StairsType name." },
                    ["railings"] = new JObject { ["type"] = "boolean", ["description"] = "Keep/create railings on the stair (default true)." },
                    ["landing"] = new JObject { ["type"] = "boolean", ["description"] = "If true, create two runs with an automatic mid-height landing (default false)." },
                    ["turn"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray("straight", "left", "right"),
                        ["description"] = "Turn direction at mid-height landing when landing:true (default 'straight')."
                    },
                    ["risers"] = new JObject { ["type"] = "integer", ["description"] = "Optional explicit riser count (validated against StairsType max riser height)." },
                    ["treadMm"] = new JObject { ["type"] = "number", ["description"] = "Optional explicit tread depth in mm (validated against StairsType min tread depth)." },
                    ["dry_run"] = DryRunProp()
                },
                ["required"] = new JArray("startMm"),
                ["additionalProperties"] = false
            });

        public static readonly ToolSchemaSpec DeleteElements = new ToolSchemaSpec(
            name: "delete_elements",
            description: "Delete elements (Full permission required; dry_run defaults to TRUE and reports dependent elements Revit would also delete, such as hosted doors). Example: {\"elementIds\":[12345],\"dry_run\":true}",
            requiredPermission: PermissionProfile.Full,
            inputSchema: new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["elementIds"] = IntArraySchema("Element ids to delete (max 500)."),
                    ["dry_run"] = DryRunProp(defaultTrue: true)
                },
                ["required"] = new JArray("elementIds"),
                ["additionalProperties"] = false
            });

        public static IReadOnlyList<ToolSchemaSpec> All { get; } = new[]
        {
            CreateLevels,
            CreateGrids,
            CreateWalls,
            CreateFloors,
            CreateCeilings,
            CreateRoofs,
            PlaceDoorsWindows,
            CreateRooms,
            PlaceColumns,
            CreateBeams,
            CreateOpenings,
            CreateStairs,
            ModifyElements,
            SetParameters,
            ChangeType,
            JoinOrCut,
            DeleteElements
        };
    }
}
