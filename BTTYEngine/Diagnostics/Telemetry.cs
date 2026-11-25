using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace BTTYEngine.Diagnostics
{
    /// <summary>A named thing that happened on a given simulation tick.</summary>
    public readonly record struct TelemetryEvent(long Tick, string Name, string Detail);

    /// <summary>
    /// Counters (monotonic totals) and gauges (latest value) plus a fixed-size ring of recent events.
    /// Single-threaded by design (simulation thread). Names are interned by the caller; no per-call allocation
    /// once a name has been seen, apart from the event Detail string the caller passes in.
    /// </summary>
    public sealed class Telemetry
    {
        readonly Dictionary<string, long> _counters = new Dictionary<string, long>(StringComparer.Ordinal);
        readonly Dictionary<string, double> _gauges = new Dictionary<string, double>(StringComparer.Ordinal);
        readonly TelemetryEvent[] _ring;
        int _head;
        int _count;

        public long Tick { get; set; }
        public int Capacity => _ring.Length;
        public int EventCount => _count;
        /// <summary>Total events ever recorded, including those overwritten.</summary>
        public long TotalEvents { get; private set; }
        public Action<TelemetryEvent> Sink { get; set; }

        public Telemetry(int eventCapacity = 256)
        {
            if (eventCapacity < 1) throw new ArgumentOutOfRangeException(nameof(eventCapacity));
            _ring = new TelemetryEvent[eventCapacity];
        }

        public void Count(string name, long amount = 1)
        {
            _counters.TryGetValue(name, out long v);
            _counters[name] = v + amount;
        }

        public long Counter(string name) => _counters.TryGetValue(name, out long v) ? v : 0;

        public void Gauge(string name, double value) => _gauges[name] = value;

        public double GaugeValue(string name) => _gauges.TryGetValue(name, out double v) ? v : 0;

        public void Event(string name, string detail = "")
        {
            var e = new TelemetryEvent(Tick, name, detail);
            _ring[_head] = e;
            _head = (_head + 1) % _ring.Length;
            if (_count < _ring.Length) _count++;
            TotalEvents++;
            Sink?.Invoke(e);
        }

        /// <summary>Retained events, oldest first.</summary>
        public IEnumerable<TelemetryEvent> Events()
        {
            int start = (_head - _count + _ring.Length) % _ring.Length;
            for (int i = 0; i < _count; i++) yield return _ring[(start + i) % _ring.Length];
        }

        public IEnumerable<KeyValuePair<string, long>> Counters() => _counters.OrderBy(k => k.Key, StringComparer.Ordinal);
        public IEnumerable<KeyValuePair<string, double>> Gauges() => _gauges.OrderBy(k => k.Key, StringComparer.Ordinal);

        public void Reset()
        {
            _counters.Clear(); _gauges.Clear();
            Array.Clear(_ring, 0, _ring.Length);
            _head = _count = 0; TotalEvents = 0;
        }
    }

    /// <summary>Writes one JSON object per line: events as they happen, plus snapshot lines on request. Greppable and diffable.</summary>
    public sealed class JsonLinesSink : IDisposable
    {
        readonly TextWriter _w;
        readonly bool _owns;

        public JsonLinesSink(TextWriter writer, bool ownsWriter = false) { _w = writer; _owns = ownsWriter; }

        public static JsonLinesSink ToFile(string path) => new JsonLinesSink(new StreamWriter(path, false, new UTF8Encoding(false)), true);

        public void Attach(Telemetry t) => t.Sink = WriteEvent;

        public void WriteEvent(TelemetryEvent e)
        {
            _w.Write("{\"type\":\"event\",\"tick\":"); _w.Write(e.Tick);
            _w.Write(",\"name\":"); WriteString(e.Name);
            _w.Write(",\"detail\":"); WriteString(e.Detail);
            _w.Write("}\n");
        }

        public void WriteSnapshot(Telemetry t)
        {
            _w.Write("{\"type\":\"snapshot\",\"tick\":"); _w.Write(t.Tick);
            _w.Write(",\"counters\":{");
            bool first = true;
            foreach (var kv in t.Counters()) { if (!first) _w.Write(','); first = false; WriteString(kv.Key); _w.Write(':'); _w.Write(kv.Value); }
            _w.Write("},\"gauges\":{");
            first = true;
            foreach (var kv in t.Gauges())
            {
                if (!first) _w.Write(','); first = false;
                WriteString(kv.Key); _w.Write(':');
                _w.Write(double.IsFinite(kv.Value) ? kv.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : "null");
            }
            _w.Write("}}\n");
        }

        void WriteString(string s)
        {
            _w.Write('"');
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': _w.Write("\\\""); break;
                    case '\\': _w.Write("\\\\"); break;
                    case '\n': _w.Write("\\n"); break;
                    case '\r': _w.Write("\\r"); break;
                    case '\t': _w.Write("\\t"); break;
                    default:
                        if (c < 0x20) _w.Write("\\u" + ((int)c).ToString("x4")); else _w.Write(c);
                        break;
                }
            }
            _w.Write('"');
        }

        public void Flush() => _w.Flush();
        public void Dispose() { _w.Flush(); if (_owns) _w.Dispose(); }
    }
}
