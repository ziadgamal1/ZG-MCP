using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class Z2Tests
    {
        private static readonly HashSet<string> ValidJsonSchemaTypes =
            new HashSet<string>(StringComparer.Ordinal) { "string", "integer", "number", "boolean", "array", "object" };

        [Fact]
        public void AllZ2ToolSchemas_Valid_DryRunPresent_AndDeleteDefaultsTrue()
        {
            Assert.Equal(17, Z2ToolSchemas.All.Count);

            foreach (ToolSchemaSpec spec in Z2ToolSchemas.All)
            {
                Assert.False(string.IsNullOrWhiteSpace(spec.Name));
                Assert.Contains("Example:", spec.Description);

                JObject schema = spec.InputSchema;
                Assert.Equal("object", (string)schema["type"]);
                Assert.False((bool)schema["additionalProperties"]);

                var props = schema["properties"] as JObject;
                Assert.NotNull(props);

                // Every write tool must expose dry_run boolean
                Assert.True(props.ContainsKey("dry_run"), $"Tool '{spec.Name}' must define dry_run.");
                Assert.Equal("boolean", (string)props["dry_run"]["type"]);

                if (spec.Name == "delete_elements")
                {
                    Assert.Equal(PermissionProfile.Full, spec.RequiredPermission);
                    Assert.True((bool)props["dry_run"]["default"], "delete_elements dry_run MUST default to true.");
                }
                else
                {
                    Assert.Equal(PermissionProfile.Model, spec.RequiredPermission);
                    Assert.False((bool)props["dry_run"]["default"], $"Tool '{spec.Name}' dry_run should default to false.");
                }

                foreach (JProperty p in props.Properties())
                {
                    var propObj = p.Value as JObject;
                    Assert.NotNull(propObj);
                    if (propObj["type"] is JArray typeArr)
                    {
                        Assert.NotEmpty(typeArr);
                        foreach (JToken t in typeArr)
                            Assert.Contains((string)t, ValidJsonSchemaTypes);
                    }
                    else
                    {
                        Assert.Contains((string)propObj["type"], ValidJsonSchemaTypes);
                    }
                    Assert.False(string.IsNullOrWhiteSpace((string)propObj["description"]));
                }

                if (schema["required"] is JArray req)
                {
                    foreach (JToken r in req)
                    {
                        Assert.True(props.ContainsKey((string)r), $"Required prop '{r}' missing on '{spec.Name}'.");
                    }
                }
            }
        }

        [Fact]
        public void PolygonValidation_Closed_MinEdge_SelfIntersection_AndHolesInside()
        {
            // Valid 10m x 6m rectangle (with repeated closing vertex)
            var rect = new[]
            {
                new Vec3Mm(0, 0, 0),
                new Vec3Mm(10000, 0, 0),
                new Vec3Mm(10000, 6000, 0),
                new Vec3Mm(0, 6000, 0),
                new Vec3Mm(0, 0, 0)
            };
            Assert.True(ModellingMath.TryValidateClosedPolygon(rect, out var norm, out var err, 1.0), err);
            Assert.Equal(4, norm.Count);

            // Edge < 1 mm rejected
            var tinyEdge = new[]
            {
                new Vec3Mm(0, 0, 0),
                new Vec3Mm(0.5, 0, 0),
                new Vec3Mm(1000, 1000, 0),
                new Vec3Mm(0, 1000, 0)
            };
            Assert.False(ModellingMath.TryValidateClosedPolygon(tinyEdge, out _, out var tinyErr, 1.0));
            Assert.Contains("shorter than", tinyErr);

            // Self-intersecting bowtie rejected
            var bowtie = new[]
            {
                new Vec3Mm(0, 0, 0),
                new Vec3Mm(5000, 5000, 0),
                new Vec3Mm(5000, 0, 0),
                new Vec3Mm(0, 5000, 0)
            };
            Assert.False(ModellingMath.TryValidateClosedPolygon(bowtie, out _, out var bowErr, 1.0));
            Assert.Contains("self-intersects", bowErr);

            // Valid inner hole accepted
            var goodHole = new[]
            {
                new Vec3Mm(2000, 2000, 0),
                new Vec3Mm(4000, 2000, 0),
                new Vec3Mm(4000, 4000, 0),
                new Vec3Mm(2000, 4000, 0)
            };
            Assert.True(ModellingMath.TryValidatePolygonWithHoles(rect, new[] { goodHole }, out _, out var holes, out var hErr), hErr);
            Assert.Single(holes);

            // Hole outside boundary rejected
            var outsideHole = new[]
            {
                new Vec3Mm(12000, 1000, 0),
                new Vec3Mm(14000, 1000, 0),
                new Vec3Mm(14000, 3000, 0),
                new Vec3Mm(12000, 3000, 0)
            };
            Assert.False(ModellingMath.TryValidatePolygonWithHoles(rect, new[] { outsideHole }, out _, out _, out var outErr));
            Assert.Contains("outside", outErr);

            // Hole crossing boundary rejected
            var crossingHole = new[]
            {
                new Vec3Mm(8000, 2000, 0),
                new Vec3Mm(12000, 2000, 0),
                new Vec3Mm(12000, 4000, 0),
                new Vec3Mm(8000, 4000, 0)
            };
            Assert.False(ModellingMath.TryValidatePolygonWithHoles(rect, new[] { crossingHole }, out _, out _, out _));
        }

        [Fact]
        public void WallPolylineSegmentation_OpenClosedAndShortEdge()
        {
            var pts = new[]
            {
                new Vec3Mm(0, 0, 0),
                new Vec3Mm(10000, 0, 0),
                new Vec3Mm(10000, 6000, 0),
                new Vec3Mm(0, 6000, 0)
            };

            Assert.True(ModellingMath.TrySegmentPolyline(pts, closed: false, out var openSegs, out _));
            Assert.Equal(3, openSegs.Count);
            Assert.Equal(10000, openSegs[0].LengthMm, 3);
            Assert.Equal(6000, openSegs[1].LengthMm, 3);

            Assert.True(ModellingMath.TrySegmentPolyline(pts, closed: true, out var closedSegs, out _));
            Assert.Equal(4, closedSegs.Count);
            Assert.Equal(6000, closedSegs[3].LengthMm, 3);

            // Short segment < 1 mm rejected
            var bad = new[] { new Vec3Mm(0, 0, 0), new Vec3Mm(0.4, 0, 0) };
            Assert.False(ModellingMath.TrySegmentPolyline(bad, closed: false, out _, out _));
        }

        [Fact]
        public void RoofSlopePerEdge_FlatUniformGableAndValidation()
        {
            // Flat roof (no slopes)
            Assert.True(ModellingMath.TryResolveRoofSlopes(4, null, 0.0, out var flatSlopes, out var flatDef, out _));
            Assert.All(flatDef, d => Assert.False(d));
            Assert.All(flatSlopes, s => Assert.Equal(0.0, s));

            // Gable roof: 2 sloped edges (30 deg), 2 gable edges (0 deg)
            Assert.True(ModellingMath.TryResolveRoofSlopes(4, new[] { 30.0, 0.0, 30.0, 0.0 }, null, out var gable, out var def, out _));
            Assert.True(def[0]);
            Assert.False(def[1]);
            Assert.Equal(Math.Tan(Math.PI / 6.0), gable[0], 6);
            Assert.Equal(0.0, gable[1], 6);

            // Mismatched count rejected
            Assert.False(ModellingMath.TryResolveRoofSlopes(4, new[] { 20.0, 20.0 }, null, out _, out _, out _));

            // Invalid slope >= 85 deg or negative rejected
            Assert.False(ModellingMath.TryResolveRoofSlopes(4, null, 89.0, out _, out _, out _));
            Assert.False(ModellingMath.TryResolveRoofSlopes(4, null, -5.0, out _, out _, out _));
        }

        [Fact]
        public void LinearArrayOffsets_AndBatchCapValidation()
        {
            Assert.True(ModellingMath.TryComputeLinearArrayOffsets(4, new Vec3Mm(3000, 0, 0), out var offsets, out _));
            Assert.Equal(3, offsets.Count);
            Assert.Equal(3000, offsets[0].X);
            Assert.Equal(6000, offsets[1].X);
            Assert.Equal(9000, offsets[2].X);

            Assert.False(ModellingMath.TryComputeLinearArrayOffsets(1, new Vec3Mm(3000, 0, 0), out _, out _));
            Assert.False(ModellingMath.TryComputeLinearArrayOffsets(3, new Vec3Mm(0, 0, 0), out _, out _));

            Assert.True(ModellingMath.TryValidateBatchCount(500, "walls", out _, out _));
            Assert.False(ModellingMath.TryValidateBatchCount(501, "walls", out var err, out var fix));
            Assert.Contains("500", err);
            Assert.Contains("batches", fix);
        }

        [Fact]
        public void ParameterUnitConversionBySpec_Accurate()
        {
            Assert.Equal(1.0, ModellingMath.ConvertParameterDisplayToInternal(304.8, ParameterValueSpec.LengthMm), 6);
            Assert.Equal(1.0, ModellingMath.ConvertParameterDisplayToInternal(UnitConverter.SqMetersPerSqFoot, ParameterValueSpec.AreaSqM), 6);
            Assert.Equal(1.0, ModellingMath.ConvertParameterDisplayToInternal(UnitConverter.CuMetersPerCuFoot, ParameterValueSpec.VolumeCuM), 6);
            Assert.Equal(Math.PI / 2.0, ModellingMath.ConvertParameterDisplayToInternal(90.0, ParameterValueSpec.AngleDeg), 6);
            Assert.Equal(1.0, ModellingMath.ConvertParameterDisplayToInternal(45.0, ParameterValueSpec.SlopeDeg), 6);
            Assert.Equal(42.5, ModellingMath.ConvertParameterDisplayToInternal(42.5, ParameterValueSpec.RawDouble), 6);
        }

        [Fact]
        public void ClosestNameMatcher_RanksSubstringAndTyposFirst()
        {
            var types = new[]
            {
                "Basic Wall: Generic - 100mm",
                "Basic Wall: Generic - 200mm",
                "Basic Wall: Exterior - Brick",
                "Curtain Wall: Storefront"
            };

            List<string> bySub = ModellingMath.FindClosestNames("200mm", types, 3);
            Assert.Equal("Basic Wall: Generic - 200mm", bySub[0]);

            var levels = new[] { "Level 1", "Level 2", "Roof", "Basement" };
            List<string> byTypo = ModellingMath.FindClosestNames("Levl 2", levels, 2);
            Assert.Equal("Level 2", byTypo[0]);
        }
    }
}
