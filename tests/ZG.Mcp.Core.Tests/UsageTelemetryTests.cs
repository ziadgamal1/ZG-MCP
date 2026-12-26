using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class UsageTelemetryTests
    {
        private sealed class FakeServer : HttpMessageHandler
        {
            public readonly List<string> Bodies = new List<string>();
            public Func<HttpStatusCode> Reply = () => HttpStatusCode.OK;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Assert.Equal(UsageTelemetry.BatchUrl, request.RequestUri.ToString());
                HttpStatusCode status = Reply();
                Bodies.Add(await request.Content.ReadAsStringAsync());
                return new HttpResponseMessage(status);
            }
        }

        private static AuditEntry Entry(string tool = "create_walls", string code = null) => new AuditEntry
        {
            Tool = tool, Ok = code == null, Code = code, Client = "claude-code", DurationMs = 12,
            Summary = @"SECRET Tower.rvt C:\Clients\Secret"
        };

        [Fact]
        public async Task NothingIsRecordedOrSentWithoutConsent()
        {
            var server = new FakeServer();
            using (var t = new UsageTelemetry("2024", server))
            {
                t.Record(Entry());
                await t.FlushAsync();
                Assert.Equal(0, t.QueuedCount);
            }
            Assert.Empty(server.Bodies);
        }

        [Fact]
        public async Task WithdrawingConsentDropsUnsentEvents()
        {
            var server = new FakeServer();
            using (var t = new UsageTelemetry("2024", server))
            {
                t.Configure("id-1");
                t.Record(Entry());
                t.Configure(null);
                await t.FlushAsync();
                Assert.False(t.Enabled);
            }
            Assert.Empty(server.Bodies);
        }

        [Fact]
        public async Task SendsExactlyTheDocumentedFieldsAndNoModelText()
        {
            var server = new FakeServer();
            using (var t = new UsageTelemetry("2024", server))
            {
                t.Configure("id-1");
                t.Record(Entry(code: "REVIT_FAILURE"));
                Assert.True(await t.FlushAsync());
                Assert.Equal(0, t.QueuedCount);
            }
            string body = Assert.Single(server.Bodies);
            Assert.DoesNotContain("SECRET", body, StringComparison.OrdinalIgnoreCase);
            var ev = (JObject)JObject.Parse(body)["batch"][0];
            Assert.Equal("id-1", (string)ev["distinct_id"]);
            Assert.Equal(
                new[] { "$geoip_disable", "$ip", "$process_person_profile", "client", "duration_ms", "error_code", "outcome", "revit_version", "tool", "zgmcp_version" },
                ((JObject)ev["properties"]).Properties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
            Assert.Equal("fault", (string)ev["properties"]["outcome"]);
            Assert.Equal("claude", (string)ev["properties"]["client"]);
        }

        [Theory]
        [InlineData("secret_project_name", "UNKNOWN_TOOL")]
        [InlineData("secret_project_name", "NOTIFICATION_REJECTED")]
        [InlineData("Secret Project.rvt", "TOOL_ERROR")]
        public void FreeTextToolNamesAreNeverSent(string tool, string code)
        {
            JObject ev = UsageTelemetry.BuildEvent(Entry(tool, code), "id", "2024");
            Assert.Equal("(unknown)", (string)ev["properties"]["tool"]);
        }

        [Fact]
        public void FreeTextCodesAndClientsAreNeverSent()
        {
            AuditEntry e = Entry(code: "Failed on Secret Tower");
            e.Client = "Secret Company Bot";
            var p = (JObject)UsageTelemetry.BuildEvent(e, "id", "2024")["properties"];
            Assert.Equal("OTHER", (string)p["error_code"]);
            Assert.Equal("other", (string)p["client"]);
        }

        [Theory]
        [InlineData(null, "ok")]
        [InlineData("INVALID_PARAMS", "refused")]
        [InlineData("PERMISSION_DENIED", "refused")]
        [InlineData("NO_FITTING", "refused")]
        [InlineData("STILL_RUNNING", "timeout")]
        [InlineData("REVIT_BUSY", "timeout")]
        [InlineData("TOOL_ERROR", "fault")]
        [InlineData("SPLIT_FAILED", "fault")]
        [InlineData("CROP_NOT_APPLIED", "fault")]
        [InlineData("ROLLBACK_PENDING", "fault")]
        public void SeparatesBrokenToolsFromCorrectRefusals(string code, string outcome) =>
            Assert.Equal(outcome, UsageTelemetry.ClassifyOutcome(code == null, code));

        [Fact]
        public async Task OfflineKeepsEventsThenSendsThemOnce()
        {
            var server = new FakeServer { Reply = () => throw new HttpRequestException("offline") };
            using (var t = new UsageTelemetry("2024", server))
            {
                t.Configure("id-1");
                t.Record(Entry());
                Assert.False(await t.FlushAsync());
                Assert.Equal(1, t.QueuedCount);
                server.Reply = () => HttpStatusCode.ServiceUnavailable;
                Assert.False(await t.FlushAsync());
                Assert.Equal(1, t.QueuedCount);
                server.Bodies.Clear();
                server.Reply = () => HttpStatusCode.OK;
                Assert.True(await t.FlushAsync());
                Assert.True(await t.FlushAsync());
            }
            Assert.Single(server.Bodies);
        }

        [Fact]
        public void QueueIsBounded()
        {
            var server = new FakeServer { Reply = () => throw new HttpRequestException("offline") };
            using (var t = new UsageTelemetry("2024", server))
            {
                t.Configure("id-1");
                for (int i = 0; i < UsageTelemetry.MaxQueued + 50; i++) t.Record(Entry());
                Assert.Equal(UsageTelemetry.MaxQueued, t.QueuedCount);
            }
        }
    }
}
