using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class AgentGuardrailTests
    {
        /// <summary>Three agents that each send the next call as soon as the last one is answered.</summary>
        [Fact]
        public void One_turn_on_the_Revit_thread_ends_while_agents_keep_sending()
        {
            var queue = new WorkQueueDispatcher<object>();
            int executed = 0;
            Func<object, ToolResult> work = null;
            work = _ =>
            {
                // 300 calls of 5 ms stand in for "never stops", so the old code fails instead of hanging the test run.
                if (Interlocked.Increment(ref executed) < 300)
                    _ = queue.EnqueueAndWaitAsync(work, TimeSpan.FromSeconds(30), CancellationToken.None, () => true);
                Thread.Sleep(5);
                return ToolResult.Ok("done");
            };
            for (int agent = 0; agent < 3; agent++)
                _ = queue.EnqueueAndWaitAsync(work, TimeSpan.FromSeconds(30), CancellationToken.None, () => true);

            queue.Drain(null);

            Assert.True(executed < 100, $"One turn ran {executed} calls without giving Revit control back.");
        }

        private static Task<ToolResult> Send(WorkQueueDispatcher<object> queue, string agent, Action run)
        {
            AgentScope.Current = agent;
            return queue.EnqueueAndWaitAsync(
                _ => { run(); return ToolResult.Ok("done"); },
                TimeSpan.FromSeconds(30), CancellationToken.None, () => true);
        }

        [Fact]
        public async Task Agents_take_turns_and_every_call_is_answered()
        {
            var queue = new WorkQueueDispatcher<object>();
            var order = new System.Collections.Generic.List<string>();
            var calls = new System.Collections.Generic.List<Task<ToolResult>>();
            for (int i = 0; i < 3; i++) calls.Add(Send(queue, "a", () => order.Add("a")));
            calls.Add(Send(queue, "b", () => order.Add("b")));
            calls.Add(Send(queue, "c", () => order.Add("c")));

            while (queue.Drain(null)) { }

            Assert.Equal(new[] { "a", "b", "c", "a", "a" }, order);
            foreach (ToolResult r in await Task.WhenAll(calls)) Assert.True(r.IsOk);
        }

        [Fact]
        public async Task One_agent_cannot_fill_the_queue_for_the_others()
        {
            var queue = new WorkQueueDispatcher<object>();
            int ran = 0;
            for (int i = 0; i < WorkQueueDispatcher<object>.MaxWaitingPerAgent; i++)
                _ = Send(queue, "greedy", () => ran++);

            ToolResult refused = await Send(queue, "greedy", () => ran++);
            Task<ToolResult> other = Send(queue, "other", () => ran++);
            while (queue.Drain(null)) { }

            Assert.Equal("QUEUE_FULL", refused.Code);
            Assert.True((await other).IsOk);
            Assert.Equal(WorkQueueDispatcher<object>.MaxWaitingPerAgent + 1, ran);
        }

        [Fact]
        public async Task Timed_out_calls_do_not_use_up_the_limit()
        {
            var queue = new WorkQueueDispatcher<object>();
            AgentScope.Current = "a";
            var old = new System.Collections.Generic.List<Task<ToolResult>>();
            for (int i = 0; i < WorkQueueDispatcher<object>.MaxWaitingPerAgent; i++)
                old.Add(queue.EnqueueAndWaitAsync(_ => ToolResult.Ok("late"), TimeSpan.FromMilliseconds(20), CancellationToken.None, () => true));
            foreach (ToolResult r in await Task.WhenAll(old)) Assert.Equal("REVIT_BUSY", r.Code);

            Task<ToolResult> next = Send(queue, "a", () => { });
            while (queue.Drain(null)) { }
            Assert.True((await next).IsOk);
        }

        [Fact]
        public async Task Stopping_cancels_waiting_calls_without_running_them()
        {
            var queue = new WorkQueueDispatcher<object>();
            bool ran = false;
            Task<ToolResult> call = Send(queue, "a", () => ran = true);

            Assert.Equal(1, queue.CancelWaiting());
            Assert.False(queue.Drain(null));
            Assert.Equal("SERVER_STOPPED", (await call).Code);
            Assert.False(ran);
        }

        [Fact]
        public void Agent_ids_are_header_safe_and_separate_sessions()
        {
            Assert.Equal("Claude-Code#1a2b", AgentScope.BuildId("Claude Code", "1a2b"));
            Assert.Equal("agent#1a2b", AgentScope.BuildId(null, "1a2b"));
            Assert.NotEqual(AgentScope.BuildId("codex", "1"), AgentScope.BuildId("codex", "2"));
        }

        private static async Task<string> Edit(McpServer server, string agent, string tool, string args)
        {
            string reply = await server.HandleJsonAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + args + "}}", agent);
            return reply.Contains("ELEMENT_IN_USE") ? "IN_USE" : reply.Contains("BOOM") ? "FAILED" : "OK";
        }

        private static McpServer EditServer()
        {
            var registry = new ToolRegistry();
            void Tool(string name, PermissionProfile permission, Func<ToolResult> run) => registry.Register(new ToolDefinition(
                name, name,
                Newtonsoft.Json.Linq.JObject.Parse("{\"type\":\"object\",\"properties\":{\"elementIds\":{\"type\":\"array\",\"items\":{\"type\":\"integer\"}},\"dry_run\":{\"type\":\"boolean\"}}}"),
                permission, (a, c) => Task.FromResult(run())));
            Tool("move", PermissionProfile.Model, () => ToolResult.Ok("moved"));
            Tool("fail", PermissionProfile.Model, () => ToolResult.Error("BOOM", "no", "no"));
            Tool("read", PermissionProfile.ReadOnly, () => ToolResult.Ok("read"));
            return new McpServer(registry, () => PermissionProfile.Full);
        }

        [Fact]
        public async Task Two_agents_cannot_edit_the_same_element_at_once()
        {
            McpServer server = EditServer();
            Assert.Equal("OK", await Edit(server, "a", "move", "{\"elementIds\":[1,2]}"));
            Assert.Equal("OK", await Edit(server, "a", "move", "{\"elementIds\":[2]}"));
            Assert.Equal("IN_USE", await Edit(server, "b", "move", "{\"elementIds\":[2,3]}"));
            Assert.Equal("OK", await Edit(server, "b", "read", "{\"elementIds\":[2]}"));
            Assert.Equal("OK", await Edit(server, "b", "move", "{\"elementIds\":[2],\"dry_run\":true}"));
            Assert.Equal("OK", await Edit(server, "c", "move", "{\"elementIds\":[3]}")); // b's refused call reserved nothing
        }

        [Fact]
        public async Task A_failed_edit_does_not_keep_its_elements()
        {
            McpServer server = EditServer();
            Assert.Equal("FAILED", await Edit(server, "a", "fail", "{\"elementIds\":[7]}"));
            Assert.Equal("OK", await Edit(server, "b", "move", "{\"elementIds\":[7]}"));
        }

        [Fact]
        public void A_reservation_ends_after_its_time()
        {
            DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var leases = new ElementLeases(() => now);
            Assert.Null(leases.TryClaim("a", new long[] { 5 }, out _));
            Assert.Equal("ELEMENT_IN_USE", leases.TryClaim("b", new long[] { 5 }, out _).Code);
            now += ElementLeases.Duration;
            Assert.Null(leases.TryClaim("b", new long[] { 5 }, out _));
        }
    }
}
