using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class PaginationAndSizeCapTests
    {
        [Fact]
        public void Paginate_WalksAllPagesWithCursor()
        {
            var items = Enumerable.Range(1, 120).Select(i => new { id = i, name = $"Wall {i}" }).ToList();

            var p1 = Pagination.Paginate(items, offset: 0, limit: 50);
            Assert.Equal(120, p1.Total);
            Assert.Equal(50, p1.Returned);
            Assert.True(p1.HasMore);
            Assert.True(Pagination.TryParseCursor(p1.NextCursor, out int offset2));
            Assert.Equal(50, offset2);

            var p2 = Pagination.Paginate(items, offset: offset2, limit: 50);
            Assert.Equal(50, p2.Returned);
            Assert.True(p2.HasMore);
            Assert.True(Pagination.TryParseCursor(p2.NextCursor, out int offset3));
            Assert.Equal(100, offset3);

            var p3 = Pagination.Paginate(items, offset: offset3, limit: 50);
            Assert.Equal(20, p3.Returned);
            Assert.False(p3.HasMore);
            Assert.Null(p3.NextCursor);
        }

        [Fact]
        public void TryParseCursor_RejectsGarbage()
        {
            Assert.False(Pagination.TryParseCursor("not-a-valid-cursor!!", out _));
            Assert.False(Pagination.TryParseCursor("-5", out _));
            Assert.True(Pagination.TryParseCursor(null, out int zero));
            Assert.Equal(0, zero);
        }

        [Fact]
        public void Paginate_TrimsItemsToRespectSizeCap()
        {
            string filler = new string('x', 400);
            var items = Enumerable.Range(1, 50).Select(i => new { id = i, payload = filler }).ToList();

            var page = Pagination.Paginate(items, offset: 0, limit: 50, maxBytes: 4096);
            Assert.True(page.TruncatedBySize);
            Assert.True(page.Returned > 0 && page.Returned < 50);
            Assert.True(page.HasMore);
            Assert.True(Pagination.TryParseCursor(page.NextCursor, out int nextOffset));
            Assert.Equal(page.Returned, nextOffset);
        }

        [Fact]
        public void ResultSizer_CapsOversizedPayloadUnderLimit()
        {
            var bigList = new List<object>();
            for (int i = 0; i < 400; i++)
            {
                bigList.Add(new { name = $"Parameter_{i}", value = new string('A', 80), unit = "mm" });
            }

            ToolResult result = ToolResult.Ok("Big element", new { instanceParameters = bigList });
            JObject mcpResult = result.ToMcpCallResult(maxResultBytes: 4096);

            string text = (string)mcpResult["content"][0]["text"];
            int bytes = Encoding.UTF8.GetByteCount(text);
            Assert.True(bytes <= 4096, $"Expected <= 4096 bytes, got {bytes}");

            var parsed = JObject.Parse(text);
            Assert.True((bool)parsed["ok"]);
            Assert.NotEmpty((JArray)parsed["warnings"]);
        }
    }
}
