using System;
using System.Collections.Generic;

namespace BTTYEngine.Osmosis
{
    /// <summary>Why an entry won or lost, in the order the resolver checks.</summary>
    public enum Outcome
    {
        Granted,              // won its group
        Merged,               // additive: granted alongside others
        LostPriority,         // lower package priority than the winner
        LostOffset,           // same priority, lower instance offset
        LostDistance,         // same priority and offset, farther away (after quantising)
        LostSourceId,         // everything equal; the winner's sourceId sorts first
        Overridden,           // an override candidate suppressed it
        ExclusiveSuppressed,  // an exclusive winner suppressed this additive entry
        ConditionFailed,      // the character lacks a flag the capability needs
    }

    public readonly record struct Grant(string CapabilityId, string SourceId, string PackageId, PackageCapability Capability, bool Lingering, bool Additive);

    public readonly record struct TraceEntry(string Group, string CapabilityId, string SourceId, string PackageId, Outcome Outcome, string WinnerSourceId, string Detail);

    /// <summary>Everything the resolver decided in one pass: the grants (sorted) and an explanation for every candidate entry.</summary>
    public sealed class ResolvedSet
    {
        public readonly List<Grant> Grants = new List<Grant>();
        public readonly List<TraceEntry> Trace = new List<TraceEntry>();

        public bool Has(string capabilityId)
        {
            foreach (var g in Grants) if (g.CapabilityId == capabilityId) return true;
            return false;
        }

        public void Clear() { Grants.Clear(); Trace.Clear(); }

