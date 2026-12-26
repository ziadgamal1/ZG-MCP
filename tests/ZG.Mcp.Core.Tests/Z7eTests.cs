using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;
using ZG.Mcp.Core.Clients;
using ZG.Mcp.Shim;

namespace ZG.Mcp.Core.Tests
{
    public class Z7eTests
    {
        // =====================================================================
        // Blocker 1: Signal exception leaves a runnable write
        // =====================================================================

        [Fact]
        public async Task Blocker1_SignalWorkerThrows_WhileQueued_CancelsAtomicallyAndNeverRunsLater()
        {
            var dispatcher = new WorkQueueDispatcher<int>();
            int executed = 0;

            ToolResult res = await dispatcher.EnqueueAndWaitAsync(
                _ =>
                {
                    Interlocked.Increment(ref executed);
                    return ToolResult.Ok("ran");
                },
                TimeSpan.FromSeconds(1),
                CancellationToken.None,
                signalWorker: () => throw new InvalidOperationException("raise failed"));

            Assert.False(res.IsOk);
            Assert.Equal("REVIT_BUSY", res.Code);
            Assert.Contains("nothing was executed", res.Message + " " + res.Fix, StringComparison.OrdinalIgnoreCase);

            // A later drain must NEVER execute the cancelled work item.
            dispatcher.Drain(1);
            Assert.Equal(0, Volatile.Read(ref executed));
        }

        [Fact]
        public async Task Blocker1_SignalWorkerThrows_AfterDrainTookItem_FollowsNormalCompletionAndStillRunningPaths()
        {
            // Order A: Drain already picked up and finished the item before signalWorker throws.
            var dispatcherDone = new WorkQueueDispatcher<int>();
            int ranDone = 0;

            ToolResult doneRes = await dispatcherDone.EnqueueAndWaitAsync(
                ctx =>
                {
                    Interlocked.Increment(ref ranDone);
                    return ToolResult.Ok($"completed-{ctx}");
                },
                TimeSpan.FromSeconds(1),
                CancellationToken.None,
                signalWorker: () =>
                {
                    dispatcherDone.Drain(42);
                    throw new InvalidOperationException("raise threw after drain");
                });

            Assert.True(doneRes.IsOk);
            Assert.Equal("completed-42", doneRes.Summary);
            Assert.Equal(1, Volatile.Read(ref ranDone));

            // Order B: Drain already started the item (still running past timeout) before signalWorker throws.
            var dispatcherRunning = new WorkQueueDispatcher<int>();
            var started = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            Task drainTask = null;

            ToolResult stillRunningRes = await dispatcherRunning.EnqueueAndWaitAsync(
                ctx =>
                {
                    started.Set();
                    release.Wait(TimeSpan.FromSeconds(5));
                    return ToolResult.Ok($"late-{ctx}");
                },
                TimeSpan.FromMilliseconds(60),
                CancellationToken.None,
                signalWorker: () =>
                {
                    drainTask = Task.Run(() => dispatcherRunning.Drain(7));
                    Assert.True(started.Wait(TimeSpan.FromSeconds(2)));
                    throw new InvalidOperationException("raise threw while running");
                });

            Assert.False(stillRunningRes.IsOk);
            Assert.Equal("STILL_RUNNING", stillRunningRes.Code);
            string opId = (string)stillRunningRes.Data["operationId"];
            Assert.False(string.IsNullOrWhiteSpace(opId));

            release.Set();
            await drainTask;

            ToolResult poll = dispatcherRunning.GetOperationStatus(opId);
            Assert.True(poll.IsOk);
            Assert.Equal("done", (string)poll.Data["status"]);
            Assert.Equal("late-7", (string)poll.Data["result"]["summary"]);
        }

        // =====================================================================
        // Blocker 2: Slope across equipment & real height offset across fittings
        // =====================================================================

        [Fact]
        public void Blocker2_SlopeRunPlanner_JoinedPipesWithHeightOffset_KeepsRealHeightDifferenceAcrossFitting()
        {
            // Pipe 1: (0,0,0) -> (1000,0,0), Pipe 2: (1000,100,500) -> (2000,100,500), linked across a fitting.
            // At +10 permille (1%), Pipe 1 goes 0 -> 10 mm; the 500 mm height offset across the fitting is real
            // and must be preserved (Pipe 2 goes 510 -> 520 mm, NOT pulled down to 11 -> 21 mm).
            var pipes = new[]
            {
                new PipeSegmentInput(1, new Vec3Mm(0, 0, 0), new Vec3Mm(1000, 0, 0), connectedAtEndIds: new long[] { 2 }),
                new PipeSegmentInput(2, new Vec3Mm(1000, 100, 500), new Vec3Mm(2000, 100, 500), connectedAtStartIds: new long[] { 1 })
            };

            Assert.True(SlopeRunPlanner.TryPlan(pipes, slopePermille: 10.0, out List<SlopedPipeUpdate> plan, out ToolResult err));
            Assert.Null(err);
            Assert.Equal(2, plan.Count);

            SlopedPipeUpdate p1 = plan.Single(x => x.Id == 1);
            SlopedPipeUpdate p2 = plan.Single(x => x.Id == 2);
            Assert.Equal(0.0, p1.NewStartMm.Z, 3);
            Assert.Equal(10.0, p1.NewEndMm.Z, 3);
            Assert.Equal(510.0, p2.NewStartMm.Z, 3);
            Assert.Equal(520.0, p2.NewEndMm.Z, 3);
        }

