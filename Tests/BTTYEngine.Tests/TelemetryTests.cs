using System.IO;
using System.Linq;
using System.Text.Json;
using BTTYEngine.Diagnostics;
using Xunit;

namespace BTTYEngine.Tests
{
    public class TelemetryTests
    {
        [Fact]
        public void CountersAccumulateAndGaugesOverwrite()
        {
            var t = new Telemetry();
            t.Count("a"); t.Count("a", 4); t.Gauge("g", 1); t.Gauge("g", 2.5);
            Assert.Equal(5, t.Counter("a"));
            Assert.Equal(0, t.Counter("missing"));
            Assert.Equal(2.5, t.GaugeValue("g"));
        }

        [Fact]
        public void RingKeepsNewestEventsOldestFirst()
        {
            var t = new Telemetry(3);
            for (int i = 1; i <= 5; i++) { t.Tick = i; t.Event("e", i.ToString()); }
            Assert.Equal(3, t.EventCount);
            Assert.Equal(5, t.TotalEvents);
            Assert.Equal(new[] { "3", "4", "5" }, t.Events().Select(e => e.Detail));
        }

        [Fact]
        public void RingBeforeWrapKeepsOrder()
        {
            var t = new Telemetry(4);
            t.Event("x", "1"); t.Event("x", "2");
            Assert.Equal(new[] { "1", "2" }, t.Events().Select(e => e.Detail));
        }

        [Fact]
        public void JsonLinesAreValidJsonWithEscaping()
        {
            var sw = new StringWriter();
            var sink = new JsonLinesSink(sw);
            var t = new Telemetry();
            sink.Attach(t);
            t.Tick = 7;
            t.Event("ignite", "say \"hi\"\n\\ \u0001");
            t.Count("fires", 2); t.Gauge("g", double.NaN); t.Gauge("h", 0.5);
            sink.WriteSnapshot(t);

            var lines = sw.ToString().Split('\n', System.StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, lines.Length);
            using var ev = JsonDocument.Parse(lines[0]);
            Assert.Equal(7, ev.RootElement.GetProperty("tick").GetInt64());
            Assert.Equal("say \"hi\"\n\\ \u0001", ev.RootElement.GetProperty("detail").GetString());
            using var snap = JsonDocument.Parse(lines[1]);
            Assert.Equal(2, snap.RootElement.GetProperty("counters").GetProperty("fires").GetInt64());
            Assert.Equal(JsonValueKind.Null, snap.RootElement.GetProperty("gauges").GetProperty("g").ValueKind);
            Assert.Equal(0.5, snap.RootElement.GetProperty("gauges").GetProperty("h").GetDouble());
        }

        [Fact]
        public void ResetClearsEverything()
        {
            var t = new Telemetry(2);
            t.Count("a"); t.Event("e");
            t.Reset();
            Assert.Equal(0, t.Counter("a"));
            Assert.Equal(0, t.EventCount);
            Assert.Empty(t.Events());
        }
    }
}