        /// <summary>One line per grant ("capability from source"), for logs and golden files.</summary>
        public string Summary()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var g in Grants) sb.Append(g.CapabilityId).Append(" <- ").Append(g.SourceId).Append(g.Additive ? " (additive)" : "").Append(g.Lingering ? " (lingering)" : "").Append('\n');
            return sb.ToString();
        }
    }

    /// <summary>
    /// The pure half of Osmosis (spec section 8). Given candidates and the character's flags it decides who wins each group. No clocks,
    /// no randomness, no state: the same input gives the same output whatever order the candidates arrive in.
    ///
    /// Grouping: a capability is grouped by its package's conflictGroup, or by its own capabilityId when there is none.
    /// Within a group the entries are ordered by package priority (higher first), instance priority offset (higher first),
    /// quantised distance (nearer first), then sourceId and capabilityId ordinally.
    /// Mode precedence in a group: override beats exclusive beats additive. An override suppresses everything else; with no override
    /// the first exclusive wins and also suppresses additive entries; a group of only additive entries is granted in full.
    /// </summary>
    public sealed class CapabilityResolver
    {
        /// <summary>
        /// A condition names a flag that must be set ("grounded"), or, with a leading "!", a flag that must not be set ("!seated").
        /// </summary>
        public static bool ConditionMet(string condition, ISet<string> flags)
        {
            if (condition.Length > 1 && condition[0] == '!') return flags == null || !flags.Contains(condition.Substring(1));
            return flags != null && flags.Contains(condition);
        }

        sealed class Entry
        {
            public Candidate Cand; public PackageCapability Cap; public string Group;
            public KnowledgePackage Pkg => Cand.Source.Package;
            public int Priority => Pkg.Priority;
            public int Offset => Cand.Source.PriorityOffset;
            public int Dist => Cand.DistanceQuantum;
            public string SourceId => Cand.Source.SourceId;
        }

        readonly List<Entry> _entries = new List<Entry>();
        readonly List<Entry> _pool = new List<Entry>();
        int _poolUsed;

        static int Compare(Entry a, Entry b)
        {
            int c = string.CompareOrdinal(a.Group, b.Group);
            if (c != 0) return c;
            c = b.Priority.CompareTo(a.Priority); if (c != 0) return c;
            c = b.Offset.CompareTo(a.Offset); if (c != 0) return c;
            c = a.Dist.CompareTo(b.Dist); if (c != 0) return c;
            c = string.CompareOrdinal(a.SourceId, b.SourceId); if (c != 0) return c;
            return string.CompareOrdinal(a.Cap.CapabilityId, b.Cap.CapabilityId);
        }

        Entry Rent()
        {
            if (_poolUsed == _pool.Count) _pool.Add(new Entry());
            return _pool[_poolUsed++];
        }

        /// <summary>Resolves into <paramref name="result"/> (cleared first), so a caller can reuse one instance every step.</summary>
        public void Resolve(IReadOnlyList<Candidate> candidates, ISet<string> flags, ResolvedSet result)
        {
            result.Clear();
            _entries.Clear(); _poolUsed = 0;

            foreach (var cand in candidates)
            {
                var pkg = cand.Source.Package;
                foreach (var cap in pkg.Capabilities)
                {
                    string group = cap.ConflictGroup ?? pkg.ConflictGroup ?? cap.CapabilityId;
                    bool ok = true;
                    foreach (var need in cap.Conditions) if (!ConditionMet(need, flags)) { ok = false; break; }
                    if (!ok)
                    {
                        result.Trace.Add(new TraceEntry(group, cap.CapabilityId, cand.Source.SourceId, pkg.Id, Outcome.ConditionFailed, null, "needs " + string.Join(", ", cap.Conditions)));
                        continue;
                    }
                    var e = Rent(); e.Cand = cand; e.Cap = cap; e.Group = group;
                    _entries.Add(e);
                }
            }
            _entries.Sort(Compare);
            // Condition failures were added in candidate order; give them the same stable order as everything else.
            result.Trace.Sort((a, b) => { int c = string.CompareOrdinal(a.Group, b.Group); if (c != 0) return c; c = string.CompareOrdinal(a.SourceId, b.SourceId); return c != 0 ? c : string.CompareOrdinal(a.CapabilityId, b.CapabilityId); });

            int i = 0;
            while (i < _entries.Count)
            {
                int j = i;
                while (j < _entries.Count && _entries[j].Group == _entries[i].Group) j++;
                ResolveGroup(i, j, result);
                i = j;
            }

            result.Grants.Sort((a, b) => { int c = string.CompareOrdinal(a.CapabilityId, b.CapabilityId); return c != 0 ? c : string.CompareOrdinal(a.SourceId, b.SourceId); });
        }

        void ResolveGroup(int from, int to, ResolvedSet r)
        {
            int winner = -1;
            for (int k = from; k < to && winner < 0; k++) if (_entries[k].Pkg.Stack == StackMode.Override) winner = k;
            bool overrideWon = winner >= 0;
            if (winner < 0) for (int k = from; k < to && winner < 0; k++) if (_entries[k].Pkg.Stack == StackMode.Exclusive) winner = k;

            if (winner < 0)
            {
                // Only additive entries: everyone is granted.
                for (int k = from; k < to; k++) { var e = _entries[k]; Add(r, e, true); r.Trace.Add(T(e, Outcome.Merged, null, "additive")); }
                return;
            }

            var w = _entries[winner];
            Add(r, w, false);
            r.Trace.Add(T(w, Outcome.Granted, null, overrideWon ? "override" : "exclusive"));
            for (int k = from; k < to; k++)
            {
                if (k == winner) continue;
                var e = _entries[k];
                Outcome o;
                string detail;
                if (overrideWon && e.Pkg.Stack != StackMode.Override) { o = Outcome.Overridden; detail = "override from " + w.SourceId; }
                else if (e.Pkg.Stack == StackMode.Additive) { o = Outcome.ExclusiveSuppressed; detail = "exclusive from " + w.SourceId; }
                else if (e.Priority != w.Priority) { o = Outcome.LostPriority; detail = $"priority {e.Priority} < {w.Priority}"; }
                else if (e.Offset != w.Offset) { o = Outcome.LostOffset; detail = $"offset {e.Offset} < {w.Offset}"; }
                else if (e.Dist != w.Dist) { o = Outcome.LostDistance; detail = $"distance {e.Dist} > {w.Dist} (1/32 units)"; }
                else { o = Outcome.LostSourceId; detail = $"'{e.SourceId}' sorts after '{w.SourceId}'"; }
                r.Trace.Add(T(e, o, w.SourceId, detail));
            }
        }

        static void Add(ResolvedSet r, Entry e, bool additive) =>
            r.Grants.Add(new Grant(e.Cap.CapabilityId, e.SourceId, e.Pkg.Id, e.Cap, e.Cand.Lingering, additive));

        static TraceEntry T(Entry e, Outcome o, string winner, string detail) =>
            new TraceEntry(e.Group, e.Cap.CapabilityId, e.SourceId, e.Pkg.Id, o, winner, detail);
    }
}
