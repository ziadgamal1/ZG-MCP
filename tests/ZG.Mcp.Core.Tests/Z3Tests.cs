using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class Z3Tests
    {
        private static readonly HashSet<string> ValidJsonSchemaTypes =
            new HashSet<string>(StringComparer.Ordinal) { "string", "integer", "number", "boolean", "array", "object" };

        [Fact]
        public void AllZ3ToolSchemas_AreValidWithExpectedPermissions()
        {
            Assert.Equal(15, Z3ToolSchemas.All.Count);
            var readOnly = new HashSet<string> { "trace_system", "disconnected_ends" };

            foreach (ToolSchemaSpec spec in Z3ToolSchemas.All)
            {
                Assert.False(string.IsNullOrWhiteSpace(spec.Name));
                Assert.Contains("Example:", spec.Description);

                JObject schema = spec.InputSchema;
                Assert.Equal("object", (string)schema["type"]);
                Assert.False((bool)schema["additionalProperties"]);

                var props = schema["properties"] as JObject;
                Assert.NotNull(props);

                foreach (JProperty p in props.Properties())
                {
                    var pObj = p.Value as JObject;
                    Assert.NotNull(pObj);
                    Assert.Contains((string)pObj["type"], ValidJsonSchemaTypes);
                    Assert.False(string.IsNullOrWhiteSpace((string)pObj["description"]));
                }

                if (schema["required"] is JArray req)
                {
                    foreach (JToken r in req)
                        Assert.True(props.ContainsKey((string)r), $"Required prop '{r}' missing on '{spec.Name}'.");
                }

                if (readOnly.Contains(spec.Name))
                {
                    Assert.Equal(PermissionProfile.ReadOnly, spec.RequiredPermission);
                }
                else
                {
                    Assert.Equal(PermissionProfile.Model, spec.RequiredPermission);
                    Assert.True(props.ContainsKey("dry_run"), $"MEP write tool '{spec.Name}' must expose dry_run.");
                    Assert.Equal("boolean", (string)props["dry_run"]["type"]);
                }
            }
        }

        [Theory]
        [InlineData("\u00D8100", MepShapeKind.Round, 100, 0, 0)]
        [InlineData("DN50", MepShapeKind.Round, 50, 0, 0)]
        [InlineData("DN 150 mm", MepShapeKind.Round, 150, 0, 0)]
        [InlineData("25", MepShapeKind.Round, 25, 0, 0)]
        [InlineData("300x200", MepShapeKind.Rectangular, 0, 300, 200)]
        [InlineData("400\u00D7250 mm", MepShapeKind.Rectangular, 0, 400, 250)]
        public void SizeParsing_RoundAndRectangularFormats(string raw, MepShapeKind expectedShape, double dia, double w, double h)
        {
            Assert.True(MepMath.TryParseSize(raw, out MepSizeSpec spec, out string err), err);
            Assert.Equal(expectedShape, spec.Shape);
            if (expectedShape == MepShapeKind.Round)
                Assert.Equal(dia, spec.DiameterMm, 3);
            else
            {
                Assert.Equal(w, spec.WidthMm, 3);
                Assert.Equal(h, spec.HeightMm, 3);
            }
        }

        [Theory]
        [InlineData("")]
        [InlineData("0")]
        [InlineData("-50")]
        [InlineData("300x0")]
        [InlineData("not-a-size")]
        public void SizeParsing_RejectsInvalidValues(string raw)
        {
            Assert.False(MepMath.TryParseSize(raw, out _, out _));
        }

        [Fact]
        public void PolylineRouteAnalysis_LegsBendsAndHairpinRejection()
        {
            // 90 deg bend then 45 deg bend
            var pts = new[]
            {
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(5000, 0, 2800),
                new Vec3Mm(5000, 3000, 2800),
                new Vec3Mm(7000, 5000, 2800)
            };

            Assert.True(MepMath.TryAnalyzeRoutePolyline(pts, null, out RouteAnalysisResult analysis, out string err), err);
            Assert.Equal(3, analysis.Legs.Count);
            Assert.Equal(2, analysis.Bends.Count);
            Assert.Equal(90.0, analysis.Bends[0].TurnAngleDeg, 1);
            Assert.Equal(45.0, analysis.Bends[1].TurnAngleDeg, 1);

            // 180 deg hairpin reversal rejected
            var hairpin = new[]
            {
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(4000, 0, 2800),
                new Vec3Mm(1000, 0, 2800)
            };
            Assert.False(MepMath.TryAnalyzeRoutePolyline(hairpin, null, out _, out string hairErr));
            Assert.Contains("reverses", hairErr);

            // Too-short leg rejected
            var tiny = new[] { new Vec3Mm(0, 0, 0), new Vec3Mm(0.5, 0, 0) };
            Assert.False(MepMath.TryAnalyzeRoutePolyline(tiny, null, out _, out _));
        }

        [Fact]
        public void PipeSlopeMaths_KeepsStartFixedAcrossMultiLegRun()
        {
            Assert.Equal(-10.0, MepMath.ResolveSlopePermille(null, -1.0), 6);
            Assert.Equal(-20.0, MepMath.ResolveSlopePermille(-20.0, -1.0), 6);

            var pts = new[]
            {
                new Vec3Mm(0, 0, 2500),
                new Vec3Mm(4000, 0, 2500),     // 4m -> drop 40mm -> 2460
                new Vec3Mm(4000, 6000, 2500)   // +6m -> drop 60mm -> 2400
            };

            List<Vec3Mm> sloped = MepMath.ApplySlopeKeepingStartFixed(pts, slopePermille: -10.0);
            Assert.Equal(2500.0, sloped[0].Z, 4);
            Assert.Equal(2460.0, sloped[1].Z, 4);
            Assert.Equal(2400.0, sloped[2].Z, 4);
        }

        [Fact]
        public void OrthogonalRoutePlanner_RespectsOrderAndAvoidsObstacleWithClearance()
        {
            var start = new Vec3Mm(0, 0, 2500);
            var end = new Vec3Mm(5000, 4000, 3200);

            // Clear space: xy_first vs z_first
            Assert.True(MepMath.TryPlanOrthogonalRoute(start, end, "xy_first", 50, null, out var xyPlan, out _));
            Assert.Equal(3, xyPlan.LegCount);
            Assert.StartsWith("xy_first", xyPlan.Strategy);

            Assert.True(MepMath.TryPlanOrthogonalRoute(start, end, "z_first", 50, null, out var zPlan, out _));
            Assert.Equal(3, zPlan.LegCount);
            Assert.StartsWith("z_first", zPlan.Strategy);

            // Place an obstacle blocking the first xy_first candidate leg (0,0,2500)->(5000,0,2500)
            var blocker = new BboxMm(new Vec3Mm(2000, -100, 2400), new Vec3Mm(2500, 100, 2600));
            Assert.True(MepMath.TryPlanOrthogonalRoute(start, end, "xy_first", 50, new[] { blocker }, out var avoided, out string err), err);
            Assert.Equal("xy_first_y_x_z", avoided.Strategy);
            Assert.Equal(3, avoided.LegCount);

            // Giant obstacle engulfing both endpoints -> fails cleanly
            var engulf = new BboxMm(new Vec3Mm(-1000, -1000, 0), new Vec3Mm(10000, 10000, 5000));
            Assert.False(MepMath.TryPlanOrthogonalRoute(start, end, "xy_first", 50, new[] { engulf }, out _, out _));
        }

        [Fact]
        public void SupportSpacing_TableLookupAndExclusionZones()
        {
            // Default pipe & duct tables
            Assert.Equal(2400, MepMath.LookupSupportSpacingMm(50, isDuct: false));
            Assert.Equal(3600, MepMath.LookupSupportSpacingMm(100, isDuct: false));
            Assert.Equal(2400, MepMath.LookupSupportSpacingMm(500, isDuct: true));
            Assert.Equal(1800, MepMath.LookupSupportSpacingMm(1000, isDuct: true));

            // 10m pipe with 2000mm spacing, 500mm end exclusions, and a mid-run valve exclusion [4800..5200]
            var start = new Vec3Mm(0, 0, 2800);
            var end = new Vec3Mm(10000, 0, 2800);
            var exclusions = new[] { new IntervalMm(4800, 5200) };

            List<Vec3Mm> pts = MepMath.ComputeSupportPositions(start, end, spacingMm: 2000, endExclusionMm: 500, extraExclusions: exclusions);
            // Candidates: 1000, 3000, 5000 (excluded!), 7000, 9000 -> 4 supports
            Assert.Equal(4, pts.Count);
            Assert.Equal(1000, pts[0].X, 2);
            Assert.Equal(3000, pts[1].X, 2);
            Assert.Equal(7000, pts[2].X, 2);
            Assert.Equal(9000, pts[3].X, 2);

            // Very short pipe shorter than 2 * endExclusion -> 0 supports
            List<Vec3Mm> tooShort = MepMath.ComputeSupportPositions(new Vec3Mm(0, 0, 0), new Vec3Mm(500, 0, 0), 2000, 300);
            Assert.Empty(tooShort);
        }
    }
}
