using System;
using System.IO;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class UnitsAndJournalTests
    {
        [Fact]
        public void UnitConverter_FeetAndMm_RoundTrips()
        {
            Assert.Equal(304.8, UnitConverter.FeetToMm(1.0));
            Assert.Equal(3048.0, UnitConverter.FeetToMm(10.0));
            Assert.Equal(1.0, UnitConverter.MmToFeet(304.8), precision: 9);

            double[] pt = UnitConverter.PointFeetToMm(1.0, 2.0, 0.5);
            Assert.Equal(new[] { 304.8, 609.6, 152.4 }, pt);

            Assert.Equal(90.0, UnitConverter.RadiansToDegrees(Math.PI / 2.0));
            Assert.Equal(Math.PI, UnitConverter.DegreesToRadians(180.0), precision: 9);
        }

        [Fact]
        public void AuditJournal_AppendsValidJsonLines()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"zg-mcp-journal-{Guid.NewGuid():N}.jsonl");
            try
            {
                var journal = new AuditJournal(tempFile);
                journal.Write(new AuditEntry
                {
                    Client = "claude-code",
                    Tool = "revit_status",
                    Ok = true,
                    DurationMs = 14,
                    Summary = "Revit 2024"
                });

                string[] lines = File.ReadAllLines(tempFile);
                Assert.Single(lines);

                var obj = JObject.Parse(lines[0]);
                Assert.Equal("claude-code", (string)obj["client"]);
                Assert.Equal("revit_status", (string)obj["tool"]);
                Assert.True((bool)obj["ok"]);
                Assert.Equal(14, (long)obj["durationMs"]);
                Assert.NotNull(obj["ts"]);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }
    }
}
