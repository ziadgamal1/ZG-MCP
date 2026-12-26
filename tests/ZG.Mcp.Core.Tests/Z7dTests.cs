using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    /// <summary>
    /// Unit tests for Z7d Core logic:
    /// 1. Tag batch outcome (TAG_FAILED vs all-already-tagged ok) + create_room_tags schema
    /// 2. Scope box / 8-corner world-to-view &amp; view-to-world crop transforms + 5 mm crop verification
    /// 3. Stairs math (direction, riser/tread/run limits, straight + landing turns) + EditScope lifecycle
    /// 4. Tee-into math (foot projection, 90-deg angle check, end/fitting free-length checks)
    /// 5. Electrical circuit validation (systemType, open connector, already circuited, voltage/panel checks)
    /// 6. route_between double-back refusal + alternative open connector hint
    /// </summary>
    public class Z7dTests
    {
        // =====================================================================
        // 1. Tag outcome & create_room_tags schema
        // =====================================================================

        [Fact]
        public void TagBatchOutcome_ZeroTaggedWithFailures_ReturnsTagFailedWithReasons()
        {
            var failed = new[]
            {
                new TagSkipInfo(101, "Room is unplaced (no location point)."),
                new TagSkipInfo(102, "No loaded Room Tag family.")
            };

            ToolResult res = TagBatchEvaluator.BuildResult(
                "Level 1",
                tagIds: Array.Empty<long>(),
                alreadyTagged: Array.Empty<TagSkipInfo>(),
                failed: failed,
                warnings: new List<string>());

            Assert.False(res.IsOk);
            Assert.Equal("TAG_FAILED", res.Code);
            Assert.Contains("unplaced", res.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("No loaded Room Tag family", res.Message);
            Assert.NotNull(res.Data);
            Assert.Equal(0, (int)res.Data["taggedCount"]);
            Assert.Equal(2, (int)res.Data["failedCount"]);
        }

        [Fact]
        public void TagBatchOutcome_AllAlreadyTagged_ReturnsOkWithZeroNew()
        {
            var already = new[]
            {
                new TagSkipInfo(201, "Already tagged in view (pass retag:true to add another)."),
                new TagSkipInfo(202, "Already tagged in view (pass retag:true to add another).")
            };

            ToolResult res = TagBatchEvaluator.BuildResult(
                "Level 1",
                tagIds: Array.Empty<long>(),
                alreadyTagged: already,
                failed: Array.Empty<TagSkipInfo>(),
                warnings: new List<string>());

            Assert.True(res.IsOk);
            Assert.Equal(0, (int)res.Data["taggedCount"]);
            Assert.Equal(2, (int)res.Data["alreadyTaggedCount"]);
            Assert.Equal(0, (int)res.Data["failedCount"]);
            Assert.Contains("already tagged", res.Summary, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void TagBatchOutcome_PartialSuccess_ReturnsOkWithWarningForFailures()
        {
            var warnings = new List<string>();
            ToolResult res = TagBatchEvaluator.BuildResult(
                "Level 1",
                tagIds: new long[] { 901 },
                alreadyTagged: new[] { new TagSkipInfo(201, "Already tagged.") },
                failed: new[] { new TagSkipInfo(202, "Room is unplaced.") },
                warnings: warnings);

            Assert.True(res.IsOk);
            Assert.Equal(1, (int)res.Data["taggedCount"]);
            Assert.Equal(1, (int)res.Data["alreadyTaggedCount"]);
            Assert.Equal(1, (int)res.Data["failedCount"]);
            Assert.NotEmpty(res.Warnings);
        }

        [Fact]
        public void CreateRoomTagsSchema_HasExpectedArgumentsAndPermission()
        {
            ToolSchemaSpec spec = Z4ToolSchemas.CreateRoomTags;
            Assert.Equal("create_room_tags", spec.Name);
            Assert.Equal(PermissionProfile.Document, spec.RequiredPermission);
            var props = (JObject)spec.InputSchema["properties"];
            Assert.NotNull(props["viewId"]);
            Assert.NotNull(props["viewName"]);
            Assert.NotNull(props["roomIds"]);
            Assert.NotNull(props["tagType"]);
            Assert.NotNull(props["retag"]);
            Assert.NotNull(props["dry_run"]);
        }

        // =====================================================================
        // 2. Scope boxes: 8-corner world<->view transform & 5 mm crop verification
        // =====================================================================

        [Fact]
        public void WorldToViewBox_Rotated45DegPlan_UsesAll8CornersNot2()
        {
            double s = Math.Sqrt(0.5);
            // View rotated 45 deg CCW around Z
            var frame = new AffineFrameMm(
                originMm: new Vec3Mm(0, 0, 0),
                basisX: new Vec3Mm(s, s, 0),
                basisY: new Vec3Mm(-s, s, 0),
                basisZ: new Vec3Mm(0, 0, 1));

            // World box [0..1000] x [0..1000] x [0..3000]
            var world = new BboxMm(new Vec3Mm(0, 0, 0), new Vec3Mm(1000, 1000, 3000));
            BboxMm local = ViewMath.TransformWorldBoxToViewLocal(world, frame);

            // In 45-deg rotated view:
            // (0,0) -> (0,0); (1000,0) -> (707.11, -707.11); (0,1000) -> (707.11, +707.11); (1000,1000) -> (1414.21, 0)
            // A 2-corner transform of Min=(0,0) and Max=(1000,1000) would wrongly give Y in [0, 0]!
            Assert.Equal(0.0, local.Min.X, 1);
            Assert.Equal(1000.0 * Math.Sqrt(2.0), local.Max.X, 1);
            Assert.Equal(-1000.0 * s, local.Min.Y, 1);
            Assert.Equal(1000.0 * s, local.Max.Y, 1);
            Assert.Equal(0.0, local.Min.Z, 1);
            Assert.Equal(3000.0, local.Max.Z, 1);
        }

        [Fact]
        public void WorldToViewBox_VerticalSection_ProjectsZIntoViewYAndUsesAll8Corners()
        {
            // Section looking North (+Y): BasisX = +X, BasisY = +Z (up), BasisZ = -Y (toward viewer)
            var sectionFrame = new AffineFrameMm(
                originMm: new Vec3Mm(1000, 2000, 0),
                basisX: new Vec3Mm(1, 0, 0),
                basisY: new Vec3Mm(0, 0, 1),
                basisZ: new Vec3Mm(0, -1, 0));

            var world = new BboxMm(new Vec3Mm(0, 1000, 500), new Vec3Mm(5000, 4000, 3500));
            BboxMm local = ViewMath.TransformWorldBoxToViewLocal(world, sectionFrame);

            Assert.Equal(-1000.0, local.Min.X, 2);
            Assert.Equal(4000.0, local.Max.X, 2);
            Assert.Equal(500.0, local.Min.Y, 2);
            Assert.Equal(3500.0, local.Max.Y, 2);
            Assert.Equal(-2000.0, local.Min.Z, 2);
            Assert.Equal(1000.0, local.Max.Z, 2);

            // Round-trip local -> world using all 8 corners recovers exact world box
            BboxMm roundTrip = ViewMath.TransformViewBoxToWorld(local, sectionFrame);
            Assert.Equal(0.0, roundTrip.Min.X, 2);
            Assert.Equal(5000.0, roundTrip.Max.X, 2);
            Assert.Equal(1000.0, roundTrip.Min.Y, 2);
            Assert.Equal(4000.0, roundTrip.Max.Y, 2);
            Assert.Equal(500.0, roundTrip.Min.Z, 2);
            Assert.Equal(3500.0, roundTrip.Max.Z, 2);
        }

        [Fact]
        public void VerifyCropMatch_Enforces5MmToleranceAndHandlesShiftedFrameOrigin()
        {
            var reqFrame = AffineFrameMm.Identity;
            var requested = new BboxMm(new Vec3Mm(0, 0, -100), new Vec3Mm(5000, 4000, 100));

            // Within 4.9 mm -> passes
            var actualClose = new BboxMm(new Vec3Mm(4.5, -3.0, -50), new Vec3Mm(5004.0, 3996.0, 50));
            Assert.True(ViewMath.TryVerifyCropMatch(requested, reqFrame, actualClose, reqFrame, 5.0, out double diffOk, out string errOk));
            Assert.Null(errOk);
            Assert.True(diffOk <= 5.0);

            // Exceeds 5 mm -> fails with clear diff
            var actualOff = new BboxMm(new Vec3Mm(0, 0, -100), new Vec3Mm(5012.0, 4000, 100));
            Assert.False(ViewMath.TryVerifyCropMatch(requested, reqFrame, actualOff, reqFrame, 5.0, out double diffBad, out string errBad));
            Assert.Equal(12.0, diffBad, 2);
            Assert.Contains("12", errBad);

            // Shifted view-frame origin with identical physical rectangle -> passes (0 mm diff)
            var shiftedFrame = new AffineFrameMm(new Vec3Mm(1000, 1000, 0), new Vec3Mm(1, 0, 0), new Vec3Mm(0, 1, 0), new Vec3Mm(0, 0, 1));
            var shiftedLocal = new BboxMm(new Vec3Mm(-1000, -1000, -100), new Vec3Mm(4000, 3000, 100));
            Assert.True(ViewMath.TryVerifyCropMatch(requested, reqFrame, shiftedLocal, shiftedFrame, 5.0, out double diffShift, out _));
            Assert.Equal(0.0, diffShift, 3);
        }

        [Fact]
        public void CropViewSchema_DeclaresDetachScopeBox()
        {
            var props = (JObject)Z1ToolSchemas.CropView.InputSchema["properties"];
            Assert.Equal("boolean", (string)props["detachScopeBox"]?["type"]);
        }

        // =====================================================================
        // 3. Stairs math & EditScope lifecycle
        // =====================================================================

        [Fact]
        public void StairsDirection_ParsesVectorDegreesAndDefault()
        {
            Assert.True(StairsMath.TryResolveDirection(null, null, out double ux0, out double uy0, out _));
            Assert.Equal(1.0, ux0, 6);
            Assert.Equal(0.0, uy0, 6);

            Assert.True(StairsMath.TryResolveDirection(null, 90.0, out double ux90, out double uy90, out _));
            Assert.Equal(0.0, ux90, 6);
            Assert.Equal(1.0, uy90, 6);

            Assert.True(StairsMath.TryResolveDirection(new Vec3Mm(3, 4, 99), null, out double uxV, out double uyV, out _));
            Assert.Equal(0.6, uxV, 6);
            Assert.Equal(0.8, uyV, 6);

            // Vertical-only vector rejected
            Assert.False(StairsMath.TryResolveDirection(new Vec3Mm(0, 0, 1), null, out _, out _, out string vErr));
            Assert.False(string.IsNullOrWhiteSpace(vErr));
        }

        [Fact]
        public void StairsPlan_StraightRun_ComputesRisersTreadAndLength()
        {
            var limits = new StairsTypeLimitsMm(maxRiserHeightMm: 180.0, minTreadDepthMm: 280.0, minRunWidthMm: 1000.0);

            // 3000 mm height / 180 mm max riser = ceil(16.667) = 17 risers -> 176.47 mm each, 16 treads * 280 = 4480 mm
            Assert.True(StairsMath.TryPlanStairs(
                baseElevMm: 0,
                topElevMm: 3000,
                startMm: new Vec3Mm(1000, 2000, 0),
                ux: 1,
                uy: 0,
                widthMm: 1200,
                landing: false,
                turn: "straight",
                limits: limits,
                out StairsPlanMm plan,
                out string err), err);

            Assert.Equal(17, plan.Risers);
            Assert.Equal(3000.0 / 17.0, plan.RiserMm, 2);
            Assert.Equal(280.0, plan.TreadMm, 2);
            Assert.Single(plan.Runs);
            Assert.Equal(16 * 280.0, plan.Runs[0].LengthMm, 2);
            Assert.Equal(1000.0 + 16 * 280.0, plan.Runs[0].EndMm.X, 2);
            Assert.Equal(2000.0, plan.Runs[0].EndMm.Y, 2);
        }

        [Fact]
        public void StairsPlan_ViolatingTypeLimits_ReturnsAllowedValuesInError()
        {
            var limits = new StairsTypeLimitsMm(maxRiserHeightMm: 180.0, minTreadDepthMm: 280.0, minRunWidthMm: 1000.0);

            // Width below minRunWidthMm
            Assert.False(StairsMath.TryPlanStairs(0, 3000, new Vec3Mm(0, 0, 0), 1, 0, widthMm: 800, false, "straight", limits, out _, out string wErr));
            Assert.Contains("800", wErr);
            Assert.Contains("1000", wErr);

            // Desired risers too few (riser > maxRiserHeightMm)
            Assert.False(StairsMath.TryPlanStairs(0, 3000, new Vec3Mm(0, 0, 0), 1, 0, widthMm: 1200, false, "straight", limits, out _, out string rErr, desiredRisers: 10));
            Assert.Contains("180", rErr);
            Assert.Contains("17", rErr);

            // Desired tread below minTreadDepthMm
            Assert.False(StairsMath.TryPlanStairs(0, 3000, new Vec3Mm(0, 0, 0), 1, 0, widthMm: 1200, false, "straight", limits, out _, out string tErr, desiredTreadMm: 220));
            Assert.Contains("220", tErr);
            Assert.Contains("280", tErr);

            // Top <= Base elevation rejected
            Assert.False(StairsMath.TryPlanStairs(3000, 3000, new Vec3Mm(0, 0, 0), 1, 0, widthMm: 1200, false, "straight", limits, out _, out string hErr));
            Assert.Contains("above", hErr, StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData("straight")]
        [InlineData("left")]
        [InlineData("right")]
        public void StairsPlan_WithLanding_SplitsIntoTwoRunsAtMidHeight(string turn)
        {
            var limits = new StairsTypeLimitsMm(maxRiserHeightMm: 180.0, minTreadDepthMm: 280.0, minRunWidthMm: 1000.0);

            Assert.True(StairsMath.TryPlanStairs(
                baseElevMm: 0,
                topElevMm: 3000,
                startMm: new Vec3Mm(0, 0, 0),
                ux: 1,
                uy: 0,
                widthMm: 1200,
                landing: true,
                turn: turn,
                limits: limits,
                out StairsPlanMm plan,
                out string err), err);

            Assert.True(plan.HasLanding);
            Assert.Equal(2, plan.Runs.Count);
            Assert.Equal(plan.Risers, plan.Runs[0].Risers + plan.Runs[1].Risers);
            Assert.Equal(0.0, plan.Runs[0].BaseElevationMm, 2);
            Assert.Equal(plan.Runs[0].Risers * plan.RiserMm, plan.Runs[1].BaseElevationMm, 2);

            if (turn == "straight")
            {
                Assert.True(plan.Runs[1].StartMm.X > plan.Runs[0].EndMm.X);
                Assert.Equal(0.0, plan.Runs[1].EndMm.Y, 2);
            }
            else if (turn == "left")
            {
                Assert.True(plan.Runs[1].EndMm.Y > plan.Runs[1].StartMm.Y);
            }
            else
            {
                Assert.True(plan.Runs[1].EndMm.Y < plan.Runs[1].StartMm.Y);
            }
        }

        [Fact]
        public void EditScopeLifecycle_CancelsOnDryRunAndOnInnerOrScopeFailure()
        {
            // 1. Dry run cancels scope, never commits scope
            var txDry = new FakeTxHandle();
            var scopeDry = new FakeEditScopeHandle();
            ToolResult dryRes = TransactionLifecycle.RunInEditScope(
                new FakeHost(txDry), scopeDry, "ZG: create stairs", dryRun: true,
                (sid, w) => ToolResult.Ok("preview", new JObject { ["stairsId"] = sid }));

            Assert.True(dryRes.IsOk);
            Assert.True((bool)dryRes.Data["dryRun"]);
            Assert.True(scopeDry.Cancelled);
            Assert.False(scopeDry.Committed);
            Assert.True(scopeDry.Disposed);

            // 2. Inner failure cancels scope
            var txFail = new FakeTxHandle { CommitResult = "RolledBack" };
            txFail.Errors.Add(new CapturedFailure(true, "Invalid stair run", new long[] { 55 }));
            var scopeInnerFail = new FakeEditScopeHandle();
            ToolResult innerFailRes = TransactionLifecycle.RunInEditScope(
                new FakeHost(txFail), scopeInnerFail, "ZG: create stairs", dryRun: false,
                (sid, w) => ToolResult.Ok("ok"));

            Assert.False(innerFailRes.IsOk);
            Assert.Equal("REVIT_FAILURE", innerFailRes.Code);
            Assert.True(scopeInnerFail.Cancelled);
            Assert.False(scopeInnerFail.Committed);

            // 3. Scope commit failure returns REVIT_FAILURE and cancels active scope
            var txOk = new FakeTxHandle();
            var scopeCommitFail = new FakeEditScopeHandle { CommitResult = "RolledBack" };
            scopeCommitFail.Errors.Add(new CapturedFailure(true, "Stair top does not reach top level", new long[] { 77 }));
            ToolResult scopeFailRes = TransactionLifecycle.RunInEditScope(
                new FakeHost(txOk), scopeCommitFail, "ZG: create stairs", dryRun: false,
                (sid, w) => ToolResult.Ok("ok"));

            Assert.False(scopeFailRes.IsOk);
            Assert.Equal("REVIT_FAILURE", scopeFailRes.Code);
            Assert.Contains("top level", scopeFailRes.Message);
        }

        // =====================================================================
        // 4. tee_into geometry (foot projection, angle check, end/fitting clearance)
        // =====================================================================

        [Fact]
        public void TeePlan_FromBranchPoint_ComputesPerpendicularFootAndRejectsNearEndsOrFittings()
        {
            var h0 = new Vec3Mm(0, 0, 2800);
            var h1 = new Vec3Mm(8000, 0, 2800);

            // Clean mid-header tee
            Assert.True(MepMath.TryPlanTeeFromPoint(h0, h1, 100, false, false, new Vec3Mm(4000, 3000, 2800), 100, out TeePlanResult ok, out string err), err);
            Assert.Equal(4000.0, ok.FootPointMm.X, 2);
            Assert.Equal(0.0, ok.FootPointMm.Y, 2);
            Assert.Equal(90.0, ok.BranchAngleDeg, 2);

            // Too close to header start (50 mm free length) -> refused with free length reported
            Assert.False(MepMath.TryPlanTeeFromPoint(h0, h1, 100, false, false, new Vec3Mm(50, 3000, 2800), 100, out _, out string nearErr));
            Assert.Contains("50", nearErr);
            Assert.Contains("free", nearErr, StringComparison.OrdinalIgnoreCase);

            // Near end WITH existing fitting requires more room (e.g. 170 mm passes without fitting, fails with fitting)
            Assert.True(MepMath.TryPlanTeeFromPoint(h0, h1, 100, startHasFitting: false, endHasFitting: false, new Vec3Mm(170, 3000, 2800), 100, out _, out _));
            Assert.False(MepMath.TryPlanTeeFromPoint(h0, h1, 100, startHasFitting: true, endHasFitting: false, new Vec3Mm(170, 3000, 2800), 100, out _, out string fitErr));
            Assert.Contains("170", fitErr);
            Assert.Contains("fitting", fitErr, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void TeePlan_FromExistingBranch_Enforces90DegAndCoplanarity()
        {
            var h0 = new Vec3Mm(0, 0, 2800);
            var h1 = new Vec3Mm(8000, 0, 2800);

            // Existing perpendicular branch meeting at (4000, 0, 2800) -> succeeds
            Assert.True(MepMath.TryPlanTeeFromBranch(
                h0, h1, 100, false, false,
                branchNearEndMm: new Vec3Mm(4000, 0, 2800),
                branchFarEndMm: new Vec3Mm(4000, 4000, 2800),
                branchSizeMm: 100,
                out TeePlanResult ok,
                out string err), err);
            Assert.Equal(4000.0, ok.FootPointMm.X, 2);
            Assert.Equal(90.0, ok.BranchAngleDeg, 2);

            // 45-degree branch -> rejected with clear angle error
            Assert.False(MepMath.TryPlanTeeFromBranch(
                h0, h1, 100, false, false,
                branchNearEndMm: new Vec3Mm(4000, 0, 2800),
                branchFarEndMm: new Vec3Mm(6000, 2000, 2800),
                branchSizeMm: 100,
                out _,
                out string angErr));
            Assert.Contains("90", angErr);
            Assert.Contains("45", angErr);

            // Non-coplanar branch 200 mm above header -> rejected
            Assert.False(MepMath.TryPlanTeeFromBranch(
                h0, h1, 100, false, false,
                branchNearEndMm: new Vec3Mm(4000, 0, 3000),
                branchFarEndMm: new Vec3Mm(4000, 4000, 3000),
                branchSizeMm: 100,
                out _,
                out string skewErr));
            Assert.Contains("200", skewErr);
        }

        // =====================================================================
        // 5. assign_circuit validation
        // =====================================================================

        [Fact]
        public void ElectricalCircuitValidator_ReportsPerElementErrorsForMissingConnectorAlreadyCircuitedAndVoltageMismatch()
        {
            Assert.True(ElectricalCircuitValidator.TryNormalizeSystemType(null, out string defSys, out _));
            Assert.Equal("PowerCircuit", defSys);
            Assert.True(ElectricalCircuitValidator.TryNormalizeSystemType("Power", out string pwrSys, out _));
            Assert.Equal("PowerCircuit", pwrSys);
            Assert.False(ElectricalCircuitValidator.TryNormalizeSystemType("Plumbing", out _, out _));

            var panel = new CircuitPanelInfo(
                panelId: 50,
                name: "LP-1",
                hasDistributionSystem: true,
                distributionSystemName: "120/208V Wye",
                allowedVoltagesV: new[] { 120.0, 208.0 });

            var elements = new[]
            {
                // Valid 120V Power
                new CircuitElementInfo(1, "Receptacle A", new[] { new ElectricalConnectorInfo("PowerCircuit", false, false, 120.0, 1) }),
                // No electrical connector
                new CircuitElementInfo(2, "Plain Wall", Array.Empty<ElectricalConnectorInfo>()),
                // Already on a circuit
                new CircuitElementInfo(3, "Receptacle B", new[] { new ElectricalConnectorInfo("PowerCircuit", true, true, 120.0, 1) }),
                // Wrong voltage (277V on 120/208V panel)
                new CircuitElementInfo(4, "HighBay Light", new[] { new ElectricalConnectorInfo("PowerCircuit", false, false, 277.0, 1) })
            };

            bool ok = ElectricalCircuitValidator.Validate(elements, "PowerCircuit", panel, out ToolResult err);
            Assert.False(ok);
            Assert.NotNull(err);
            var errs = err.Data["errors"] as JArray;
            Assert.NotNull(errs);
            Assert.Equal(3, errs.Count);
            Assert.Contains(errs, e => (long)e["elementId"] == 2);
            Assert.Contains(errs, e => (long)e["elementId"] == 3 && ((string)e["reason"]).IndexOf("circuit", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.Contains(errs, e => (long)e["elementId"] == 4 && ((string)e["reason"]).Contains("277"));
        }

        [Fact]
        public void ElectricalCircuitValidator_RejectsMixedVoltagesAcrossElementsEvenWithoutPanel()
        {
            var elements = new[]
            {
                new CircuitElementInfo(10, "Device 120V", new[] { new ElectricalConnectorInfo("PowerCircuit", false, false, 120.0, 1) }),
                new CircuitElementInfo(11, "Device 277V", new[] { new ElectricalConnectorInfo("PowerCircuit", false, false, 277.0, 1) })
            };

            bool ok = ElectricalCircuitValidator.Validate(elements, "PowerCircuit", panel: null, out ToolResult err);
            Assert.False(ok);
            Assert.Contains("277", err.Message);
            Assert.Contains("120", err.Message);
        }

        // =====================================================================
        // 6. route_between must not double back + suggests opposite open connector
        // =====================================================================

        [Fact]
        public void RouteBetween_RefusesDoubleBackOnStartOrEndAndSuggestsOppositeOpenConnector()
        {
            var size100 = new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = 100.0 };

            // Start stub runs along X from 0..2000; caller picked connector 0 at (0,0,2800) facing (-1,0,0),
            // while connector 1 at (2000,0,2800) is open facing (+1,0,0). Target is at (8000,0,2800).
            var startOtherOpen = new[] { new OpenConnectorInfo(1, new Vec3Mm(1, 0, 0)) };

            bool okStart = MepMath.TryPlanOrthogonalRoute(
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(8000, 0, 2800),
                "xy_first",
                50,
                null,
                out _,
                out string startErr,
                size: size100,
                startDirection: new Vec3Mm(-1, 0, 0),
                endDirection: new Vec3Mm(-1, 0, 0),
                startOtherOpenConnectors: startOtherOpen);

            Assert.False(okStart);
            Assert.Contains("double", startErr, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("connector 1", startErr, StringComparison.OrdinalIgnoreCase);

            // End stub runs along X from 8000..10000; caller picked connector 1 at (10000,0,2800) facing (+1,0,0),
            // while connector 0 at (8000,0,2800) is open facing (-1,0,0).
            var endOtherOpen = new[] { new OpenConnectorInfo(0, new Vec3Mm(-1, 0, 0)) };

            bool okEnd = MepMath.TryPlanOrthogonalRoute(
                new Vec3Mm(2000, 0, 2800),
                new Vec3Mm(10000, 0, 2800),
                "xy_first",
                50,
                null,
                out _,
                out string endErr,
                size: size100,
                startDirection: new Vec3Mm(1, 0, 0),
                endDirection: new Vec3Mm(1, 0, 0),
                endOtherOpenConnectors: endOtherOpen);

            Assert.False(okEnd);
            Assert.Contains("double", endErr, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("connector 0", endErr, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void RouteBetween_MultiLegPicksNonDoublingBackCandidateWhenAvailable()
        {
            var size100 = new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = 100.0 };

            // Start at (0,0,2800) facing (-1,0,0), end at (3000,2000,2800) facing (-1,0,0).
            // x_y_z would start going +X (180 deg double back!); y_x_z starts going +Y (90 deg turn) then +X (0 deg into end).
            bool ok = MepMath.TryPlanOrthogonalRoute(
                new Vec3Mm(0, 0, 2800),
                new Vec3Mm(3000, 2000, 2800),
                "xy_first",
                50,
                null,
                out OrthogonalRoutePlan plan,
                out string err,
                size: size100,
                startDirection: new Vec3Mm(-1, 0, 0),
                endDirection: new Vec3Mm(-1, 0, 0));

            Assert.True(ok, err);
            Assert.Equal("xy_first_y_x_z", plan.Strategy);
        }

        // =====================================================================
        // New tools permissions check
        // =====================================================================

        [Fact]
        public void NewModelingTools_HaveModelPermissionAndSchemas()
        {
            Assert.Equal("create_stairs", Z2ToolSchemas.CreateStairs.Name);
            Assert.Equal(PermissionProfile.Model, Z2ToolSchemas.CreateStairs.RequiredPermission);

            Assert.Equal("tee_into", Z3ToolSchemas.TeeInto.Name);
            Assert.Equal(PermissionProfile.Model, Z3ToolSchemas.TeeInto.RequiredPermission);

            Assert.Equal("assign_circuit", Z3ToolSchemas.AssignCircuit.Name);
            Assert.Equal(PermissionProfile.Model, Z3ToolSchemas.AssignCircuit.RequiredPermission);
        }

        // =====================================================================
        // Fakes for EditScope lifecycle tests
        // =====================================================================

        private sealed class FakeTxHandle : ITransactionHandle
        {
            public bool IsStarted { get; private set; }
            public string CommitResult { get; set; } = "Committed";
            public List<CapturedFailure> Errors { get; } = new List<CapturedFailure>();
            public List<string> Warnings { get; } = new List<string>();
            public IReadOnlyList<CapturedFailure> CapturedErrors => Errors;
            public IReadOnlyList<string> CapturedWarnings => Warnings;
            public string Start() { IsStarted = true; return "Started"; }
            public void ConfigureFailureHandling() { }
            public string Commit() { IsStarted = false; return CommitResult; }
            public string RollBack() { IsStarted = false; return "RolledBack"; }
            public void Dispose() { }
        }

        private sealed class FakeEditScopeHandle : IEditScopeHandle
        {
            public bool IsActive { get; private set; }
            public bool Committed { get; private set; }
            public bool Cancelled { get; private set; }
            public bool Disposed { get; private set; }
            public string CommitResult { get; set; } = "Committed";
            public List<CapturedFailure> Errors { get; } = new List<CapturedFailure>();
            public List<string> Warnings { get; } = new List<string>();
            public IReadOnlyList<CapturedFailure> CapturedErrors => Errors;
            public IReadOnlyList<string> CapturedWarnings => Warnings;

            public long Start()
            {
                IsActive = true;
                return 4242;
            }

            public string Commit()
            {
                IsActive = false;
                if (CommitResult == "Committed") Committed = true;
                return CommitResult;
            }

            public void Cancel()
            {
                IsActive = false;
                Cancelled = true;
            }

            public void Dispose()
            {
                Disposed = true;
            }
        }

        private sealed class FakeHost : ITransactionHost
        {
            private readonly ITransactionHandle _tx;
            public FakeHost(ITransactionHandle tx) => _tx = tx;
            public string DocumentTitle => "Test.rvt";
            public ITransactionHandle CreateTransaction(string transactionName) => _tx;
            public ITransactionGroupHandle CreateTransactionGroup(string groupName) => null;
        }
    }
}
