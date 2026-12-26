using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class Z7aTests
    {
        // =====================================================================
        // 1. Failure result building & source guards
        // =====================================================================

        [Fact]
        public void FailureResultBuilder_ReturnsRevitFailureWithMessagesIdsAndUnchangedFix()
        {
            var errors = new[]
            {
                new CapturedFailure(isError: true, message: "The duct has been modified to be in the opposite direction.", elementIds: new long[] { 101, 102 }),
                new CapturedFailure(isError: true, message: "Cannot keep elements joined.", elementIds: new long[] { 1, 2, 3, 4, 5, 6, 7, 8 })
            };

            ToolResult res = RevitFailureHelper.BuildCommitFailureResult(
                "ZG: connect 101 and 102",
                "RolledBack",
                errors,
                new[] { "Minor overlap warning" });

            Assert.False(res.IsOk);
            Assert.Equal("REVIT_FAILURE", res.Code);
            Assert.Contains("opposite direction", res.Message);
            Assert.Contains("101, 102", res.Message);
            Assert.Contains("Cannot keep elements joined", res.Message);
            Assert.Contains("+2 more", res.Message);
            Assert.Contains("nothing was changed", res.Fix, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void FailureResultBuilder_FallsBackToTransactionFailedWhenNoErrorCaptured()
        {
            ToolResult res = RevitFailureHelper.BuildCommitFailureResult(
                "ZG: test tx",
                "RolledBack",
                Array.Empty<CapturedFailure>(),
                new[] { "Some warning" });

            Assert.False(res.IsOk);
            Assert.Equal("TRANSACTION_FAILED", res.Code);
            Assert.Contains("ZG: test tx", res.Message);
            Assert.Contains("Some warning", res.Message);
        }

        [Fact]
        public void FormatDialogWarning_IncludesDialogIdAndText()
        {
            string w1 = RevitFailureHelper.FormatDialogWarning("TaskDialog_Unresolved_Refs", "Some links could not be found.");
            Assert.Contains("TaskDialog_Unresolved_Refs", w1);
            Assert.Contains("Some links could not be found.", w1);

            string w2 = RevitFailureHelper.FormatDialogWarning("Dialog_Empty", "");
            Assert.Contains("Dialog_Empty", w2);
        }

        [Fact]
        public void SourceGuard_OnlyRevitTransactionHelperCreatesRawTransactions()
        {
            string revitSrcDir = FindRevitSourceDir();
            var rx = new Regex(@"\bnew\s+(?:global::)?(?:[A-Za-z_][A-Za-z0-9_]*\.)*Transaction\s*\(", RegexOptions.Compiled);
            var violations = new List<string>();
            int helperMatches = 0;

            foreach (string file in Directory.GetFiles(revitSrcDir, "*.cs", SearchOption.AllDirectories))
            {
                string content = File.ReadAllText(file);
                MatchCollection matches = rx.Matches(content);
                if (matches.Count == 0) continue;

                string fileName = Path.GetFileName(file);
                if (string.Equals(fileName, "RevitTransactionHelper.cs", StringComparison.OrdinalIgnoreCase))
                    helperMatches += matches.Count;
                else
                    violations.Add($"{Path.GetRelativePath(revitSrcDir, file)} ({matches.Count} match(es))");
            }

            Assert.Equal(1, helperMatches);
            Assert.Empty(violations);
        }

        [Fact]
        public void SourceGuard_NoReferenceEqualsOnRevitObjectsInRevitProject()
        {
            string revitSrcDir = FindRevitSourceDir();
            var rx = new Regex(@"\bReferenceEquals\s*\(", RegexOptions.Compiled);
            var violations = new List<string>();

            foreach (string file in Directory.GetFiles(revitSrcDir, "*.cs", SearchOption.AllDirectories))
            {
                string content = File.ReadAllText(file);
                if (rx.IsMatch(content))
                    violations.Add(Path.GetRelativePath(revitSrcDir, file));
            }

            Assert.Empty(violations);
        }

        // =====================================================================
        // 2. Atomic WorkItemStateMachine & OperationTracker
        // =====================================================================

        [Fact]
        public void WorkItemStateMachine_ValidAndInvalidTransitions()
        {
            var sm1 = new WorkItemStateMachine();
            Assert.Equal(WorkItemState.Queued, sm1.State);
            Assert.False(sm1.TryComplete());
            Assert.True(sm1.TryStart());
            Assert.Equal(WorkItemState.Running, sm1.State);
            Assert.False(sm1.TryStart());
            Assert.False(sm1.TryCancel());
            Assert.True(sm1.TryComplete());
            Assert.Equal(WorkItemState.Done, sm1.State);
            Assert.False(sm1.TryComplete());
            Assert.False(sm1.TryCancel());

            var sm2 = new WorkItemStateMachine();
            Assert.True(sm2.TryCancel());
            Assert.Equal(WorkItemState.Cancelled, sm2.State);
            Assert.False(sm2.TryCancel());
            Assert.False(sm2.TryStart());
            Assert.False(sm2.TryComplete());
        }

        [Fact]
        public async Task WorkItemStateMachine_RaceBetweenStartAndCancelHasExactlyOneWinner()
        {
            int startWins = 0;
            int cancelWins = 0;

            for (int i = 0; i < 400; i++)
            {
                var sm = new WorkItemStateMachine();
                using (var gate = new ManualResetEventSlim(false))
                {
                    bool started = false;
                    bool cancelled = false;

                    Task t1 = Task.Run(() =>
                    {
                        gate.Wait();
                        started = sm.TryStart();
                    });
                    Task t2 = Task.Run(() =>
                    {
                        gate.Wait();
                        cancelled = sm.TryCancel();
                    });

                    gate.Set();
                    await Task.WhenAll(t1, t2);

                    Assert.True(started ^ cancelled, $"Iteration {i}: expected exactly one winner (started={started}, cancelled={cancelled}).");
                    if (started)
                    {
                        startWins++;
                        Assert.Equal(WorkItemState.Running, sm.State);
                        Assert.True(sm.TryComplete());
                        Assert.Equal(WorkItemState.Done, sm.State);
                    }
                    else
                    {
                        cancelWins++;
                        Assert.Equal(WorkItemState.Cancelled, sm.State);
                    }
                }
            }

            Assert.Equal(400, startWins + cancelWins);
        }

        [Fact]
        public void OperationTracker_TracksRunningDoneNotFoundAndCapsAt20Completed()
        {
            var tracker = new OperationTracker(maxCompleted: 20);

            // Empty id
            ToolResult bad = tracker.BuildGetOperationResult(" ");
            Assert.False(bad.IsOk);
            Assert.Equal("INVALID_PARAMS", bad.Code);

            // Unknown id
            ToolResult missing = tracker.BuildGetOperationResult("nonexistent");
            Assert.True(missing.IsOk);
            Assert.Equal("not_found", (string)missing.Data["status"]);

            // Running -> Done (Ok)
            string op1 = tracker.RegisterRunning("op-1");
            ToolResult runningRes = tracker.BuildGetOperationResult(op1);
            Assert.True(runningRes.IsOk);
            Assert.Equal("running", (string)runningRes.Data["status"]);
            Assert.Equal("op-1", (string)runningRes.Data["operationId"]);

            tracker.Complete(op1, ToolResult.Ok("Late ok", new JObject { ["count"] = 3 }, new[] { "w1" }));
            ToolResult doneRes = tracker.BuildGetOperationResult(op1);
            Assert.True(doneRes.IsOk);
            Assert.Equal("done", (string)doneRes.Data["status"]);
            Assert.True((bool)doneRes.Data["result"]["ok"]);
            Assert.Equal("Late ok", (string)doneRes.Data["result"]["summary"]);
            Assert.Equal(3, (int)doneRes.Data["result"]["data"]["count"]);

            // Running op is never evicted when >20 other ops complete
            string stillRunning = tracker.RegisterRunning("op-still-running");
            for (int i = 2; i <= 25; i++)
            {
                string id = tracker.RegisterRunning($"op-{i}");
                tracker.Complete(id, ToolResult.Ok($"Done {i}"));
            }

            // Oldest 5 completed (op-1 .. op-5) evicted; op-6 .. op-25 retained
            for (int i = 1; i <= 5; i++)
            {
                ToolResult evicted = tracker.BuildGetOperationResult($"op-{i}");
                Assert.Equal("not_found", (string)evicted.Data["status"]);
            }
            for (int i = 6; i <= 25; i++)
            {
                ToolResult kept = tracker.BuildGetOperationResult($"op-{i}");
                Assert.Equal("done", (string)kept.Data["status"]);
            }

            ToolResult stillRunningRes = tracker.BuildGetOperationResult(stillRunning);
            Assert.Equal("running", (string)stillRunningRes.Data["status"]);
        }

        [Fact]
        public void TimeoutErrorBuilders_DistinguishQueuedVsStillRunning()
        {
            ToolResult queuedTimeout = OperationTracker.BuildQueuedTimeoutError(60);
            Assert.False(queuedTimeout.IsOk);
            Assert.Equal("REVIT_BUSY", queuedTimeout.Code);
            Assert.Contains("nothing was executed", queuedTimeout.Message + " " + queuedTimeout.Fix, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("safe to retry", queuedTimeout.Fix, StringComparison.OrdinalIgnoreCase);

            ToolResult runningTimeout = OperationTracker.BuildStillRunningError("abc123def456", 60);
            Assert.False(runningTimeout.IsOk);
            Assert.Equal("STILL_RUNNING", runningTimeout.Code);
            Assert.Contains("do NOT retry", runningTimeout.Message + " " + runningTimeout.Fix);
            Assert.Contains("abc123def456", runningTimeout.Message);
            Assert.Contains("get_operation", runningTimeout.Fix);
            JObject payload = runningTimeout.ToPayloadObject();
            Assert.Equal("abc123def456", (string)payload["data"]["operationId"]);
        }

        // =====================================================================
        // 4. Duct and pipe type selection & NO_FITTING suggestions
        // =====================================================================

        [Fact]
        public void MepTypeSelector_PrefersElbowCapableOfMatchingShapeWhenRouteHasBend()
        {
            var candidates = new[]
            {
                new MepTypeCandidate(1, "Rectangular Duct: Default", "Default", MepShapeKind.Rectangular, hasValidElbowRule: false),
                new MepTypeCandidate(2, "Round Duct: Tees", "Tees", MepShapeKind.Round, hasValidElbowRule: true),
                new MepTypeCandidate(3, "Rectangular Duct: Radius Elbows / Tees", "Radius Elbows / Tees", MepShapeKind.Rectangular, hasValidElbowRule: true),
                new MepTypeCandidate(4, "Rectangular Duct: Mitered Elbows / Taps", "Mitered Elbows / Taps", MepShapeKind.Rectangular, hasValidElbowRule: true)
            };

            // Bend + rectangular -> skips Default, chooses Radius Elbows / Tees
            MepTypeCandidate pickedRect = MepRoutingSelection.SelectAutoType(candidates, MepShapeKind.Rectangular, routeHasBend: true);
            Assert.NotNull(pickedRect);
            Assert.Equal(3, pickedRect.Id);

            // Bend + round -> chooses Round Duct: Tees
            MepTypeCandidate pickedRound = MepRoutingSelection.SelectAutoType(candidates, MepShapeKind.Round, routeHasBend: true);
            Assert.NotNull(pickedRound);
            Assert.Equal(2, pickedRound.Id);

            // Straight (no bend) + rectangular -> keeps first matching type (Default)
            MepTypeCandidate pickedStraight = MepRoutingSelection.SelectAutoType(candidates, MepShapeKind.Rectangular, routeHasBend: false);
            Assert.NotNull(pickedStraight);
            Assert.Equal(1, pickedStraight.Id);

            // Bend when no candidate of that shape has an elbow -> keeps first of that shape
            var noElbows = new[]
            {
                new MepTypeCandidate(10, "Rectangular Duct: Default", "Default", MepShapeKind.Rectangular, hasValidElbowRule: false),
                new MepTypeCandidate(11, "Rectangular Duct: Plain", "Plain", MepShapeKind.Rectangular, hasValidElbowRule: false)
            };
            MepTypeCandidate fallback = MepRoutingSelection.SelectAutoType(noElbows, MepShapeKind.Rectangular, routeHasBend: true);
            Assert.Equal(10, fallback.Id);
        }

        [Fact]
        public void MepTypeSelector_NoFittingSuggestionsCapAt5OfSameShape()
        {
            var candidates = new List<MepTypeCandidate>
            {
                new MepTypeCandidate(1, "Rectangular Duct: Default", "Default", MepShapeKind.Rectangular, false),
                new MepTypeCandidate(2, "Round Duct: Tees", "Tees", MepShapeKind.Round, true),
                new MepTypeCandidate(3, "Rectangular Duct: Elbow 1", "Elbow 1", MepShapeKind.Rectangular, true),
                new MepTypeCandidate(4, "Rectangular Duct: Elbow 2", "Elbow 2", MepShapeKind.Rectangular, true),
                new MepTypeCandidate(5, "Rectangular Duct: Elbow 3", "Elbow 3", MepShapeKind.Rectangular, true),
                new MepTypeCandidate(6, "Rectangular Duct: Elbow 4", "Elbow 4", MepShapeKind.Rectangular, true),
                new MepTypeCandidate(7, "Rectangular Duct: Elbow 5", "Elbow 5", MepShapeKind.Rectangular, true),
                new MepTypeCandidate(8, "Rectangular Duct: Elbow 6", "Elbow 6", MepShapeKind.Rectangular, true)
            };

            List<string> suggestions = MepRoutingSelection.GetElbowCapableTypeNames(candidates, MepShapeKind.Rectangular, maxCount: 5);
            Assert.Equal(5, suggestions.Count);
            Assert.DoesNotContain("Round Duct: Tees", suggestions);
            Assert.DoesNotContain("Rectangular Duct: Default", suggestions);
            Assert.Equal("Rectangular Duct: Elbow 1", suggestions[0]);
            Assert.Equal("Rectangular Duct: Elbow 5", suggestions[4]);
        }

        // =====================================================================
        // 5. route_between axis snapping (0, 0.5, 1, 5, 24, 25, 26 mm on X/Y/Z)
        // =====================================================================

        [Theory]
        [InlineData("X", 0.0, true)]
        [InlineData("X", 0.5, true)]
        [InlineData("X", 1.0, true)]
        [InlineData("X", 5.0, true)]
        [InlineData("X", 24.0, true)]
        [InlineData("X", 25.0, false)]
        [InlineData("X", 26.0, false)]
        [InlineData("Y", 0.0, true)]
        [InlineData("Y", 0.5, true)]
        [InlineData("Y", 1.0, true)]
        [InlineData("Y", 5.0, true)]
        [InlineData("Y", 24.0, true)]
        [InlineData("Y", 25.0, false)]
        [InlineData("Y", 26.0, false)]
        [InlineData("Z", 0.0, true)]
        [InlineData("Z", 0.5, true)]
        [InlineData("Z", 1.0, true)]
        [InlineData("Z", 5.0, true)]
        [InlineData("Z", 24.0, true)]
        [InlineData("Z", 25.0, false)]
        [InlineData("Z", 26.0, false)]
        public void OrthogonalRoutePlanner_SnapsOffsetsUnder25MmOnEachAxis(string smallAxis, double offsetMm, bool expectSnapped)
        {
            var start = new Vec3Mm(0, 0, 2800);
            Vec3Mm end;
            switch (smallAxis)
            {
                case "X":
                    end = new Vec3Mm(offsetMm, 2000, 2800);
                    break;
                case "Y":
                    end = new Vec3Mm(2000, offsetMm, 2800);
                    break;
                default:
                    end = new Vec3Mm(2000, 0, 2800 + offsetMm);
                    break;
            }

            Assert.True(MepMath.TryPlanOrthogonalRoute(start, end, "xy_first", 50, null, out OrthogonalRoutePlan plan, out string err), err);

            if (expectSnapped)
            {
                Assert.Equal(1, plan.LegCount);
                Assert.Equal(offsetMm, plan.EndGapMm, 3);
                Assert.Equal(0.0, plan.StartGapMm, 3);
            }
            else
            {
                Assert.Equal(2, plan.LegCount);
                Assert.Equal(0.0, plan.EndGapMm, 3);
            }

            // No leg may ever be shorter than 25 mm
            for (int i = 0; i < plan.PointsMm.Count - 1; i++)
            {
                Vec3Mm a = plan.PointsMm[i];
                Vec3Mm b = plan.PointsMm[i + 1];
                double len = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2) + Math.Pow(b.Z - a.Z, 2));
                Assert.True(len >= 25.0 - 1e-6, $"Leg {i} length {len} mm < 25 mm.");
            }
        }

        [Fact]
        public void OrthogonalRoutePlanner_RejectsWhenAllAxesUnder25MmOrShorterThanMinElbowLeg()
        {
            // All three axes < 25 mm -> clear error, not obstacle collision
            Assert.False(MepMath.TryPlanOrthogonalRoute(
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(10, 5, 2824),
                "xy_first",
                50,
                null,
                out _,
                out string tooCloseErr));
            Assert.Contains("25 mm", tooCloseErr);
            Assert.DoesNotContain("collide", tooCloseErr, StringComparison.OrdinalIgnoreCase);

            // Multi-leg route with a 40 mm leg when elbow requires >= 100 mm -> clear error
            Assert.False(MepMath.TryPlanOrthogonalRoute(
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(2000, 40, 2800),
                "xy_first",
                50,
                null,
                out _,
                out string shortElbowErr,
                minElbowLegMm: 100.0));
            Assert.Contains("elbow", shortElbowErr, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("collide", shortElbowErr, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void RouteBetweenSchema_ExposesDuctTypeAndPipeType()
        {
            var props = Z3ToolSchemas.RouteBetween.InputSchema["properties"] as JObject;
            Assert.NotNull(props);
            Assert.Equal("string", (string)props["ductType"]?["type"]);
            Assert.Equal("string", (string)props["pipeType"]?["type"]);
        }

        // =====================================================================
        // 5b. Imperial & metric size parsing
        // =====================================================================

        [Theory]
        [InlineData("12\"x10\"", MepShapeKind.Rectangular, 0, 304.8, 254.0)]
        [InlineData("12\" x 10\"", MepShapeKind.Rectangular, 0, 304.8, 254.0)]
        [InlineData("12x10in", MepShapeKind.Rectangular, 0, 304.8, 254.0)]
        [InlineData("12 x 10 in", MepShapeKind.Rectangular, 0, 304.8, 254.0)]
        [InlineData("6\"", MepShapeKind.Round, 152.4, 0, 0)]
        [InlineData("6in", MepShapeKind.Round, 152.4, 0, 0)]
        [InlineData("1/2\"", MepShapeKind.Round, 12.7, 0, 0)]
        [InlineData("1 1/2\"", MepShapeKind.Round, 38.1, 0, 0)]
        [InlineData("3/4\"", MepShapeKind.Round, 19.05, 0, 0)]
        [InlineData("2 1/2 in", MepShapeKind.Round, 63.5, 0, 0)]
        [InlineData("100", MepShapeKind.Round, 100.0, 0, 0)]
        [InlineData("300x200", MepShapeKind.Rectangular, 0, 300.0, 200.0)]
        public void SizeParsing_SupportsImperialInchesAndPreservesMetricBareNumbers(
            string raw, MepShapeKind expectedShape, double dia, double w, double h)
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
        [InlineData("300x10\"")]
        [InlineData("12\"x200")]
        [InlineData("300mmx10\"")]
        [InlineData("12\"x200mm")]
        [InlineData("300mmx10in")]
        [InlineData("12inx200mm")]
        [InlineData("DN6\"")]
        [InlineData("1/0\"")]
        [InlineData("0\"")]
        [InlineData("-2\"")]
        public void SizeParsing_RejectsMixedUnitsAndInvalidImperialValues(string raw)
        {
            Assert.False(MepMath.TryParseSize(raw, out _, out string err), $"Expected '{raw}' to be rejected.");
            Assert.False(string.IsNullOrWhiteSpace(err));
        }

        private static string FindRevitSourceDir()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                string candidate = Path.Combine(dir, "src", "ZG.Mcp.Revit");
                if (Directory.Exists(candidate))
                    return candidate;
                dir = Path.GetDirectoryName(dir);
            }
            throw new DirectoryNotFoundException("Could not locate src/ZG.Mcp.Revit from " + AppContext.BaseDirectory);
        }
    }
}