        [Fact]
        public void Blocker2_RunTraversal_StopsAtEquipment_AllowsPipeFittingAccessoryAndDirectPipe()
        {
            // Graph:
            //   Pipe 10 -- Equip 100 (Other) -- Pipe 20
            //   Pipe 10 -- Fitting 200 (PipeFitting) -- Accessory 201 (PipeAccessory) -- Pipe 30 --(direct)-- Pipe 40
            var kinds = new Dictionary<long, MepRunOwnerKind>
            {
                [10] = MepRunOwnerKind.Pipe,
                [20] = MepRunOwnerKind.Pipe,
                [30] = MepRunOwnerKind.Pipe,
                [40] = MepRunOwnerKind.Pipe,
                [100] = MepRunOwnerKind.Other,
                [200] = MepRunOwnerKind.PipeFitting,
                [201] = MepRunOwnerKind.PipeAccessory
            };
            var edges = new Dictionary<long, long[]>
            {
                [10] = new long[] { 100, 200 },
                [100] = new long[] { 10, 20 },
                [20] = new long[] { 100 },
                [200] = new long[] { 10, 201 },
                [201] = new long[] { 200, 30 },
                [30] = new long[] { 201, 40 },
                [40] = new long[] { 30 }
            };

            var selected = new HashSet<long> { 10, 20, 30, 40 };

            // End of Pipe 10 connected to Equipment 100 MUST NOT reach Pipe 20
            List<long> acrossEquip = SlopeRunPlanner.FindConnectedSelectedPipesAtEnd(
                10, new long[] { 100 }, selected, id => kinds[id], id => edges[id]);
            Assert.Empty(acrossEquip);

            // End of Pipe 10 connected to PipeFitting 200 -> PipeAccessory 201 -> Pipe 30 MUST reach Pipe 30 (and not jump past 30 to 40)
            List<long> acrossFitAcc = SlopeRunPlanner.FindConnectedSelectedPipesAtEnd(
                10, new long[] { 200 }, selected, id => kinds[id], id => edges[id]);
            Assert.Equal(new long[] { 30 }, acrossFitAcc);

            // Direct pipe-to-pipe (Pipe 30 -> Pipe 40) MUST connect
            List<long> direct = SlopeRunPlanner.FindConnectedSelectedPipesAtEnd(
                30, new long[] { 40 }, selected, id => kinds[id], id => edges[id]);
            Assert.Equal(new long[] { 40 }, direct);

            // wholeRun starting at Pipe 10 walks 10 -> 200 -> 201 -> 30 -> 40, and STOPS at Equipment 100 (never includes Pipe 20!)
            List<long> wholeRun = SlopeRunPlanner.WalkConnectedCurveRun(
                10, MepRunOwnerKind.Pipe, 500, id => kinds[id], id => edges[id]);
            Assert.Equal(new long[] { 10, 30, 40 }, wholeRun);
            Assert.DoesNotContain(20L, wholeRun);

            // Verify Revit MepHelpers & Z3MepEditTools delegate to SlopeRunPlanner traversal (not WalkConnectedElements)
            string revitToolsDir = FindRevitToolsDir();
            string editSrc = File.ReadAllText(Path.Combine(revitToolsDir, "Z3MepEditTools.cs"));
            int sizeSlopeStart = editSrc.IndexOf("HandleSizeAndSlope(", StringComparison.Ordinal);
            int insulateStart = editSrc.IndexOf("HandleInsulate(", sizeSlopeStart, StringComparison.Ordinal);
            string sizeSlopeBody = editSrc.Substring(sizeSlopeStart, insulateStart - sizeSlopeStart);
            Assert.Contains("WalkMepCurveRun(", sizeSlopeBody);
            Assert.DoesNotContain("WalkConnectedElements(", sizeSlopeBody);
        }

        // =====================================================================
        // Blocker 3: Half a resize, size_and_slope allowPartial, creation size failure
        // =====================================================================

