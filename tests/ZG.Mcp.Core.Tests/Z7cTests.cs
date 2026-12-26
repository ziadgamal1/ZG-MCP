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
    /// <summary>
    /// Regression tests for every Z7c fix (items 1-9, WorkQueueDispatcher, and qualified Transaction source guard).
    /// </summary>
    public class Z7cTests
    {
        // =====================================================================
        // Fix 1: get_operation must never lose the outcome (review #1, #8)
        // =====================================================================

        [Fact]
        public void Fix1_GetOperation_LargeErrorPreservesOutcomeAndShortensInnerDetail()
        {
            var tracker = new OperationTracker();
            string opId = tracker.RegisterRunning("op-big-err");

            string bigMessage = "REVIT_ERR_PREFIX: " + new string('M', 20000);
            string bigFix = "FIX_PREFIX: " + new string('F', 10000);
            tracker.Complete(opId, ToolResult.Error("REVIT_FAILURE", bigMessage, bigFix));

            ToolResult poll = tracker.BuildGetOperationResult(opId);
            JObject mcp = poll.ToMcpCallResult(ResultSizer.DefaultMaxBytes);
            var payload = (JObject)mcp["structuredContent"];

            Assert.True(ResultSizer.GetUtf8ByteCount(payload) <= ResultSizer.DefaultMaxBytes);
            Assert.True((bool)payload["ok"]);

            var data = payload["data"] as JObject;
            Assert.NotNull(data);
            Assert.Equal("done", (string)data["status"]);
            Assert.Equal("op-big-err", (string)data["operationId"]);

            var inner = data["result"] as JObject;
            Assert.NotNull(inner);
            Assert.False((bool)inner["ok"]);
            Assert.Equal("REVIT_FAILURE", (string)inner["code"]);
            Assert.StartsWith("REVIT_ERR_PREFIX:", (string)inner["message"]);
            Assert.StartsWith("FIX_PREFIX:", (string)inner["fix"]);
            Assert.True((bool?)inner["truncated"] == true);
            Assert.Contains("truncated", (string)inner["message"], StringComparison.OrdinalIgnoreCase);

            var warnings = payload["warnings"] as JArray;
            Assert.NotNull(warnings);
            Assert.Contains(warnings.Select(w => (string)w), w => w.IndexOf("truncat", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        [Fact]
        public void Fix1_GetOperation_LargeOkResultPreservesEnvelopeAndMarksInnerDataTruncated()
        {
            var tracker = new OperationTracker();
            string opId = tracker.RegisterRunning("op-big-ok");

            var bigObj = new JObject { ["blob"] = new string('X', 25000) };
            tracker.Complete(opId, ToolResult.Ok("SUMMARY_PREFIX: done", bigObj));

            ToolResult poll = tracker.BuildGetOperationResult(opId);
            JObject mcp = poll.ToMcpCallResult(ResultSizer.DefaultMaxBytes);
            var payload = (JObject)mcp["structuredContent"];

            Assert.True(ResultSizer.GetUtf8ByteCount(payload) <= ResultSizer.DefaultMaxBytes);
            Assert.Equal("done", (string)payload["data"]["status"]);
            Assert.Equal("op-big-ok", (string)payload["data"]["operationId"]);
            Assert.True((bool)payload["data"]["result"]["ok"]);
            Assert.StartsWith("SUMMARY_PREFIX:", (string)payload["data"]["result"]["summary"]);
            Assert.True((bool)payload["data"]["result"]["truncated"]);
            Assert.True((bool)payload["data"]["result"]["data"]["truncated"]);
        }

        [Fact]
        public void Fix1_GetOperation_LateViewCaptureReturnsRealImageBlock()
        {
            var tracker = new OperationTracker();
            string opId = tracker.RegisterRunning("op-img-1");

            string fakePngBase64 = Convert.ToBase64String(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4 });
            ToolResult captureRes = ToolResult.OkWithImage(
                "Captured view",
                new JObject { ["viewId"] = 42, ["viewName"] = "Level 1" },
                fakePngBase64,
                "image/png");

            tracker.Complete(opId, captureRes);

            ToolResult poll = tracker.BuildGetOperationResult(opId);
            JObject mcp = poll.ToMcpCallResult();
            var content = (JArray)mcp["content"];

            Assert.Equal(2, content.Count);
            Assert.Equal("text", (string)content[0]["type"]);
            Assert.Equal("image", (string)content[1]["type"]);
            Assert.Equal(fakePngBase64, (string)content[1]["data"]);
            Assert.Equal("image/png", (string)content[1]["mimeType"]);
        }

        // =====================================================================
        // Fix 2: Shape — never silently cross duct shapes; oval looks for oval
        // =====================================================================

        [Fact]
        public void Fix2_SelectAutoType_NeverFallsBackAcrossShapesAndBuildsInformativeError()
        {
            var roundOnly = new[]
            {
                new MepTypeCandidate(1, "Round Duct: Tees", "Tees", MepShapeKind.Round, hasValidElbowRule: true),
                new MepTypeCandidate(2, "Round Duct: Taps", "Taps", MepShapeKind.Round, hasValidElbowRule: true)
            };

            Assert.Null(MepRoutingSelection.SelectAutoType(roundOnly, MepShapeKind.Rectangular, routeHasBend: true));
            Assert.Null(MepRoutingSelection.SelectAutoType(roundOnly, MepShapeKind.Oval, routeHasBend: false));

            ToolResult err = MepRoutingSelection.BuildMissingShapeError(MepShapeKind.Rectangular, roundOnly, "Model.rvt");
            Assert.False(err.IsOk);
            Assert.Equal("TYPE_NOT_FOUND", err.Code);
            Assert.Contains("Rectangular", err.Message);
            Assert.Contains("Round", err.Message);
            Assert.Contains("Round Duct: Tees", err.Message);
        }

        [Fact]
        public void Fix2_SelectAutoType_OvalConnectorSelectsOvalTypeEvenWhenRectExists()
        {
            var mixed = new[]
            {
                new MepTypeCandidate(1, "Rectangular Duct: Radius Elbows", "Radius Elbows", MepShapeKind.Rectangular, hasValidElbowRule: true),
                new MepTypeCandidate(2, "Oval Duct: Default", "Default", MepShapeKind.Oval, hasValidElbowRule: false),
                new MepTypeCandidate(3, "Oval Duct: Mitered Elbows", "Mitered Elbows", MepShapeKind.Oval, hasValidElbowRule: true)
            };

            MepTypeCandidate picked = MepRoutingSelection.SelectAutoType(mixed, MepShapeKind.Oval, routeHasBend: true);
            Assert.NotNull(picked);
            Assert.Equal(3, picked.Id);
            Assert.Equal(MepShapeKind.Oval, picked.Shape);
        }

        // =====================================================================
        // Fix 3: Sizes fit the domain & fractions / overflow (review #3, #9)
        // =====================================================================

        [Fact]
        public void Fix3_ValidateRouteDomainArgs_RejectsRectangularSizeOnPipeAndConduit()
        {
            Assert.True(MepMath.TryParseSize("12x10in", out MepSizeSpec rect, out _));

            ToolResult pipeErr = MepRoutingSelection.ValidateRouteDomainArgs(MepRouteDomain.Piping, null, null, rect);
            Assert.NotNull(pipeErr);
            Assert.Equal("INVALID_PARAMS", pipeErr.Code);

            ToolResult conduitErr = MepRoutingSelection.ValidateRouteDomainArgs(MepRouteDomain.Conduit, null, null, rect);
            Assert.NotNull(conduitErr);
            Assert.Equal("INVALID_PARAMS", conduitErr.Code);

            Assert.Null(MepRoutingSelection.ValidateRouteDomainArgs(MepRouteDomain.Hvac, null, null, rect));
            Assert.Null(MepRoutingSelection.ValidateRouteDomainArgs(MepRouteDomain.CableTray, null, null, rect));
        }

        [Fact]
        public void Fix3_ValidateSizeAgainstProfile_RejectsCrossProfileMismatchAndAllowsOval2D()
        {
            Assert.True(MepMath.TryParseSize("300x200", out MepSizeSpec rect, out _));
            Assert.True(MepMath.TryParseSize("200", out MepSizeSpec round, out _));

            ToolResult rectOnRound = MepRoutingSelection.ValidateSizeAgainstProfile(rect, MepShapeKind.Round, "Round Duct: Tees");
            Assert.NotNull(rectOnRound);
            Assert.Equal("INVALID_PARAMS", rectOnRound.Code);

            ToolResult roundOnRect = MepRoutingSelection.ValidateSizeAgainstProfile(round, MepShapeKind.Rectangular, "Rectangular Duct: Default");
            Assert.NotNull(roundOnRect);
            Assert.Equal("INVALID_PARAMS", roundOnRect.Code);

            ToolResult roundOnOval = MepRoutingSelection.ValidateSizeAgainstProfile(round, MepShapeKind.Oval, "Oval Duct: Default");
            Assert.NotNull(roundOnOval);
            Assert.Equal("INVALID_PARAMS", roundOnOval.Code);

            Assert.Null(MepRoutingSelection.ValidateSizeAgainstProfile(rect, MepShapeKind.Oval, "Oval Duct: Default"));
            Assert.Null(MepRoutingSelection.ValidateSizeAgainstProfile(round, MepShapeKind.Round, "Round Duct: Tees"));
        }

        [Theory]
        [InlineData("1 1/Infinity\"")]
        [InlineData("1 1/NaN\"")]
        [InlineData("1.5/2\"")]
        [InlineData("1/2.5\"")]
        [InlineData("1 1.5/2\"")]
        [InlineData("1e307in")]
        [InlineData("1e307\"")]
        [InlineData("1e307x10in")]
        [InlineData("1 0/2\"")]
        [InlineData("1 -1/2\"")]
        [InlineData("-1 1/2\"")]
        public void Fix3_SizeParsing_RejectsNonIntegerFractionsAndOverflow(string raw)
        {
            Assert.False(MepMath.TryParseSize(raw, out _, out string err), $"Expected '{raw}' to be rejected.");
            Assert.False(string.IsNullOrWhiteSpace(err));
        }

        // =====================================================================
        // Fix 4: Elbow room — takeoff from size & angle, both ends incl. ports,
        //        uncertain warns instead of refusing, 25 mm snap stays separate
        // =====================================================================

        [Fact]
        public void Fix4_ElbowRoom_RejectsWhenBelowGeometricFloorReportingAvailableAndNeeded()
        {
            var size100 = new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = 100.0 };

            // 90 deg on DN100: geometric floor = 0.5 * 100 * tan(45) = 50 mm; 40 mm leg cannot fit!
            ElbowTakeoffEstimate est = MepMath.EstimateElbowTakeoff(size100, 90.0);
            Assert.Equal(50.0, est.HardMinMm, 2);
            Assert.Equal(100.0, est.NominalMm, 2);

            bool ok = MepMath.TryPlanOrthogonalRoute(
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(2000, 40, 2800),
                "xy_first",
                50,
                null,
                out _,
                out string err,
                size: size100);

            Assert.False(ok);
            Assert.Contains("40", err);
            Assert.Contains("50", err);
            Assert.Contains("elbow", err, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("collide", err, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Fix4_ElbowRoom_CountsBothEndsIncludingPortElbowAndSingleStraightLeg()
        {
            var size100 = new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = 100.0 };

            // Single straight leg (40 mm along +X) with a 90 deg elbow at start port (port faces +Y):
            // Needs >= 50 mm geometric takeoff even though there is only 1 leg.
            bool singleLegWithPortElbow = MepMath.TryPlanOrthogonalRoute(
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(40, 0, 2800),
                "xy_first",
                50,
                null,
                out _,
                out string portErr,
                size: size100,
                startDirection: new Vec3Mm(0, 1, 0),
                endDirection: new Vec3Mm(-1, 0, 0));

            Assert.False(singleLegWithPortElbow);
            Assert.Contains("40", portErr);
            Assert.Contains("50", portErr);

            // Single straight leg (80 mm along +X) with 90 deg elbows at BOTH start and end ports:
            // Needs 50 + 50 = 100 mm geometric takeoff -> 80 mm fails and reports 80 vs 100.
            bool bothPortElbows = MepMath.TryPlanOrthogonalRoute(
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(80, 0, 2800),
                "xy_first",
                50,
                null,
                out _,
                out string bothErr,
                size: size100,
                startDirection: new Vec3Mm(0, 1, 0),
                endDirection: new Vec3Mm(0, 1, 0));

            Assert.False(bothPortElbows);
            Assert.Contains("80", bothErr);
            Assert.Contains("100", bothErr);

            // Single straight leg (40 mm along +X) with BOTH ports aligned (no elbows at all):
            // 40 mm >= 25 mm -> succeeds cleanly with no warnings.
            bool straightNoElbows = MepMath.TryPlanOrthogonalRoute(
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(40, 0, 2800),
                "xy_first",
                50,
                null,
                out OrthogonalRoutePlan straightPlan,
                out string straightErr,
                size: size100,
                startDirection: new Vec3Mm(1, 0, 0),
                endDirection: new Vec3Mm(-1, 0, 0));

            Assert.True(straightNoElbows, straightErr);
            Assert.Empty(straightPlan.Warnings);
        }

        [Fact]
        public void Fix4_ElbowRoom_UncertainBandWarnsAndLetsRevitDecideWhile25MmSnapStaysSeparate()
        {
            var size100 = new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = 100.0 };

            // 80 mm leg on DN100 with 1 elbow (hard floor 50 mm <= 80 mm < nominal 100 mm):
            // Must NOT refuse; must warn and let Revit decide.
            bool ok = MepMath.TryPlanOrthogonalRoute(
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(2000, 80, 2800),
                "xy_first",
                50,
                null,
                out OrthogonalRoutePlan plan,
                out string err,
                size: size100,
                startDirection: new Vec3Mm(1, 0, 0),
                endDirection: new Vec3Mm(0, -1, 0));

            Assert.True(ok, err);
            Assert.Equal(2, plan.LegCount);
            Assert.NotEmpty(plan.Warnings);
            Assert.Contains(plan.Warnings, w => w.Contains("80") && w.Contains("100") && w.Contains("Revit"));

            // 24 mm offset on DN100 still snaps under the separate 25 mm snap rule to a 1-leg route!
            bool snappedOk = MepMath.TryPlanOrthogonalRoute(
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(2000, 24, 2800),
                "xy_first",
                50,
                null,
                out OrthogonalRoutePlan snappedPlan,
                out string snappedErr,
                size: size100,
                startDirection: new Vec3Mm(1, 0, 0),
                endDirection: new Vec3Mm(-1, 0, 0));

            Assert.True(snappedOk, snappedErr);
            Assert.Equal(1, snappedPlan.LegCount);
            Assert.Equal(24.0, snappedPlan.EndGapMm, 3);

            // RouteNeedsElbow predicts port elbows on 1-axis routes and bends on multi-axis routes
            Assert.False(MepMath.RouteNeedsElbow(new Vec3Mm(0, 0, 0), new Vec3Mm(1000, 0, 0), new Vec3Mm(1, 0, 0), new Vec3Mm(-1, 0, 0)));
            Assert.True(MepMath.RouteNeedsElbow(new Vec3Mm(0, 0, 0), new Vec3Mm(1000, 0, 0), new Vec3Mm(0, 1, 0), new Vec3Mm(-1, 0, 0)));
            Assert.True(MepMath.RouteNeedsElbow(new Vec3Mm(0, 0, 0), new Vec3Mm(1000, 500, 0), null, null));
        }

        // =====================================================================
        // Fix 5: Named types — id/name conflict, ambiguous short name,
        //        ductType/pipeType rejected for cable tray and conduit too
        // =====================================================================

        [Fact]
        public void Fix5_ElementTypeResolver_RejectsConflictingIdAndName()
        {
            var types = new[]
            {
                new NamedTypeCandidate(10, "Pipe Types", "Standard"),
                new NamedTypeCandidate(11, "Pipe Types", "Chilled Water")
            };

            NamedTypeCandidate resolved = ElementTypeResolver.Resolve(
                types,
                typeId: 10,
                typeName: "Chilled Water",
                typeKindLabel: "PipeType",
                docTitle: "Doc.rvt",
                out ToolResult err);

            Assert.Null(resolved);
            Assert.NotNull(err);
            Assert.Equal("INVALID_PARAMS", err.Code);
            Assert.Contains("10", err.Message);
            Assert.Contains("Chilled Water", err.Message);

            // Matching id + name succeeds
            NamedTypeCandidate matching = ElementTypeResolver.Resolve(
                types,
                typeId: 10,
                typeName: "Standard",
                typeKindLabel: "PipeType",
                docTitle: "Doc.rvt",
                out ToolResult okErr);

            Assert.Null(okErr);
            Assert.NotNull(matching);
            Assert.Equal(10, matching.Id);
        }

        [Fact]
        public void Fix5_ElementTypeResolver_RejectsAmbiguousShortNameListingFullLabels()
        {
            var types = new[]
            {
                new NamedTypeCandidate(1, "Rectangular Duct", "Default"),
                new NamedTypeCandidate(2, "Round Duct", "Default"),
                new NamedTypeCandidate(3, "Oval Duct", "Taps")
            };

            NamedTypeCandidate ambiguous = ElementTypeResolver.Resolve(
                types,
                typeId: null,
                typeName: "Default",
                typeKindLabel: "DuctType",
                docTitle: "Doc.rvt",
                out ToolResult err);

            Assert.Null(ambiguous);
            Assert.NotNull(err);
            Assert.Equal("AMBIGUOUS_TYPE", err.Code);
            Assert.Contains("Rectangular Duct: Default", err.Message);
            Assert.Contains("Round Duct: Default", err.Message);

            // Full "Family: Type" resolves cleanly
            NamedTypeCandidate exact = ElementTypeResolver.Resolve(
                types,
                typeId: null,
                typeName: "Round Duct: Default",
                typeKindLabel: "DuctType",
                docTitle: "Doc.rvt",
                out ToolResult exactErr);

            Assert.Null(exactErr);
            Assert.NotNull(exact);
            Assert.Equal(2, exact.Id);
        }

        [Theory]
        [InlineData(MepRouteDomain.Conduit, "SomeDuct", null)]
        [InlineData(MepRouteDomain.Conduit, null, "SomePipe")]
        [InlineData(MepRouteDomain.CableTray, "SomeDuct", null)]
        [InlineData(MepRouteDomain.CableTray, null, "SomePipe")]
        [InlineData(MepRouteDomain.Piping, "SomeDuct", null)]
        [InlineData(MepRouteDomain.Hvac, null, "SomePipe")]
        public void Fix5_ValidateRouteDomainArgs_RejectsDuctTypeAndPipeTypeOutsideOwnDomain(
            MepRouteDomain domain, string ductType, string pipeType)
        {
            ToolResult err = MepRoutingSelection.ValidateRouteDomainArgs(domain, ductType, pipeType, null);
            Assert.NotNull(err);
            Assert.Equal("INVALID_PARAMS", err.Code);
        }

        // =====================================================================
        // Fix 6: Elbow choice knows the size (auto selection & NO_FITTING)
        // =====================================================================

        [Fact]
        public void Fix6_ElbowSelectionAndSuggestions_RespectSizeRestrictedRoutingRules()
        {
            var candidates = new[]
            {
                // Small-only type (25-50 mm) listed FIRST
                new MepTypeCandidate(
                    1,
                    "Pipe Types: Threaded Small",
                    "Threaded Small",
                    MepShapeKind.Round,
                    new[] { new MepElbowRule(hasValidPart: true, minSizeMm: 25.0, maxSizeMm: 50.0) }),
                // Large-capable type (65-300 mm) listed SECOND
                new MepTypeCandidate(
                    2,
                    "Pipe Types: Welded Large",
                    "Welded Large",
                    MepShapeKind.Round,
                    new[] { new MepElbowRule(hasValidPart: true, minSizeMm: 65.0, maxSizeMm: 300.0) })
            };

            var size100 = new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = 100.0 };
            var size32 = new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = 32.0 };

            // For 100 mm: must skip Threaded Small and select Welded Large
            MepTypeCandidate picked100 = MepRoutingSelection.SelectAutoType(candidates, MepShapeKind.Round, routeHasBend: true, size: size100);
            Assert.NotNull(picked100);
            Assert.Equal(2, picked100.Id);

            // NO_FITTING suggestions for 100 mm must exclude Threaded Small and suggest Welded Large
            List<string> suggestions100 = MepRoutingSelection.GetElbowCapableTypeNames(candidates, MepShapeKind.Round, maxCount: 5, size: size100);
            Assert.Single(suggestions100);
            Assert.Equal("Pipe Types: Welded Large", suggestions100[0]);

            // For 32 mm: picks Threaded Small
            MepTypeCandidate picked32 = MepRoutingSelection.SelectAutoType(candidates, MepShapeKind.Round, routeHasBend: true, size: size32);
            Assert.Equal(1, picked32.Id);

            // With no size (null): keeps present check (any valid elbow rule -> first candidate)
            MepTypeCandidate pickedNoSize = MepRoutingSelection.SelectAutoType(candidates, MepShapeKind.Round, routeHasBend: true, size: null);
            Assert.Equal(1, pickedNoSize.Id);
        }

        // =====================================================================
        // Fix 7: Dialogs — report "Dismissed" only when OverrideResult returned true
        // =====================================================================

        [Fact]
        public void Fix7_FormatDialogWarning_DistinguishesDismissedVsCouldNotBeClosed()
        {
            string closed = RevitFailureHelper.FormatDialogWarning("TaskDialog_Test", "Are you sure?", dismissed: true);
            Assert.Contains("Dismissed", closed);
            Assert.Contains("TaskDialog_Test", closed);
            Assert.Contains("Are you sure?", closed);

            string notClosed = RevitFailureHelper.FormatDialogWarning("TaskDialog_Stubborn", "Modal warning", dismissed: false);
            Assert.DoesNotContain("Dismissed", notClosed, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("could not be closed", notClosed, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("TaskDialog_Stubborn", notClosed);
            Assert.Contains("Modal warning", notClosed);
        }

        // =====================================================================
        // Fix 8: Transaction edges — ownership before configure, group start/rollback, Pending
        // =====================================================================

        [Fact]
        public void Fix8_TransactionLifecycle_DisposesAndRollsBackOnConfigureException()
        {
            var fakeTx = new FakeTransactionHandle { ThrowOnConfigure = true };
            var host = new FakeTransactionHost(fakeTx, new FakeTransactionGroupHandle());

            ToolResult res = TransactionLifecycle.RunWrite(host, "ZG: test", dryRun: false, _ => ToolResult.Ok("ok"));

            Assert.False(res.IsOk);
            Assert.True(fakeTx.RolledBack, "Started transaction must roll back when configuration throws.");
            Assert.True(fakeTx.Disposed, "Transaction must be disposed when configuration throws.");
        }

        [Fact]
        public void Fix8_TransactionLifecycle_ChecksDryRunGroupStartAndRollbackStatus()
        {
            // Group Start fails -> inner action must NOT run
            bool actionRan = false;
            var badStartGroup = new FakeTransactionGroupHandle { StartResult = "Error" };
            var host1 = new FakeTransactionHost(new FakeTransactionHandle(), badStartGroup);
            ToolResult res1 = TransactionLifecycle.RunWrite(host1, "ZG: dry", dryRun: true, _ =>
            {
                actionRan = true;
                return ToolResult.Ok("ok");
            });
            Assert.False(res1.IsOk);
            Assert.Equal("TRANSACTION_FAILED", res1.Code);
            Assert.False(actionRan);
            Assert.True(badStartGroup.Disposed);

            // Group RollBack returns non-RolledBack -> must report ROLLBACK_PENDING instead of dry-run Ok
            var badRollbackGroup = new FakeTransactionGroupHandle { RollBackResult = "Error" };
            var host2 = new FakeTransactionHost(new FakeTransactionHandle(), badRollbackGroup);
            ToolResult res2 = TransactionLifecycle.RunWrite(host2, "ZG: dry", dryRun: true, _ => ToolResult.Ok("preview ok"));
            Assert.False(res2.IsOk);
            Assert.Equal("ROLLBACK_PENDING", res2.Code);
            Assert.Contains("rollback", res2.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(badRollbackGroup.Disposed);
        }

        [Fact]
        public void Fix8_TransactionLifecycle_PendingCommitReturnsCommitPendingWithoutNothingWasChanged()
        {
            var pendingTx = new FakeTransactionHandle
            {
                CommitResult = "Pending",
                Errors = { new CapturedFailure(true, "Deferred failure", new long[] { 55 }) }
            };
            var host = new FakeTransactionHost(pendingTx, new FakeTransactionGroupHandle());

            ToolResult res = TransactionLifecycle.RunWrite(host, "ZG: edit wall", dryRun: false, _ => ToolResult.Ok("edited"));

            Assert.False(res.IsOk);
            Assert.Equal("COMMIT_PENDING", res.Code);
            Assert.DoesNotContain("nothing was changed", res.Message + " " + res.Fix, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("unknown", res.Message + " " + res.Fix, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("check", res.Message + " " + res.Fix, StringComparison.OrdinalIgnoreCase);
            Assert.True(pendingTx.Disposed);
        }

        // =====================================================================
        // Fix 9: Endpoint truth — mutual direct/same-fitting join, final gap, null when unavailable
        // =====================================================================

        [Fact]
        public void Fix9_EndpointTruth_RequiresMutualDirectOrSameNewFittingLink()
        {
            // Both endpoints have IsConnected-like peers, but to DIFFERENT unrelated elements -> NOT connected!
            var existing = new EndpointConnectorSnapshot(100, 0, new Vec3Mm(0, 0, 0), new[]
            {
                new EndpointConnectorPeer(999, 0, new Vec3Mm(0, 0, 0))
            });
            var leg = new EndpointConnectorSnapshot(200, 0, new Vec3Mm(12, 0, 0), new[]
            {
                new EndpointConnectorPeer(888, 0, new Vec3Mm(12, 0, 0))
            });

            EndpointTruthResult unrelated = EndpointTruthEvaluator.Evaluate(
                existing, leg, newFittingId: 500, subTransactionCommitted: true, "start", 100, null);
            Assert.False(unrelated.Connected);
            Assert.Equal(12.0, unrelated.GapMm);

            // Direct mutual link -> connected with measured gap
            var directA = new EndpointConnectorSnapshot(100, 0, new Vec3Mm(0, 0, 0), new[]
            {
                new EndpointConnectorPeer(200, 0, new Vec3Mm(0, 0, 0))
            });
            var directB = new EndpointConnectorSnapshot(200, 0, new Vec3Mm(0, 0, 0), new[]
            {
                new EndpointConnectorPeer(100, 0, new Vec3Mm(0, 0, 0))
            });
            EndpointTruthResult direct = EndpointTruthEvaluator.Evaluate(
                directA, directB, newFittingId: null, subTransactionCommitted: true, "start", 100, null);
            Assert.True(direct.Connected);
            Assert.Equal(0.0, direct.GapMm);

            // Joined through SAME committed new fitting (id 500) -> connected
            var viaFitA = new EndpointConnectorSnapshot(100, 0, new Vec3Mm(0, 0, 0), new[]
            {
                new EndpointConnectorPeer(500, 0, new Vec3Mm(0, 0, 0))
            });
            var viaFitB = new EndpointConnectorSnapshot(200, 0, new Vec3Mm(100, 100, 0), new[]
            {
                new EndpointConnectorPeer(500, 1, new Vec3Mm(100, 100, 0))
            });
            EndpointTruthResult viaFit = EndpointTruthEvaluator.Evaluate(
                viaFitA, viaFitB, newFittingId: 500, subTransactionCommitted: true, "start", 100, null);
            Assert.True(viaFit.Connected);
            Assert.Equal(0.0, viaFit.GapMm);

            // Same fitting id but SubTransaction commit did NOT succeed -> NOT connected
            EndpointTruthResult uncommitted = EndpointTruthEvaluator.Evaluate(
                viaFitA, viaFitB, newFittingId: 500, subTransactionCommitted: false, "start", 100, "SubTransaction commit returned RolledBack");
            Assert.False(uncommitted.Connected);
        }

        [Fact]
        public void Fix9_EndpointTruth_UnavailableGapIsNullAndZeroMeasuredGapIsPreserved()
        {
            var existing = new EndpointConnectorSnapshot(100, 0, new Vec3Mm(0, 0, 0), Array.Empty<EndpointConnectorPeer>());

            // Missing leg connector -> GapMm must be null, never -1 or 0
            EndpointTruthResult missingLeg = EndpointTruthEvaluator.Evaluate(
                existing, legConn: null, newFittingId: null, subTransactionCommitted: false, "end", 100, "no open connector");
            Assert.False(missingLeg.Connected);
            Assert.Null(missingLeg.GapMm);
            Assert.Contains("unavailable", missingLeg.Warning, StringComparison.OrdinalIgnoreCase);

            // Both connectors present at exact same coordinates (0.0 mm) yet NOT connected -> GapMm is 0.0
            var coincidentLeg = new EndpointConnectorSnapshot(200, 0, new Vec3Mm(0, 0, 0), Array.Empty<EndpointConnectorPeer>());
            EndpointTruthResult zeroGap = EndpointTruthEvaluator.Evaluate(
                existing, coincidentLeg, newFittingId: null, subTransactionCommitted: false, "end", 100, "failed");
            Assert.False(zeroGap.Connected);
            Assert.Equal(0.0, zeroGap.GapMm);
        }

        // =====================================================================
        // Core WorkQueueDispatcher tests: before/after registration, 1 execution,
        // late error, late image
        // =====================================================================

        [Fact]
        public async Task Dispatcher_CompletionBeforeRegistration_ExecutesOnceAndReturnsResult()
        {
            var dispatcher = new WorkQueueDispatcher<object>();
            int executions = 0;
            using (var started = new ManualResetEventSlim(false))
            using (var allowFinish = new ManualResetEventSlim(false))
            using (var workerDone = new ManualResetEventSlim(false))
            {
                Task worker = Task.Run(() =>
                {
                    // Wait until item is enqueued (signaled by EnqueueAndWaitAsync)
                    started.Wait(TimeSpan.FromSeconds(5));
                    dispatcher.Drain(new object());
                    workerDone.Set();
                });

                Task<ToolResult> call = dispatcher.EnqueueAndWaitAsync(
                    _ =>
                    {
                        Interlocked.Increment(ref executions);
                        allowFinish.Wait(TimeSpan.FromSeconds(5));
                        return ToolResult.Ok("Finished right before registration", new JObject { ["v"] = 7 });
                    },
                    timeout: TimeSpan.FromMilliseconds(30),
                    cancellationToken: CancellationToken.None,
                    signalWorker: () =>
                    {
                        started.Set();
                        // Give worker a moment to call TryStart before timeout fires.
                        Thread.Sleep(5);
                        return true;
                    },
                    onTimeoutWhileRunningBeforeCheck: () =>
                    {
                        // Let worker complete BEFORE dispatcher checks IsCompleted / registers running.
                        allowFinish.Set();
                        workerDone.Wait(TimeSpan.FromSeconds(5));
                    });

                ToolResult res = await call;
                await worker;

                Assert.Equal(1, executions);
                Assert.True(res.IsOk);
                Assert.Equal(7, (int)res.Data["v"]);
            }
        }

        [Fact]
        public async Task Dispatcher_CompletionAfterRegistration_ExecutesOnceAndDeliversLateErrorAndLateImage()
        {
            var dispatcher = new WorkQueueDispatcher<object>();

            // 1. Late large error
            int errExecutions = 0;
            using (var inWork = new ManualResetEventSlim(false))
            using (var releaseWork = new ManualResetEventSlim(false))
            using (var drained = new ManualResetEventSlim(false))
            {
                Task<ToolResult> call = dispatcher.EnqueueAndWaitAsync(
                    _ =>
                    {
                        Interlocked.Increment(ref errExecutions);
                        inWork.Set();
                        releaseWork.Wait(TimeSpan.FromSeconds(5));
                        return ToolResult.Error("REVIT_FAILURE", "LATE_ERR: " + new string('E', 20000), "LATE_FIX: " + new string('F', 10000));
                    },
                    timeout: TimeSpan.FromMilliseconds(30),
                    cancellationToken: CancellationToken.None,
                    signalWorker: () =>
                    {
                        Task.Run(() =>
                        {
                            dispatcher.Drain(new object());
                            drained.Set();
                        });
                        inWork.Wait(TimeSpan.FromSeconds(5));
                        return true;
                    });

                ToolResult timeoutRes = await call;
                Assert.False(timeoutRes.IsOk);
                Assert.Equal("STILL_RUNNING", timeoutRes.Code);
                string opId = (string)timeoutRes.Data["operationId"];

                ToolResult whileRunning = dispatcher.GetOperationStatus(opId);
                Assert.Equal("running", (string)whileRunning.Data["status"]);

                releaseWork.Set();
                Assert.True(drained.Wait(TimeSpan.FromSeconds(5)));

                // Drain again to prove item can never execute a second time
                dispatcher.Drain(new object());
                Assert.Equal(1, errExecutions);

                ToolResult donePoll = dispatcher.GetOperationStatus(opId);
                JObject mcp = donePoll.ToMcpCallResult(ResultSizer.DefaultMaxBytes);
                Assert.True(ResultSizer.GetUtf8ByteCount(mcp["structuredContent"]) <= ResultSizer.DefaultMaxBytes);
                Assert.Equal("done", (string)mcp["structuredContent"]["data"]["status"]);
                Assert.False((bool)mcp["structuredContent"]["data"]["result"]["ok"]);
                Assert.Equal("REVIT_FAILURE", (string)mcp["structuredContent"]["data"]["result"]["code"]);
                Assert.StartsWith("LATE_ERR:", (string)mcp["structuredContent"]["data"]["result"]["message"]);
                Assert.StartsWith("LATE_FIX:", (string)mcp["structuredContent"]["data"]["result"]["fix"]);
            }

            // 2. Late image (view_capture)
            int imgExecutions = 0;
            string pngB64 = Convert.ToBase64String(new byte[] { 137, 80, 78, 71, 1, 2, 3, 4 });
            using (var inWork = new ManualResetEventSlim(false))
            using (var releaseWork = new ManualResetEventSlim(false))
            using (var drained = new ManualResetEventSlim(false))
            {
                Task<ToolResult> call = dispatcher.EnqueueAndWaitAsync(
                    _ =>
                    {
                        Interlocked.Increment(ref imgExecutions);
                        inWork.Set();
                        releaseWork.Wait(TimeSpan.FromSeconds(5));
                        return ToolResult.OkWithImage("Late capture", new JObject { ["viewId"] = 9 }, pngB64, "image/png");
                    },
                    timeout: TimeSpan.FromMilliseconds(30),
                    cancellationToken: CancellationToken.None,
                    signalWorker: () =>
                    {
                        Task.Run(() =>
                        {
                            dispatcher.Drain(new object());
                            drained.Set();
                        });
                        inWork.Wait(TimeSpan.FromSeconds(5));
                        return true;
                    });

                ToolResult timeoutRes = await call;
                Assert.Equal("STILL_RUNNING", timeoutRes.Code);
                string opId = (string)timeoutRes.Data["operationId"];

                releaseWork.Set();
                Assert.True(drained.Wait(TimeSpan.FromSeconds(5)));
                Assert.Equal(1, imgExecutions);

                ToolResult donePoll = dispatcher.GetOperationStatus(opId);
                JObject mcp = donePoll.ToMcpCallResult();
                var content = (JArray)mcp["content"];
                Assert.Equal(2, content.Count);
                Assert.Equal("image", (string)content[1]["type"]);
                Assert.Equal(pngB64, (string)content[1]["data"]);
                Assert.Equal("image/png", (string)content[1]["mimeType"]);
            }
        }

        // =====================================================================
        // Source guard: also catch qualified Autodesk.Revit.DB.Transaction(
        // =====================================================================

        [Fact]
        public void SourceGuard_CatchesQualifiedAutodeskRevitDbTransactionAndChecksRevitSources()
        {
            var rx = new Regex(@"\bnew\s+(?:global::)?(?:[A-Za-z_][A-Za-z0-9_]*\.)*Transaction\s*\(", RegexOptions.Compiled);

            Assert.Matches(rx, "var t = new Transaction(doc, \"x\");");
            Assert.Matches(rx, "var t = new Autodesk.Revit.DB.Transaction(doc, \"x\");");
            Assert.Matches(rx, "var t = new global::Autodesk.Revit.DB.Transaction(doc, \"x\");");
            Assert.DoesNotMatch(rx, "var tg = new TransactionGroup(doc, \"x\");");
            Assert.DoesNotMatch(rx, "var st = new SubTransaction(doc);");

            string revitSrcDir = FindRevitSourceDir();
            var violations = new List<string>();
            int helperMatches = 0;

            foreach (string file in Directory.GetFiles(revitSrcDir, "*.cs", SearchOption.AllDirectories))
            {
                MatchCollection matches = rx.Matches(File.ReadAllText(file));
                if (matches.Count == 0) continue;

                if (string.Equals(Path.GetFileName(file), "RevitTransactionHelper.cs", StringComparison.OrdinalIgnoreCase))
                    helperMatches += matches.Count;
                else
                    violations.Add(Path.GetRelativePath(revitSrcDir, file));
            }

            Assert.Equal(1, helperMatches);
            Assert.Empty(violations);
        }

        // =====================================================================
        // Test fakes & helpers
        // =====================================================================

        private sealed class FakeTransactionHandle : ITransactionHandle
        {
            public bool IsStarted { get; private set; }
            public bool RolledBack { get; private set; }
            public bool Disposed { get; private set; }
            public bool ThrowOnConfigure { get; set; }
            public string StartResult { get; set; } = "Started";
            public string CommitResult { get; set; } = "Committed";
            public List<CapturedFailure> Errors { get; } = new List<CapturedFailure>();
            public List<string> Warnings { get; } = new List<string>();

            public IReadOnlyList<CapturedFailure> CapturedErrors => Errors;
            public IReadOnlyList<string> CapturedWarnings => Warnings;

            public string Start()
            {
                if (StartResult == "Started") IsStarted = true;
                return StartResult;
            }

            public void ConfigureFailureHandling()
            {
                if (ThrowOnConfigure)
                    throw new InvalidOperationException("Injected failure while setting options.");
            }

            public string Commit()
            {
                IsStarted = false;
                return CommitResult;
            }

            public string RollBack()
            {
                IsStarted = false;
                RolledBack = true;
                return "RolledBack";
            }

            public void Dispose()
            {
                Disposed = true;
            }
        }

        private sealed class FakeTransactionGroupHandle : ITransactionGroupHandle
        {
            public bool IsStarted { get; private set; }
            public bool Disposed { get; private set; }
            public string StartResult { get; set; } = "Started";
            public string RollBackResult { get; set; } = "RolledBack";

            public string Start()
            {
                if (StartResult == "Started") IsStarted = true;
                return StartResult;
            }

            public string RollBack()
            {
                IsStarted = false;
                return RollBackResult;
            }

            public void Dispose()
            {
                Disposed = true;
            }
        }

        private sealed class FakeTransactionHost : ITransactionHost
        {
            private readonly ITransactionHandle _tx;
            private readonly ITransactionGroupHandle _tg;

            public FakeTransactionHost(ITransactionHandle tx, ITransactionGroupHandle tg)
            {
                _tx = tx;
                _tg = tg;
            }

            public string DocumentTitle => "TestModel.rvt";
            public ITransactionHandle CreateTransaction(string transactionName) => _tx;
            public ITransactionGroupHandle CreateTransactionGroup(string groupName) => _tg;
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
