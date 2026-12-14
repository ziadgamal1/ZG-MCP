using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class Z6aTests
    {
        private static readonly HashSet<string> ValidJsonSchemaTypes =
            new HashSet<string>(StringComparer.Ordinal) { "string", "integer", "number", "boolean", "array", "object" };

        [Fact]
        public void AllZ6aToolSchemas_AreValidWithExpectedPermissionsAndDryRunDefaults()
        {
            Assert.Equal(7, Z6aToolSchemas.All.Count);
            var readOnly = new HashSet<string> { "find_family_files", "list_loaded_families" };

            foreach (ToolSchemaSpec spec in Z6aToolSchemas.All)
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
                else if (spec.Name == "purge_unused_family_types")
                {
                    Assert.Equal(PermissionProfile.Full, spec.RequiredPermission);
                    Assert.True(props.ContainsKey("dry_run"));
                    Assert.True((bool)props["dry_run"]["default"]);
                }
                else
                {
                    Assert.Equal(PermissionProfile.Model, spec.RequiredPermission);
                    Assert.True(props.ContainsKey("dry_run"));
                    Assert.False((bool)props["dry_run"]["default"]);
                }
            }
        }

        [Fact]
        public void FamilyFileSearch_FiltersBackupsDepthAndFileBudget()
        {
            string root = Path.Combine(Path.GetTempPath(), "zg-mcp-fam-search-" + Guid.NewGuid().ToString("N"));
            try
            {
                string doorsDir = Path.Combine(root, "Doors");
                string pipesDir = Path.Combine(root, "MEP", "Pipe Fittings");
                string deepDir = Path.Combine(root, "L1", "L2", "L3", "L4");
                Directory.CreateDirectory(doorsDir);
                Directory.CreateDirectory(pipesDir);
                Directory.CreateDirectory(deepDir);

                File.WriteAllText(Path.Combine(doorsDir, "Single-Flush.rfa"), "dummy");
                File.WriteAllText(Path.Combine(doorsDir, "Single-Flush.0001.rfa"), "backup"); // ignored
                File.WriteAllText(Path.Combine(doorsDir, "Double-Glass.rfa"), "dummy");
                File.WriteAllText(Path.Combine(pipesDir, "Elbow-Welded.rfa"), "dummy");
                File.WriteAllText(Path.Combine(deepDir, "TooDeep.rfa"), "dummy");

                // Name + category filter, excluding Revit backups
                FamilySearchResult doorRes = FamilyLogic.SearchFamilyFiles(new[] { @"C:\", root }, nameContains: "Single", categoryGuess: "Doors");
                Assert.Single(doorRes.Matches);
                Assert.Equal("Single-Flush", doorRes.Matches[0].FamilyName);
                Assert.Single(doorRes.RootsSearched); // C:\ skipped as whole drive root

                // Depth limit skips L4 when maxDepth=2
                FamilySearchResult depthRes = FamilyLogic.SearchFamilyFiles(new[] { root }, maxDepth: 2);
                Assert.DoesNotContain(depthRes.Matches, m => m.FamilyName == "TooDeep");

                // File scan budget sets Partial=true
                FamilySearchResult budgetRes = FamilyLogic.SearchFamilyFiles(new[] { root }, maxFilesScanned: 2);
                Assert.True(budgetRes.Partial);
                Assert.NotNull(budgetRes.PartialReason);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Fact]
        public void PathValidation_EnforcesRfaExistsNoUrlAndUncAllowlist()
        {
            string root = Path.Combine(Path.GetTempPath(), "zg-mcp-fam-val-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string validRfa = Path.Combine(root, "Pump.rfa");
                File.WriteAllText(validRfa, "rfa");

                Assert.True(FamilyLogic.TryValidateFamilyPath(validRfa, null, out string norm, out string err, out _), err);
                Assert.Equal(validRfa, norm);

                // Reject URL
                Assert.False(FamilyLogic.TryValidateFamilyPath("https://example.com/Pump.rfa", null, out _, out _, out _));

                // Reject non-.rfa
                Assert.False(FamilyLogic.TryValidateFamilyPath(Path.Combine(root, "Model.rvt"), null, out _, out _, out _));

                // Reject relative path
                Assert.False(FamilyLogic.TryValidateFamilyPath("Pump.rfa", null, out _, out _, out _));

                // Reject missing file
                Assert.False(FamilyLogic.TryValidateFamilyPath(Path.Combine(root, "Missing.rfa"), null, out _, out _, out _));

                // Reject UNC when not in configured familyFolders
                Assert.False(FamilyLogic.TryValidateFamilyPath(@"\\fileserver\bim\Pump.rfa", null, out _, out string uncErr, out _, requireExists: false));
                Assert.Contains("UNC", uncErr);

                // Allow UNC when explicitly inside configured familyFolders
                Assert.True(FamilyLogic.TryValidateFamilyPath(@"\\fileserver\bim\MEP\Pump.rfa", new[] { @"\\fileserver\bim" }, out _, out string uncOkErr, out _, requireExists: false), uncOkErr);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Fact]
        public void OverwriteMapping_AndRevitVersionCheck()
        {
            Assert.True(FamilyLogic.TryParseOverwriteMode("none", out var m0, out _));
            Assert.Equal((false, false), FamilyLogic.MapOverwriteOptions(m0));

            Assert.True(FamilyLogic.TryParseOverwriteMode("types_only", out var m1, out _));
            Assert.Equal((true, false), FamilyLogic.MapOverwriteOptions(m1));

            Assert.True(FamilyLogic.TryParseOverwriteMode("types_and_parameters", out var m2, out _));
            Assert.Equal((true, true), FamilyLogic.MapOverwriteOptions(m2));

            Assert.False(FamilyLogic.TryParseOverwriteMode("force_all", out _, out _));

            Assert.True(FamilyLogic.IsFileNewerThanRevit("Autodesk Revit 2026", "2024", out int fy, out int ry));
            Assert.Equal(2026, fy);
            Assert.Equal(2024, ry);
            Assert.False(FamilyLogic.IsFileNewerThanRevit("2024", "2024", out _, out _));
            Assert.False(FamilyLogic.IsFileNewerThanRevit("2022", "2024", out _, out _));
        }

        [Fact]
        public void PlacementTypeValidation_EnforcesRequiredInputs()
        {
            // Hosted requires both hostId and pointMm
            Assert.False(FamilyLogic.ValidatePlacementInputs(FamilyPlacementKind.OneLevelBasedHosted, hasPoint: true, hasHost: false, hasLine: false, out _, out string err, out string fix));
            Assert.Contains("hostId", fix);
            Assert.True(FamilyLogic.ValidatePlacementInputs(FamilyPlacementKind.OneLevelBasedHosted, hasPoint: true, hasHost: true, hasLine: false, out string strat, out _, out _));
            Assert.Contains("host", strat);

            // Line-based requires start/end
            Assert.False(FamilyLogic.ValidatePlacementInputs(FamilyPlacementKind.CurveBased, hasPoint: true, hasHost: false, hasLine: false, out _, out _, out string lineFix));
            Assert.Contains("startMm", lineFix);
            Assert.True(FamilyLogic.ValidatePlacementInputs(FamilyPlacementKind.CurveBased, hasPoint: false, hasHost: false, hasLine: true, out _, out _, out _));

            // WorkPlaneBased switches strategy based on hostId
            Assert.True(FamilyLogic.ValidatePlacementInputs(FamilyPlacementKind.WorkPlaneBased, hasPoint: true, hasHost: true, hasLine: false, out string faceStrat, out _, out _));
            Assert.Contains("nearestFaceRef", faceStrat);
            Assert.True(FamilyLogic.ValidatePlacementInputs(FamilyPlacementKind.WorkPlaneBased, hasPoint: true, hasHost: false, hasLine: false, out string planeStrat, out _, out _));
            Assert.Contains("level", planeStrat);

            // Adaptive rejected clearly
            Assert.False(FamilyLogic.ValidatePlacementInputs(FamilyPlacementKind.Adaptive, hasPoint: true, hasHost: false, hasLine: false, out _, out _, out _));
        }

        [Fact]
        public void TypeCatalogParser_ParsesRevitTxtFormatWithSpecHeaders()
        {
            string txt =
                ",Width##LENGTH##MILLIMETERS,Height##LENGTH##MILLIMETERS,Fire Rating##OTHER##\r\n" +
                "\"0915 x 2134mm\",915,2134,\"60 min\"\r\n" +
                "1000 x 2100mm,1000,2100,90 min\r\n";

            Assert.True(FamilyLogic.TryParseTypeCatalog(txt, out FamilyTypeCatalog cat, out string err), err);
            Assert.Equal(3, cat.Columns.Count);
            Assert.Equal("Width", cat.Columns[0].Name);
            Assert.Equal("LENGTH", cat.Columns[0].Spec);
            Assert.Equal("MILLIMETERS", cat.Columns[0].Unit);
            Assert.Equal("Fire Rating", cat.Columns[2].Name);

            Assert.Equal(2, cat.TypeNames.Count);
            Assert.Equal("0915 x 2134mm", cat.TypeNames[0]);
            Assert.Equal("915", cat.Rows["0915 x 2134mm"]["Width"]);
            Assert.Equal("60 min", cat.Rows["0915 x 2134mm"]["Fire Rating"]);
            Assert.Equal("1000", cat.Rows["1000 x 2100mm"]["Width"]);
        }
    }
}