        [Fact]
        public void Blocker3_AtomicSingleElementResize_RollsBackBothDimensionsTogetherOnFailureOrMismatch()
        {
            // Case 1: Width changes 300 -> 400, Height refuses 250 -> SubTransaction rolls back BOTH so width stays 300.
            double width = 300.0;
            double height = 200.0;
            double savedW = width;
            double savedH = height;

            var subTx1 = new Z7eSubTxHandle(
                onStart: () => { savedW = width; savedH = height; },
                onRollBack: () => { width = savedW; height = savedH; });

            var dims1 = new[]
            {
                new ResizeDimensionOp("Width", 400.0, () => { width = 400.0; return (true, null); }, () => width),
                new ResizeDimensionOp("Height", 250.0, () => (false, "Parameter 'Height' is read-only."), () => height)
            };

            bool ok1 = MepResizeHelper.TryApplyDimensionsAtomically(
                () => subTx1, dims1, null, out string err1, out bool rbPending1, out _);

            Assert.False(ok1);
            Assert.False(rbPending1);
            Assert.True(subTx1.RolledBack);
            Assert.Contains("Height", err1);
            Assert.Equal(300.0, width, 3);
            Assert.Equal(200.0, height, 3);

            // Case 2: Both Set calls return true, but post-regenerate check sees Revit snapped Height back to 200 -> rolled back together!
            var subTx2 = new Z7eSubTxHandle(
                onStart: () => { savedW = width; savedH = height; },
                onRollBack: () => { width = savedW; height = savedH; });

            var dims2 = new[]
            {
                new ResizeDimensionOp("Width", 400.0, () => { width = 400.0; return (true, null); }, () => width),
                new ResizeDimensionOp("Height", 250.0, () => { height = 250.0; return (true, null); }, () => height)
            };

            bool ok2 = MepResizeHelper.TryApplyDimensionsAtomically(
                () => subTx2,
                dims2,
                afterApplyBeforeCheck: () => { height = 200.0; }, // simulates Revit reverting/clamping on Regenerate
                out string err2,
                out bool rbPending2,
                out _);

            Assert.False(ok2);
            Assert.False(rbPending2);
            Assert.True(subTx2.RolledBack);
            Assert.Contains("not applied", err2, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(300.0, width, 3);
            Assert.Equal(200.0, height, 3);

            // Case 3: SubTransaction rollback returns Pending -> flagged as rollbackUnconfirmed
            var subTx3 = new Z7eSubTxHandle { RollBackResult = "Pending" };
            bool ok3 = MepResizeHelper.TryApplyDimensionsAtomically(
                () => subTx3, dims1, null, out _, out bool rbPending3, out string rbStatus3);
            Assert.False(ok3);
            Assert.True(rbPending3);
            Assert.Equal("Pending", rbStatus3);
        }

        [Fact]
        public void Blocker3_SizeAndSlopeBatch_RollsBackAllByDefault_KeepsGoodWithAllowPartial()
        {
            var ids = new JArray(101, 102);
            var sizeErrors = new JArray { new JObject { ["id"] = 101, ["reason"] = "Height read-only" } };
            var slopeErrors = new JArray();

            // Default allowPartial: false -> error returned inside RunWrite -> outer transaction rolls back all
            var txAtomic = new Z7eTxHandle();
            ToolResult atomicRes = TransactionLifecycle.RunWrite(
                new Z7eTxHost(txAtomic, new Z7eTxGroupHandle()),
                "ZG: size/slope",
                dryRun: false,
                w => SizeSlopeBatchHelper.BuildResult(2, ids, sizedCount: 1, slopedCount: 0, slopePermille: null, sizeErrors, slopeErrors, allowPartial: false, warnings: w));

            Assert.False(atomicRes.IsOk);
            Assert.Equal("SIZE_SLOPE_FAILED", atomicRes.Code);
            Assert.Equal(0, (int)atomicRes.Data["sizedCount"]);
            Assert.Contains("rolled back", atomicRes.Fix, StringComparison.OrdinalIgnoreCase);

            // allowPartial: true -> commits the good segment (102) and reports warning + data.sizeErrors
            var txPartial = new Z7eTxHandle();
            ToolResult partialRes = TransactionLifecycle.RunWrite(
                new Z7eTxHost(txPartial, new Z7eTxGroupHandle()),
                "ZG: size/slope",
                dryRun: false,
                w => SizeSlopeBatchHelper.BuildResult(2, ids, sizedCount: 1, slopedCount: 0, slopePermille: null, sizeErrors, slopeErrors, allowPartial: true, warnings: w));

            Assert.True(partialRes.IsOk);
            Assert.Equal(1, (int)partialRes.Data["sizedCount"]);
            Assert.Single((JArray)partialRes.Data["sizeErrors"]);
            Assert.NotEmpty(partialRes.Warnings);
        }

        [Fact]
        public void Blocker3_SizeAndSlopeSchema_DeclaresAllowPartial()
        {
            var props = (JObject)Z3ToolSchemas.SizeAndSlope.InputSchema["properties"];
            Assert.Equal("boolean", (string)props["allowPartial"]?["type"]);
        }

        [Fact]
        public void Blocker3_CreationPaths_DoNotSilentlyDiscardSizeApplicationErrors()
        {
            string revitToolsDir = FindRevitToolsDir();
            string mepHelpersSrc = File.ReadAllText(Path.Combine(revitToolsDir, "MepHelpers.cs"));
            string createSrc = File.ReadAllText(Path.Combine(revitToolsDir, "Z3MepCreateTools.cs"));
            string analysisSrc = File.ReadAllText(Path.Combine(revitToolsDir, "Z3MepAnalysisTools.cs"));

            Assert.DoesNotContain(".ApplyCurveSize(", createSrc);
            Assert.DoesNotContain(".ApplyCurveSize(", analysisSrc);
            Assert.DoesNotContain("void ApplyCurveSize(", mepHelpersSrc);
            Assert.Contains("TryApplyCurveSize(", createSrc);
            Assert.Contains("TryApplyCurveSize(", analysisSrc);
        }

        // =====================================================================
        // Blocker 4: Alias comparison, exact integers, out-of-range, null aliases
        // =====================================================================

        [Fact]
        public async Task Blocker4_AliasComparison_RejectsFractionalAndNearEqualLargeIntegers_AcceptsExactWholeFloat()
        {
            JObject captured = null;
            McpServer server = CreateTestServer((_, args) => captured = args);

            // 1. Fractional alias ids:[12.0000000001] with elementIds:[12] MUST fail INVALID_PARAMS
            JObject fracResp = await CallRawJsonAsync(
                server,
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"delete_elements\",\"arguments\":{\"elementIds\":[12],\"ids\":[12.0000000001],\"dry_run\":false}}}");
            Assert.Null(captured);
            Assert.False((bool)fracResp["result"]["structuredContent"]["ok"]);
            Assert.Equal("INVALID_PARAMS", (string)fracResp["result"]["structuredContent"]["code"]);

            // 2. Distinct >2^53 integers 9007199254740992 vs 9007199254740993 MUST conflict
            JObject bigIntResp = await CallRawJsonAsync(
                server,
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"delete_elements\",\"arguments\":{\"elementIds\":[9007199254740992],\"ids\":[9007199254740993]}}}");
            Assert.Null(captured);
            Assert.False((bool)bigIntResp["result"]["structuredContent"]["ok"]);
            Assert.Equal("INVALID_PARAMS", (string)bigIntResp["result"]["structuredContent"]["code"]);

            // 3. Whole float 5.0 matches exact integer 5 and normalizes to integer 5
            JObject wholeResp = await CallRawJsonAsync(
                server,
                "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"delete_elements\",\"arguments\":{\"elementIds\":[5],\"ids\":[5.0]}}}");
            Assert.True((bool)wholeResp["result"]["structuredContent"]["ok"]);
            Assert.NotNull(captured);
            Assert.Equal(JTokenType.Integer, captured["elementIds"][0].Type);
            Assert.Equal(5L, captured["elementIds"][0].Value<long>());
        }

        [Fact]
        public async Task Blocker4_OutOfRangeNumbers_ReturnInvalidParamsOrInvalidId_NeverThrow()
        {
            McpServer server = CreateTestServer((_, __) => { });

            // 9223372036854775808.0 rounds to (double)long.MaxValue and previously threw OverflowException.
            JObject rawResp = await CallRawJsonAsync(
                server,
                "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"delete_elements\",\"arguments\":{\"elementIds\":[9223372036854775808.0]}}}");
            Assert.False((bool)rawResp["result"]["structuredContent"]["ok"]);
            Assert.Equal("INVALID_PARAMS", (string)rawResp["result"]["structuredContent"]["code"]);

            // An integer literal beyond 64 bits must say so, not "expected integer, got integer".
            JObject bigResp = await CallRawJsonAsync(
                server,
                "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"delete_elements\",\"arguments\":{\"elementIds\":[9223372036854775808]}}}");
            Assert.Equal("INVALID_PARAMS", (string)bigResp["result"]["structuredContent"]["code"]);
            Assert.Contains("64-bit range", (string)bigResp["result"]["structuredContent"]["message"]);

            // Also verify direct JValue(double) call to ToolArgumentValidator and ElementIdParser never throws.
            var doubleOverflowArgs = new JObject { ["elementIds"] = new JArray(new JValue(9223372036854775808.0)) };
            bool valid = ToolArgumentValidator.ValidateAndNormalize(
                doubleOverflowArgs,
                Z2ToolSchemas.DeleteElements.InputSchema,
                out _,
                out ToolResult valErr);
            Assert.False(valid);
            Assert.Equal("INVALID_PARAMS", valErr.Code);

            bool parsed = ElementIdParser.TryParse(
                new JArray(new JValue(9223372036854775808.0)),
                "elementIds",
                is64BitIds: true,
                out _,
                out _,
                out ToolResult idErr);
            Assert.False(parsed);
            Assert.Equal("INVALID_ID", idErr.Code);
        }

        [Fact]
        public async Task Blocker4_NullInEitherAliasSpelling_MeansNotGiven()
        {
            JObject captured = null;
            McpServer server = CreateTestServer((_, args) => captured = args);

            // dry_run: null, dryRun: true -> dry_run = true
            JObject r1 = await CallRawJsonAsync(
                server,
                "{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"tools/call\",\"params\":{\"name\":\"delete_elements\",\"arguments\":{\"elementIds\":[12],\"dry_run\":null,\"dryRun\":true}}}");
            Assert.True((bool)r1["result"]["structuredContent"]["ok"]);
            Assert.True((bool)captured["dry_run"]);

            // dry_run: true, dryRun: null -> dry_run = true
            captured = null;
            JObject r2 = await CallRawJsonAsync(
                server,
                "{\"jsonrpc\":\"2.0\",\"id\":11,\"method\":\"tools/call\",\"params\":{\"name\":\"delete_elements\",\"arguments\":{\"elementIds\":[12],\"dry_run\":true,\"dryRun\":null}}}");
            Assert.True((bool)r2["result"]["structuredContent"]["ok"]);
            Assert.True((bool)captured["dry_run"]);

            // elementIds: null, ids: [12] -> elementIds = [12]
            captured = null;
            JObject r3 = await CallRawJsonAsync(
                server,
                "{\"jsonrpc\":\"2.0\",\"id\":12,\"method\":\"tools/call\",\"params\":{\"name\":\"delete_elements\",\"arguments\":{\"elementIds\":null,\"ids\":[12]}}}");
            Assert.True((bool)r3["result"]["structuredContent"]["ok"]);
            Assert.Equal(12L, captured["elementIds"][0].Value<long>());

            // elementIds: [12], ids: null -> elementIds = [12]
            captured = null;
            JObject r4 = await CallRawJsonAsync(
                server,
                "{\"jsonrpc\":\"2.0\",\"id\":13,\"method\":\"tools/call\",\"params\":{\"name\":\"delete_elements\",\"arguments\":{\"elementIds\":[12],\"ids\":null}}}");
            Assert.True((bool)r4["result"]["structuredContent"]["ok"]);
            Assert.Equal(12L, captured["elementIds"][0].Value<long>());

            // Both null -> required elementIds missing -> INVALID_PARAMS
            captured = null;
            JObject r5 = await CallRawJsonAsync(
                server,
                "{\"jsonrpc\":\"2.0\",\"id\":14,\"method\":\"tools/call\",\"params\":{\"name\":\"delete_elements\",\"arguments\":{\"elementIds\":null,\"ids\":null}}}");
            Assert.Null(captured);
            Assert.False((bool)r5["result"]["structuredContent"]["ok"]);
            Assert.Equal("INVALID_PARAMS", (string)r5["result"]["structuredContent"]["code"]);
        }

        // =====================================================================
        // Blocker 5: Unconfirmed rollback -> ROLLBACK_PENDING, no pre-rollback reassurance
        // =====================================================================

        [Fact]
        public void Blocker5_UnconfirmedRollback_SetParametersAndPurge_ReturnRollbackPendingWithoutFalseReassurance()
        {
            var succeeded = new JArray { new JObject { ["id"] = 1, ["name"] = "Comments", ["value"] = "ok" } };
            var errors = new JArray { new JObject { ["id"] = 2, ["name"] = "Area", ["code"] = "READ_ONLY", ["message"] = "Read-only." } };

            // Before any rollback is confirmed, helper error text MUST NOT claim rolled back or nothing was changed.
            ToolResult preRollbackParam = ParameterBatchHelper.BuildResult(2, succeeded, errors, allowPartial: false, warnings: new List<string>());
            Assert.DoesNotContain("nothing was changed", preRollbackParam.Message + " " + preRollbackParam.Fix, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("rolled back", preRollbackParam.Message + " " + preRollbackParam.Fix, StringComparison.OrdinalIgnoreCase);

            var unexpected = new[] { new PurgeDeletedElementInfo(99, false, false, false, "Door Tags: Tag 1") };
            ToolResult preRollbackPurge = PurgeSafetyHelper.BuildInUseError(unexpected);
            Assert.DoesNotContain("nothing was", preRollbackPurge.Message + " " + preRollbackPurge.Fix, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("rolled back", preRollbackPurge.Message + " " + preRollbackPurge.Fix, StringComparison.OrdinalIgnoreCase);

            // Transaction RollBack returns Pending -> ROLLBACK_PENDING (outcome unknown, check model, do not retry).
            var pendingTx = new Z7eTxHandle { RollBackResult = "Pending" };
            var host = new Z7eTxHost(pendingTx, new Z7eTxGroupHandle());
            ToolResult res = TransactionLifecycle.RunWrite(
                host,
                "ZG: set parameters",
                dryRun: false,
                w => ParameterBatchHelper.BuildResult(2, succeeded, errors, allowPartial: false, warnings: w));

            Assert.False(res.IsOk);
            Assert.Equal("ROLLBACK_PENDING", res.Code);
            string combined = res.Message + " " + res.Fix;
            Assert.Contains("unknown", combined, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("check", combined, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("not retry", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("nothing was changed", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("rolled back", combined, StringComparison.OrdinalIgnoreCase);

            // Same for dry-run group rollback returning Pending/Error.
            var pendingGroup = new Z7eTxGroupHandle { RollBackResult = "Pending" };
            var dryHost = new Z7eTxHost(new Z7eTxHandle(), pendingGroup);
            ToolResult dryRes = TransactionLifecycle.RunWrite(dryHost, "ZG: dry", dryRun: true, _ => ToolResult.Ok("preview"));
            Assert.False(dryRes.IsOk);
            Assert.Equal("ROLLBACK_PENDING", dryRes.Code);
            Assert.DoesNotContain("nothing was changed", dryRes.Message + " " + dryRes.Fix, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Blocker5_ScratchRunRolledBack_ReturnsRollbackPendingWhenNotConfirmed()
        {
            // 1. Action succeeds, but scratch RollBack returns Pending -> ROLLBACK_PENDING
            var pendingTx = new Z7eTxHandle { RollBackResult = "Pending" };
            ToolResult res1 = TransactionLifecycle.RunRolledBack(
                new Z7eTxHost(pendingTx, new Z7eTxGroupHandle()),
                "ZG: view capture temporary graphics",
                _ => { });
            Assert.NotNull(res1);
            Assert.Equal("ROLLBACK_PENDING", res1.Code);
            Assert.DoesNotContain("nothing was changed", res1.Message + " " + res1.Fix, StringComparison.OrdinalIgnoreCase);

            // 2. Action throws AND scratch RollBack returns Pending -> returns ROLLBACK_PENDING (does not mask as action error)
            var pendingTxOnEx = new Z7eTxHandle { RollBackResult = "Pending" };
            ToolResult res2 = TransactionLifecycle.RunRolledBack(
                new Z7eTxHost(pendingTxOnEx, new Z7eTxGroupHandle()),
                "ZG: IFC export",
                _ => throw new InvalidOperationException("export crash"));
            Assert.NotNull(res2);
            Assert.Equal("ROLLBACK_PENDING", res2.Code);

            // 3. Action succeeds AND RollBack confirms RolledBack -> null (clean)
            var okTx = new Z7eTxHandle { RollBackResult = "RolledBack" };
            ToolResult res3 = TransactionLifecycle.RunRolledBack(
                new Z7eTxHost(okTx, new Z7eTxGroupHandle()),
                "ZG: view capture temporary graphics",
                _ => { });
            Assert.Null(res3);
        }

        [Fact]
        public void Blocker5_StairsEditScope_UnconfirmedInnerRollbackOrFailedCancel_ReturnsRollbackPending()
        {
            // 1. Inner tx RollBack returns Pending when action fails
            var pendingInnerTx = new Z7eTxHandle { RollBackResult = "Pending" };
            var scope1 = new Z7eEditScopeHandle();
            ToolResult r1 = TransactionLifecycle.RunInEditScope(
                new Z7eTxHost(pendingInnerTx, new Z7eTxGroupHandle()),
                scope1,
                "ZG: create stairs",
                dryRun: false,
                (_, __) => ToolResult.Error("INVALID_GEOMETRY", "Bad stair run.", "Fix run points."));
            Assert.False(r1.IsOk);
            Assert.Equal("ROLLBACK_PENDING", r1.Code);
            Assert.DoesNotContain("nothing was changed", r1.Message + " " + r1.Fix, StringComparison.OrdinalIgnoreCase);

            // 2. Scope Cancel leaves scope still active during dry_run -> ROLLBACK_PENDING (never dry-run Ok!)
            var scopeStuck = new Z7eEditScopeHandle { LeaveActiveOnCancel = true };
            ToolResult r2 = TransactionLifecycle.RunInEditScope(
                new Z7eTxHost(new Z7eTxHandle(), new Z7eTxGroupHandle()),
                scopeStuck,
                "ZG: create stairs",
                dryRun: true,
                (sid, _) => ToolResult.Ok("preview", new JObject { ["stairsId"] = sid }));
            Assert.False(r2.IsOk);
            Assert.Equal("ROLLBACK_PENDING", r2.Code);

            // 3. Scope Cancel throws after action throws -> ROLLBACK_PENDING, no "nothing was changed"
            var scopeCancelThrows = new Z7eEditScopeHandle { ThrowOnCancel = true };
            ToolResult r3 = TransactionLifecycle.RunInEditScope(
                new Z7eTxHost(new Z7eTxHandle(), new Z7eTxGroupHandle()),
                scopeCancelThrows,
                "ZG: create stairs",
                dryRun: false,
                (_, __) => throw new InvalidOperationException("boom"));
            Assert.False(r3.IsOk);
            Assert.Equal("ROLLBACK_PENDING", r3.Code);
            Assert.DoesNotContain("nothing was changed", r3.Message + " " + r3.Fix, StringComparison.OrdinalIgnoreCase);
        }

        // =====================================================================
        // Blocker 6: Timestamps (DateParseHandling.None) & big-integer precision
        // =====================================================================

        [Fact]
        public async Task Blocker6_IsoTimestampString_PassesThroughShimAndMcpServerAsExactString()
        {
            const string isoTimestamp = "2026-12-26T12:00:00Z";
            JObject captured = null;
            McpServer server = CreateTestServer((_, args) => captured = args);

            string tempSessions = Path.Combine(Path.GetTempPath(), "zg-mcp-z7e-sess-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempSessions);
            try
            {
                int myPid = System.Diagnostics.Process.GetCurrentProcess().Id;
                SessionStore.WriteSession(new SessionInfo
                {
                    Pid = myPid,
                    RevitVersion = "2024",
                    Port = 54321,
                    Token = "test-token",
                    StartedUtc = isoTimestamp
                }, tempSessions);

                // Verify SessionStore read preserves exact ISO string
                SessionInfo readBack = SessionStore.TryReadSession(SessionStore.GetSessionFilePath(myPid, tempSessions));
                Assert.NotNull(readBack);
                Assert.Equal(isoTimestamp, readBack.StartedUtc);

                // Pipe real JSON-RPC line through real ShimRunner -> HttpMessageHandler -> real McpServer.HandleJsonAsync
                using var httpClient = new HttpClient(new InMemoryServerHandler(server, myPid, isoTimestamp));
                var shim = new ShimRunner(httpClient, isProcessAlive: _ => true);

                string requestLine =
                    "{\"jsonrpc\":\"2.0\",\"id\":77,\"method\":\"tools/call\",\"params\":{\"name\":\"set_parameters\",\"arguments\":{\"updates\":[{\"id\":12345,\"name\":\"Comments\",\"value\":\"" +
                    isoTimestamp + "\"}]}}}";

                using var stdin = new StringReader(requestLine + "\n");
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();

                int exitCode = await shim.RunAsync(
                    new ShimOptions { Pid = myPid, SessionsDir = tempSessions },
                    stdin,
                    stdout,
                    stderr);

                Assert.Equal(ShimRunner.ExitOk, exitCode);
                string responseLine = stdout.ToString().Trim();
                Assert.False(string.IsNullOrWhiteSpace(responseLine));

                JObject resp = JObject.Parse(responseLine);
                Assert.True((bool)resp["result"]["structuredContent"]["ok"], responseLine);
                Assert.NotNull(captured);
                JToken valTok = captured["updates"][0]["value"];
                Assert.Equal(JTokenType.String, valTok.Type);
                Assert.Equal(isoTimestamp, valTok.Value<string>());
            }
            finally
            {
                try { Directory.Delete(tempSessions, true); } catch { }
            }
        }

        [Fact]
        public async Task Blocker6_BigIntegerFloatAndUserConfigTimestamps_HaveNoDateOrFloatSurprises()
        {
            // 1. User config editor must not mutate ISO timestamp strings on round-trip
            const string origIso = "2026-12-26T12:00:00+02:00";
            string configIn = "{\n  \"lastUpdated\": \"" + origIso + "\",\n  \"mcpServers\": {}\n}\n";
            Assert.True(JsonConfigEditor.TryMerge(
                configIn,
                "mcpServers",
                "zg-mcp",
                "zg-mcp.exe",
                includeStdioType: false,
                out string configOut,
                out string err), err);
            Assert.Contains($"\"{origIso}\"", configOut);

            // 2. Float token 9007199254740993.0 must NOT round to 9007199254740992 and match elementIds:[9007199254740992]
            JObject captured = null;
            McpServer server = CreateTestServer((_, args) => captured = args);
            JObject resp = await CallRawJsonAsync(
                server,
                "{\"jsonrpc\":\"2.0\",\"id\":88,\"method\":\"tools/call\",\"params\":{\"name\":\"delete_elements\",\"arguments\":{\"elementIds\":[9007199254740992],\"ids\":[9007199254740993.0]}}}");
            Assert.Null(captured);
            Assert.False((bool)resp["result"]["structuredContent"]["ok"]);
            Assert.Equal("INVALID_PARAMS", (string)resp["result"]["structuredContent"]["code"]);
        }

        // =====================================================================
        // Small fixes: highlight_ids:[], X-Z-Y / Y-Z-X orthogonal orders, purge instance ElementId params
        // =====================================================================

        [Fact]
        public void Small1_ViewCapture_AllowsEmptyHighlightIdsArray()
        {
            string viewToolsSrc = File.ReadAllText(Path.Combine(FindRevitToolsDir(), "Z1ViewTools.cs"));
            Assert.DoesNotContain("'highlight_ids' was provided as an empty array", viewToolsSrc);
        }

        [Fact]
        public void Small2_OrthogonalPlanner_TriesXzyAndYzxOrders()
        {
            var size100 = new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = 100.0 };

            // Exact case from Z7T3 review: start (0,0,0) facing +X, end (95,95,2000) facing -Y, round 100 mm.
            // XYZ/YXZ/ZXY/ZYX all put two elbows on a 95 mm leg (< 100 mm floor); X-Z-Y needs only one per short leg.
            bool okXzy = MepMath.TryPlanOrthogonalRoute(
                startMm: new Vec3Mm(0, 0, 0),
                endMm: new Vec3Mm(95, 95, 2000),
                order: "xy_first",
                clearanceMm: 0.0,
                obstacles: null,
                out OrthogonalRoutePlan xzyPlan,
                out string xzyErr,
                size: size100,
                startDirection: new Vec3Mm(1, 0, 0),
                endDirection: new Vec3Mm(0, -1, 0));

            Assert.True(okXzy, xzyErr);
            Assert.Equal("x_z_y", xzyPlan.Strategy);

            // Symmetric Y-Z-X case: start (0,0,0) facing +Y, end (95,95,2000) facing -X.
            bool okYzx = MepMath.TryPlanOrthogonalRoute(
                startMm: new Vec3Mm(0, 0, 0),
                endMm: new Vec3Mm(95, 95, 2000),
                order: "xy_first",
                clearanceMm: 0.0,
                obstacles: null,
                out OrthogonalRoutePlan yzxPlan,
                out string yzxErr,
                size: size100,
                startDirection: new Vec3Mm(0, 1, 0),
                endDirection: new Vec3Mm(-1, 0, 0));

            Assert.True(okYzx, yzxErr);
            Assert.Equal("y_z_x", yzxPlan.Strategy);
        }

        [Fact]
        public void Small3_Purge_CollectsInstanceParameterElementIds()
        {
            // Core helper test: instance parameter ElementId reference marks type 777 as used
            HashSet<long> used = PurgeSafetyHelper.CollectUsedTypeIds(
                instanceTypeIds: new long[] { 100 },
                instanceSubComponentTypeIds: Array.Empty<long>(),
                instanceParameterElementIds: new long[] { 777 },
                elementTypeParameterElementIds: new long[] { 200 },
                routingPreferencePartIds: new long[] { 300 });
            Assert.Contains(777L, used);

            string familyToolsSrc = File.ReadAllText(Path.Combine(FindRevitToolsDir(), "Z6aFamilyTools.cs"));
            int nonTypeLoop = familyToolsSrc.IndexOf("WhereElementIsNotElementType()", StringComparison.Ordinal);
            int typeLoop = familyToolsSrc.IndexOf("WhereElementIsElementType()", StringComparison.Ordinal);
            Assert.True(nonTypeLoop >= 0 && typeLoop > nonTypeLoop);
            string nonTypeBlock = familyToolsSrc.Substring(nonTypeLoop, typeLoop - nonTypeLoop);
            Assert.Contains("el.Parameters", nonTypeBlock);
            Assert.Contains("StorageType.ElementId", nonTypeBlock);
        }

        // =====================================================================
        // Helpers & Fakes
        // =====================================================================

        private static McpServer CreateTestServer(Action<string, JObject> onCall)
        {
            var registry = new ToolRegistry();
            foreach (ToolSchemaSpec spec in new[] { Z2ToolSchemas.DeleteElements, Z2ToolSchemas.SetParameters })
            {
                ToolSchemaSpec local = spec;
                registry.Register(new ToolDefinition(
                    local.Name,
                    local.Description,
                    local.InputSchema,
                    local.RequiredPermission,
                    (args, _) =>
                    {
                        onCall?.Invoke(local.Name, (JObject)args.DeepClone());
                        return Task.FromResult(ToolResult.Ok("ok", new JObject { ["echo"] = args.DeepClone() }));
                    }));
            }
            return new McpServer(registry, () => PermissionProfile.Full);
        }

        private static async Task<JObject> CallRawJsonAsync(McpServer server, string rawJson)
        {
            string rawResp = await server.HandleJsonAsync(rawJson);
            return JObject.Parse(rawResp);
        }

        private static string FindRevitToolsDir()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                string candidate = Path.Combine(dir, "src", "ZG.Mcp.Revit", "Tools");
                if (Directory.Exists(candidate))
                    return candidate;
                dir = Path.GetDirectoryName(dir);
            }
            throw new DirectoryNotFoundException("Could not locate src/ZG.Mcp.Revit/Tools.");
        }

        private sealed class InMemoryServerHandler : HttpMessageHandler
        {
            private readonly McpServer _server;
            private readonly int _pid;
            private readonly string _startedUtc;

            public InMemoryServerHandler(McpServer server, int pid, string startedUtc)
            {
                _server = server;
                _pid = pid;
                _startedUtc = startedUtc;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri.AbsolutePath == "/health")
                {
                    var health = new JObject
                    {
                        ["ok"] = true,
                        ["pid"] = _pid,
                        ["revitVersion"] = "2024",
                        ["startedUtc"] = _startedUtc
                    };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(health.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json")
                    };
                }

                string body = await request.Content.ReadAsStringAsync(cancellationToken);
                string reply = await _server.HandleJsonAsync(body, "shim-test", cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(reply ?? string.Empty, Encoding.UTF8, "application/json")
                };
            }
        }

        private sealed class Z7eTxHandle : ITransactionHandle
        {
            public bool IsStarted { get; private set; }
            public string StartResult { get; set; } = "Started";
            public string CommitResult { get; set; } = "Committed";
            public string RollBackResult { get; set; } = "RolledBack";
            public bool ThrowOnRollBack { get; set; }
            public List<CapturedFailure> Errors { get; } = new List<CapturedFailure>();
            public List<string> Warnings { get; } = new List<string>();
            public IReadOnlyList<CapturedFailure> CapturedErrors => Errors;
            public IReadOnlyList<string> CapturedWarnings => Warnings;

            public string Start()
            {
                if (string.Equals(StartResult, "Started", StringComparison.OrdinalIgnoreCase))
                    IsStarted = true;
                return StartResult;
            }

            public void ConfigureFailureHandling() { }

            public string Commit()
            {
                IsStarted = false;
                return CommitResult;
            }

            public string RollBack()
            {
                if (ThrowOnRollBack)
                    throw new InvalidOperationException("rollback failed");
                if (string.Equals(RollBackResult, "RolledBack", StringComparison.OrdinalIgnoreCase))
                    IsStarted = false;
                return RollBackResult;
            }

            public void Dispose() { }
        }

        private sealed class Z7eTxGroupHandle : ITransactionGroupHandle
        {
            public bool IsStarted { get; private set; }
            public string StartResult { get; set; } = "Started";
            public string RollBackResult { get; set; } = "RolledBack";

            public string Start()
            {
                if (string.Equals(StartResult, "Started", StringComparison.OrdinalIgnoreCase))
                    IsStarted = true;
                return StartResult;
            }

            public string RollBack()
            {
                if (string.Equals(RollBackResult, "RolledBack", StringComparison.OrdinalIgnoreCase))
                    IsStarted = false;
                return RollBackResult;
            }

            public void Dispose() { }
        }

        private sealed class Z7eTxHost : ITransactionHost
        {
            private readonly ITransactionHandle _tx;
            private readonly ITransactionGroupHandle _tg;

            public Z7eTxHost(ITransactionHandle tx, ITransactionGroupHandle tg)
            {
                _tx = tx;
                _tg = tg;
            }

            public string DocumentTitle => "TestModel";
            public ITransactionHandle CreateTransaction(string transactionName) => _tx;
            public ITransactionGroupHandle CreateTransactionGroup(string groupName) => _tg;
        }

        private sealed class Z7eEditScopeHandle : IEditScopeHandle
        {
            public bool IsActive { get; private set; }
            public long StartReturnId { get; set; } = 1001;
            public string CommitResult { get; set; } = "Committed";
            public bool LeaveActiveOnCancel { get; set; }
            public bool ThrowOnCancel { get; set; }
            public List<CapturedFailure> Errors { get; } = new List<CapturedFailure>();
            public List<string> Warnings { get; } = new List<string>();
            public IReadOnlyList<CapturedFailure> CapturedErrors => Errors;
            public IReadOnlyList<string> CapturedWarnings => Warnings;

            public long Start()
            {
                if (StartReturnId > 0) IsActive = true;
                return StartReturnId;
            }

            public string Commit()
            {
                IsActive = false;
                return CommitResult;
            }

            public void Cancel()
            {
                if (ThrowOnCancel)
                    throw new InvalidOperationException("cancel failed");
                if (!LeaveActiveOnCancel)
                    IsActive = false;
            }

            public void Dispose() { }
        }

        private sealed class Z7eSubTxHandle : ISubTransactionHandle
        {
            private readonly Action _onStart;
            private readonly Action _onRollBack;

            public Z7eSubTxHandle(Action onStart = null, Action onRollBack = null)
            {
                _onStart = onStart;
                _onRollBack = onRollBack;
            }

            public bool IsStarted { get; private set; }
            public bool RolledBack { get; private set; }
            public string StartResult { get; set; } = "Started";
            public string CommitResult { get; set; } = "Committed";
            public string RollBackResult { get; set; } = "RolledBack";

            public string Start()
            {
                if (string.Equals(StartResult, "Started", StringComparison.OrdinalIgnoreCase))
                {
                    IsStarted = true;
                    _onStart?.Invoke();
                }
                return StartResult;
            }

            public string Commit()
            {
                IsStarted = false;
                return CommitResult;
            }

            public string RollBack()
            {
                RolledBack = true;
                if (string.Equals(RollBackResult, "RolledBack", StringComparison.OrdinalIgnoreCase))
                {
                    IsStarted = false;
                    _onRollBack?.Invoke();
                }
                return RollBackResult;
            }

            public void Dispose() { }
        }
    }
}
