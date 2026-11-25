using System;
using System.Collections.Generic;

namespace BTTYEngine.Osmosis
{
    public static class OsmosisConstants
    {
        /// <summary>Distances are compared in steps of this size (1/32 of a world unit, half a voxel divided by 16), so float noise cannot flip a winner.</summary>
        public const float DistanceQuantum = 1f / 32f;
    }

    /// <summary>What the tracker knows about one source this update. The caller computes distance and the two optional rule inputs.</summary>
    public readonly struct SourceSample
    {
        public readonly SourceInstance Source;
        public readonly float Distance;
        public readonly bool HasLineOfSight;
        public readonly bool InContact;
        public SourceSample(SourceInstance source, float distance, bool hasLineOfSight = true, bool inContact = true)
        { Source = source; Distance = distance; HasLineOfSight = hasLineOfSight; InContact = inContact; }
    }

    public enum EvictReason { None, Distance, HardDistance, ConditionFailed, Timeout, Disabled, Removed }

    public readonly record struct Eviction(string SourceId, EvictReason Reason, long Tick);

    /// <summary>A source that currently counts as active (or lingering) for the resolver. Distance is quantised.</summary>
    public readonly struct Candidate
    {
        public readonly SourceInstance Source;
        public readonly int DistanceQuantum;
        public readonly bool Lingering;
        public Candidate(SourceInstance source, int distanceQuantum, bool lingering)
        { Source = source; DistanceQuantum = distanceQuantum; Lingering = lingering; }
    }

    /// <summary>
    /// The stateful half of Osmosis: applies enter and exit radii (hysteresis), linger and hard eviction to turn per-frame samples
    /// into the candidate list the pure resolver sees. Time is counted in fixed simulation steps, never wall clock.
    ///
    /// A source becomes active when it is within enterRadius (and its line-of-sight and contact rules hold). It stays active while
    /// within exitRadius. When it fails that it lingers for lingerSeconds (counted in whole steps) and is then evicted; coming back
    /// within exitRadius during the linger revives it. Beyond hardEvictDistance it is evicted at once.
    /// </summary>
    public sealed class ActivationTracker
    {
        sealed class State { public int LingerLeft; public bool Lingering; }

        readonly Dictionary<string, State> _state = new Dictionary<string, State>(StringComparer.Ordinal);
        readonly List<SourceSample> _sorted = new List<SourceSample>();
        readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);
        readonly List<string> _gone = new List<string>();

        public int TrackedCount => _state.Count;
        public bool IsTracked(string sourceId) => _state.ContainsKey(sourceId);

        /// <summary>
        /// Advances one step. Samples may come in any order; candidates and evictions come out in sourceId order.
        /// <paramref name="dt"/> is the fixed step length in seconds.
        /// </summary>
        public void Update(IReadOnlyList<SourceSample> samples, float dt, long tick, List<Candidate> candidates, List<Eviction> evictions)
        {
            candidates.Clear();
            _sorted.Clear(); _sorted.AddRange(samples);
            _sorted.Sort((a, b) => string.CompareOrdinal(a.Source.SourceId, b.Source.SourceId));
            _seen.Clear();

            foreach (var s in _sorted)
            {
                var src = s.Source; var p = src.Package;
                _seen.Add(src.SourceId);
                _state.TryGetValue(src.SourceId, out var st);

                if (!src.Enabled)
                {
                    if (st != null) { _state.Remove(src.SourceId); evictions.Add(new Eviction(src.SourceId, EvictReason.Disabled, tick)); }
                    continue;
                }

                bool rulesOk = (!p.RequiresLineOfSight || s.HasLineOfSight) && (!p.RequiresContact || s.InContact);
                float d = s.Distance;
                int lingerTicks = Math.Max(0, (int)MathF.Round(p.LingerSeconds / dt));

                if (st == null)
                {
                    if (d <= p.EnterRadius && rulesOk)
                    {
                        _state[src.SourceId] = new State { LingerLeft = lingerTicks };
                        candidates.Add(new Candidate(src, Quantise(d), false));
                    }
                    continue;
                }

                if (p.HardEvictDistance > 0f && d > p.HardEvictDistance)
                {
                    _state.Remove(src.SourceId);
                    evictions.Add(new Eviction(src.SourceId, EvictReason.HardDistance, tick));
                    continue;
                }

                if (d <= p.ExitRadius && rulesOk)
                {
                    st.Lingering = false; st.LingerLeft = lingerTicks;
                    candidates.Add(new Candidate(src, Quantise(d), false));
                    continue;
                }

                // Lost: linger, then evict. With no linger the cause is reported directly.
                var cause = rulesOk ? EvictReason.Distance : EvictReason.ConditionFailed;
                if (lingerTicks == 0)
                {
                    _state.Remove(src.SourceId);
                    evictions.Add(new Eviction(src.SourceId, cause, tick));
                }
                else if (st.LingerLeft > 0)
                {
                    st.LingerLeft--; st.Lingering = true;
                    candidates.Add(new Candidate(src, Quantise(d), true));
                }
                else
                {
                    _state.Remove(src.SourceId);
                    evictions.Add(new Eviction(src.SourceId, EvictReason.Timeout, tick));
                }
            }

            // Sources that were tracked but are no longer in the sample list were removed from the world.
            _gone.Clear();
            foreach (var id in _state.Keys) if (!_seen.Contains(id)) _gone.Add(id);
            _gone.Sort(StringComparer.Ordinal);
            foreach (var id in _gone) { _state.Remove(id); evictions.Add(new Eviction(id, EvictReason.Removed, tick)); }
        }

        static int Quantise(float distance) => (int)MathF.Floor(distance / OsmosisConstants.DistanceQuantum);

        public void Reset() => _state.Clear();
    }
}
