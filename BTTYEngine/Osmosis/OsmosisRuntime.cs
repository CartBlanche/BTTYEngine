using System;
using System.Collections.Generic;
using System.Linq;
using BTTYEngine.Diagnostics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Osmosis
{
    /// <summary>
    /// Glue for one character: holds the world's sources, samples them each step, runs the tracker then the pure resolver and publishes
    /// the final capability set (spec section 5). Runs on the fixed simulation clock (30 Hz by default).
    /// Everything it does is reported: grants, revocations with their reason, and any bad source, as telemetry events and diagnostics.
    /// </summary>
    public sealed class OsmosisRuntime : ISimSystem
    {
        readonly OsmosisDb _db;
        readonly Telemetry _tel;
        readonly Dictionary<string, SourceInstance> _sources = new Dictionary<string, SourceInstance>(StringComparer.Ordinal);
        readonly ActivationTracker _tracker = new ActivationTracker();
        readonly CapabilityResolver _resolver = new CapabilityResolver();
        readonly List<SourceSample> _samples = new List<SourceSample>();
        readonly List<Candidate> _candidates = new List<Candidate>();
        readonly List<Eviction> _evictions = new List<Eviction>();
        readonly List<string> _ids = new List<string>();
        ResolvedSet _current = new ResolvedSet();
        ResolvedSet _previous = new ResolvedSet();
        readonly HashSet<string> _flagsNone = new HashSet<string>(StringComparer.Ordinal);

        public string Name => "osmosis";
        public int Divisor { get; set; } = 4;   // 30 Hz at the 120 Hz base

        /// <summary>The character's world position. Set by the game before each step.</summary>
        public Vector3 CharacterPosition { get; set; }
        /// <summary>The character's state flags (grounded, handsFree and so on). Capabilities whose conditions are not all present are not offered.</summary>
        public ISet<string> Flags { get; set; }
        /// <summary>Optional: whether the character can see a source. Only asked for packages that require line of sight.</summary>
        public Func<SourceInstance, bool> LineOfSight { get; set; }
        /// <summary>Optional: whether the character is touching a source. Only asked for packages that require contact.</summary>
        public Func<SourceInstance, bool> Contact { get; set; }

        /// <summary>The result of the latest step.</summary>
        public ResolvedSet Resolved => _current;
        public IReadOnlyList<Candidate> Candidates => _candidates;
        public IReadOnlyList<Eviction> LastEvictions => _evictions;
        public int SourceCount => _sources.Count;
        public IEnumerable<SourceInstance> Sources => _sources.Values.OrderBy(s => s.SourceId, StringComparer.Ordinal);
        /// <summary>Problems found when adding sources (unknown package, duplicate id). Never silently ignored.</summary>
        public List<Diagnostic> Diagnostics { get; } = new List<Diagnostic>();

        /// <summary>Raised for each grant that appears and each that goes, with the reason.</summary>
        public event Action<string, string, string> GrantChanged;   // (capabilityId, sourceId, "granted" or reason)

        public OsmosisRuntime(OsmosisDb db, Telemetry telemetry = null) { _db = db; _tel = telemetry; }

        public SourceInstance AddSource(string sourceId, string packageId, float x, float y, float z, int priorityOffset = 0)
        {
            if (string.IsNullOrWhiteSpace(sourceId)) return Fail("OSM101", "A source needs an id.", sourceId);
            if (_sources.ContainsKey(sourceId)) return Fail("OSM102", $"Source '{sourceId}' already exists.", sourceId);
            if (!_db.TryPackage(packageId, out var pkg)) return Fail("OSM100", $"Source '{sourceId}' references unknown package '{packageId}'.", sourceId);
            var s = new SourceInstance(sourceId, pkg, x, y, z) { PriorityOffset = priorityOffset };
            _sources[sourceId] = s;
            return s;
        }

        SourceInstance Fail(string code, string message, string id)
        {
            var d = new Diagnostic(Severity.Error, code, message, id ?? "");
            Diagnostics.Add(d);
            _tel?.Count("osmosis.errors");
            _tel?.Event("osmosis error", d.ToString());
            return null;
        }

        public bool RemoveSource(string sourceId) => _sources.Remove(sourceId);

        public void Step(in SimStep step)
        {
            float dt = step.Dt;
            _samples.Clear();
            _ids.Clear(); foreach (var id in _sources.Keys) _ids.Add(id);
            _ids.Sort(StringComparer.Ordinal);
            foreach (var id in _ids)
            {
                var s = _sources[id]; var p = s.Package;
                float d = Vector3.Distance(CharacterPosition, new Vector3(s.X, s.Y, s.Z));
                // Coarse cull: a source that is not tracked and is outside its enter radius cannot change anything.
                if (!_tracker.IsTracked(id) && d > p.EnterRadius && s.Enabled) continue;
                bool los = !p.RequiresLineOfSight || LineOfSight == null || LineOfSight(s);
                bool contact = !p.RequiresContact || Contact == null || Contact(s);
                _samples.Add(new SourceSample(s, d, los, contact));
            }

            _evictions.Clear();
            _tracker.Update(_samples, dt, step.Tick, _candidates, _evictions);

            (_current, _previous) = (_previous, _current);
            _resolver.Resolve(_candidates, Flags ?? _flagsNone, _current);

            Report();
            _tel?.Gauge("osmosis.sources", _sources.Count);
            _tel?.Gauge("osmosis.candidates", _candidates.Count);
            _tel?.Gauge("osmosis.grants", _current.Grants.Count);
        }

        // Compare this step's grants with the last step's and say what changed, and why.
        void Report()
        {
            foreach (var g in _current.Grants)
                if (!ContainsGrant(_previous, g)) { _tel?.Count("osmosis.granted"); _tel?.Event("grant", $"{g.CapabilityId} from {g.SourceId}"); GrantChanged?.Invoke(g.CapabilityId, g.SourceId, "granted"); }
            foreach (var g in _previous.Grants)
                if (!ContainsGrant(_current, g))
                {
                    string reason = ReasonFor(g);
                    _tel?.Count("osmosis.revoked"); _tel?.Event("revoke", $"{g.CapabilityId} from {g.SourceId}: {reason}");
                    GrantChanged?.Invoke(g.CapabilityId, g.SourceId, reason);
                }
        }

        static bool ContainsGrant(ResolvedSet set, Grant g)
        {
            foreach (var x in set.Grants) if (x.CapabilityId == g.CapabilityId && x.SourceId == g.SourceId) return true;
            return false;
        }

        string ReasonFor(Grant g)
        {
            foreach (var e in _evictions) if (e.SourceId == g.SourceId) return e.Reason.ToString();
            foreach (var t in _current.Trace) if (t.SourceId == g.SourceId && t.CapabilityId == g.CapabilityId) return t.Outcome.ToString();
            return "NoLongerActive";
        }

        public void Reset() { _tracker.Reset(); _candidates.Clear(); _evictions.Clear(); _current.Clear(); _previous.Clear(); }
    }
}
