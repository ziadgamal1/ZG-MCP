using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class Z4Tests
    {
        private static readonly HashSet<string> ValidJsonSchemaTypes =
            new HashSet<string>(StringComparer.Ordinal) { "string", "integer", "number", "boolean", "array", "object" };

        [Fact]
        public void AllZ4ToolSchemas_AreValidWithExpectedPermissions()
        {
            Assert.Equal(11, Z4ToolSchemas.All.Count);
            var readOnly = new HashSet<string> { "list_sheets", "export_schedule_csv" };

            foreach (ToolSchemaSpec spec in Z4ToolSchemas.All)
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
                    Assert.Equal(PermissionProfile.Document, spec.RequiredPermission);
                    Assert.True(props.ContainsKey("dry_run"), $"Doc write tool '{spec.Name}' must expose dry_run.");
                    Assert.Equal("boolean", (string)props["dry_run"]["type"]);
                }
            }
        }

        [Theory]
        [InlineData("PRJ1", "ZGM", "ZZ", "01", "DR", "M", "0001", "S0", "P01.01", "PRJ1-ZGM-ZZ-01-DR-M-0001_S0_P01.01")]
        [InlineData("PRJ1", "ZGM", "01", "GF", "M3", "A", "0012", "S2", "P01", "PRJ1-ZGM-01-GF-M3-A-0012_S2_P01")]
        [InlineData("PRJ1", "ZGM", "ZZ", "RF", "DR", "S", "0100", "A1", "C01", "PRJ1-ZGM-ZZ-RF-DR-S-0100_A1_C01")]
        [InlineData("PRJ1", "ZGM", "XX", "XX", "SH", "Z", "0005", "CR", "C02", "PRJ1-ZGM-XX-XX-SH-Z-0005_CR_C02")]
        [InlineData("prj1", "zgm", "zz", "b1", "dr", "p", "0009", null, null, "PRJ1-ZGM-ZZ-B1-DR-P-0009")]
        public void Iso19650Naming_ValidInputsProduceExpectedNames(
            string proj, string orig, string vol, string lvl, string type, string role, string num, string status, string rev, string expected)
        {
            var input = new Iso19650NamingInput
            {
                Project = proj,
                Originator = orig,
                Volume = vol,
                Level = lvl,
                Type = type,
                Role = role,
                Number = num,
                Status = status,
                Revision = rev
            };

            Assert.True(DocumentationMath.TryBuildIso19650FileName(input, out string fileName, out string err, out _), err);
            Assert.Equal(expected, fileName);
        }

        [Fact]
        public void Iso19650Naming_RejectsInvalidFieldsAndStatusRevisionMismatches()
        {
            Iso19650NamingInput BaseValid() => new Iso19650NamingInput
            {
                Project = "PRJ1",
                Originator = "ZGM",
                Volume = "ZZ",
                Level = "01",
                Type = "DR",
                Role = "M",
                Number = "0001",
                Status = "S2",
                Revision = "P01"
            };

            // Invalid role code 'J' (not in ISO 19650-2 UK NA)
            var badRole = BaseValid();
            badRole.Role = "J";
            Assert.False(DocumentationMath.TryBuildIso19650FileName(badRole, out _, out _, out string roleFix));
            Assert.Contains("A, B, C", roleFix);

            // Invalid type code
            var badType = BaseValid();
            badType.Type = "ZZ";
            Assert.False(DocumentationMath.TryBuildIso19650FileName(badType, out _, out _, out string typeFix));
            Assert.Contains("DR", typeFix);

            // Invalid level
            var badLevel = BaseValid();
            badLevel.Level = "LEVEL1";
            Assert.False(DocumentationMath.TryBuildIso19650FileName(badLevel, out _, out _, out _));

            // Invalid status
            var badStatus = BaseValid();
            badStatus.Status = "S9";
            Assert.False(DocumentationMath.TryBuildIso19650FileName(badStatus, out _, out _, out _));

            // WIP S0 requires P01.01, not C01
            var badWipRev = BaseValid();
            badWipRev.Status = "S0";
            badWipRev.Revision = "C01";
            Assert.False(DocumentationMath.TryBuildIso19650FileName(badWipRev, out _, out _, out _));

            // Published A1 requires C01, not P01
            var badPubRev = BaseValid();
            badPubRev.Status = "A1";
            badPubRev.Revision = "P01";
            Assert.False(DocumentationMath.TryBuildIso19650FileName(badPubRev, out _, out _, out _));
        }

        [Fact]
        public void Iso19650StandardsLoader_LoadsValidEmbeddedStandardJson()
        {
            string json = Iso19650StandardsLoader.LoadJson();
            var obj = JObject.Parse(json);

            Assert.Equal("ISO 19650-2 (UK National Annex)", (string)obj["standard"]);
            Assert.Contains("NOT internal Revit view names", (string)obj["scope_note"]);
            Assert.NotNull(obj["fields"]["role"]["allowed"]);
            Assert.NotNull(obj["cde_states"]["WIP"]);
        }

        [Fact]
        public void SheetAutoLayout_PacksRowsInsideUsableAreaWithoutOverlap()
        {
            var usable = new Rect2Mm(25, 25, 700, 560); // 675 x 535 mm
            var sizes = new List<(double, double)>
            {
                (300, 220),
                (300, 220),
                (300, 220),
                (300, 220)
            };

            List<SheetViewportPlacementMm> placed = DocumentationMath.PackViewportsInUsableArea(usable, sizes, gapMm: 20);
            Assert.Equal(4, placed.Count);
            Assert.All(placed, p => Assert.True(p.FitsInsideSheet));

            // Row 1 has indices 0 and 1 (same Y), Row 2 has indices 2 and 3 (lower Y)
            Assert.Equal(placed[0].CenterYMm, placed[1].CenterYMm);
            Assert.True(placed[2].CenterYMm < placed[0].CenterYMm);

            // Verify zero pairwise overlap
            var rects = new List<Rect2Mm>();
            for (int i = 0; i < placed.Count; i++)
                rects.Add(Rect2Mm.FromCenter(placed[i].CenterXMm, placed[i].CenterYMm, sizes[i].Item1, sizes[i].Item2));

            for (int i = 0; i < rects.Count; i++)
            {
                for (int j = i + 1; j < rects.Count; j++)
                    Assert.False(rects[i].Overlaps(rects[j]), $"Viewports {i} and {j} overlapped.");
            }
        }

        [Fact]
        public void TagOverlapNudging_ResolvesIdenticalAnchorsWithZeroOverlaps()
        {
            var placed = new List<Rect2Mm>();
            for (int i = 0; i < 6; i++)
            {
                Rect2Mm box = DocumentationMath.FindNonOverlappingTagBox(1000, 1000, widthMm: 200, heightMm: 60, existingBoxes: placed, paddingMm: 10);
                foreach (Rect2Mm prev in placed)
                {
                    Assert.False(box.Overlaps(prev, pad: 1.0), $"Tag {i} overlapped a previously placed tag.");
                }
                placed.Add(box);
            }
            Assert.Equal(6, placed.Count);
        }

        [Theory]
        [InlineData("equals", ScheduleFilterOp.Equals)]
        [InlineData("=", ScheduleFilterOp.Equals)]
        [InlineData("not_equals", ScheduleFilterOp.NotEquals)]
        [InlineData(">=", ScheduleFilterOp.GreaterOrEqual)]
        [InlineData("contains", ScheduleFilterOp.Contains)]
        [InlineData("has_value", ScheduleFilterOp.HasValue)]
        [InlineData("has_no_value", ScheduleFilterOp.HasNoValue)]
        public void ScheduleFilterParser_RecognizesValidOperators(string raw, ScheduleFilterOp expected)
        {
            Assert.True(DocumentationMath.TryParseScheduleFilterOp(raw, out ScheduleFilterOp parsed, out string err), err);
            Assert.Equal(expected, parsed);
        }

        [Fact]
        public void ScheduleFilterParser_RejectsUnknownOperator()
        {
            Assert.False(DocumentationMath.TryParseScheduleFilterOp("fuzzy_match", out _, out string err));
            Assert.Contains("Invalid schedule filter operator", err);
        }
    }
}
