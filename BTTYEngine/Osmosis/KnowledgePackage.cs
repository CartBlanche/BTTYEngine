using System;
using System.Collections.Generic;

namespace BTTYEngine.Osmosis
{
    public enum SourceKind { Item, Environment, Character }

    /// <summary>How a package's capabilities combine with others in the same group. Precedence when mixed: Override, then Exclusive, then Additive.</summary>
    public enum StackMode { Exclusive, Additive, Override }

    /// <summary>One capability a package grants. Immutable.</summary>
    public sealed class PackageCapability
    {
        public string CapabilityId { get; init; }
        public IReadOnlyList<string> InputHints { get; init; } = Array.Empty<string>();
        /// <summary>
        /// Flags that must all hold for this capability to be offered. A plain name is read from the character; "target.name" from the source offering it
        /// (<see cref="SourceInstance.Flags"/>); a leading "!" asks for the flag to be absent.
        /// </summary>
        public IReadOnlyList<string> Conditions
        {
            get => _conditions;
            init
            {
                _conditions = value ?? Array.Empty<string>();
                // Split once here, so resolving allocates nothing.
                Parsed = new ParsedCondition[_conditions.Count];
                for (int i = 0; i < _conditions.Count; i++) Parsed[i] = ParsedCondition.From(_conditions[i]);
                NeedsText = "needs " + string.Join(", ", _conditions);
            }
        }
        readonly IReadOnlyList<string> _conditions = Array.Empty<string>();
        internal ParsedCondition[] Parsed { get; private init; } = Array.Empty<ParsedCondition>();
        internal string NeedsText { get; private init; } = "";
        public IReadOnlyList<string> AnimationTags { get; init; } = Array.Empty<string>();
        public IReadOnlyDictionary<string, string> IkHints { get; init; } = new Dictionary<string, string>();
        public float CooldownSeconds { get; init; }
        /// <summary>When set, overrides the package's conflict group for this capability. The group a capability competes in is this, else the package's, else its own id.</summary>
        public string ConflictGroup { get; init; }
    }

    /// <summary>One condition taken apart: which flag, whether it is the target's, and whether it must be absent.</summary>
    internal readonly record struct ParsedCondition(string Flag, bool OnTarget, bool Negated)
    {
        public const string TargetPrefix = "target.";

        public static ParsedCondition From(string condition)
        {
            string flag = condition ?? "";
            bool negated = flag.Length > 1 && flag[0] == '!';
            if (negated) flag = flag.Substring(1);
            bool target = flag.StartsWith(TargetPrefix, StringComparison.Ordinal);
            if (target) flag = flag.Substring(TargetPrefix.Length);
            return new ParsedCondition(flag, target, negated);
        }

        public bool Met(ISet<string> character, ISet<string> target)
        {
            var flags = OnTarget ? target : character;
            return (flags != null && flags.Contains(Flag)) != Negated;
        }
    }

    /// <summary>A validated, immutable knowledge package (Osmosis.md section 6.1).</summary>
    public sealed class KnowledgePackage
    {
        public string Id { get; init; }
        public string DisplayName { get; init; }
        public SourceKind Kind { get; init; }
        public int Priority { get; init; }
        /// <summary>Null when the package does not name a conflict group; then each capability id is its own group.</summary>
        public string ConflictGroup { get; init; }
        public StackMode Stack { get; init; }
        public int Slots { get; init; }
        public float EnterRadius { get; init; }
        public float ExitRadius { get; init; }
        public bool RequiresLineOfSight { get; init; }
        public bool RequiresContact { get; init; }
        public float LingerSeconds { get; init; }
        /// <summary>0 = none.</summary>
        public float HardEvictDistance { get; init; }
        /// <summary>Numeric tuning data from the package ("params" in the JSON); empty when none.</summary>
        public IReadOnlyDictionary<string, float> Params { get; init; } = new Dictionary<string, float>();
        public IReadOnlyList<PackageCapability> Capabilities { get; init; } = Array.Empty<PackageCapability>();
    }

    /// <summary>A world instance emitting a package (an item on the floor, a staircase). Enabled sources only take part.</summary>
    public sealed class SourceInstance
    {
        public string SourceId { get; }
        public KnowledgePackage Package { get; }
        public float X, Y, Z;
        /// <summary>Per-instance tuning added to the package priority when ordering rivals.</summary>
        public int PriorityOffset { get; set; }
        public bool Enabled { get; set; } = true;
        /// <summary>Reserved for occupancy. Not used yet.</summary>
        public int OccupiedSlots { get; set; }
        /// <summary>The state of the thing offering the package (a character that is "stunned"), read by "target." conditions. The game sets and clears these.</summary>
        public HashSet<string> Flags { get; } = new HashSet<string>(StringComparer.Ordinal);

        public void SetFlag(string flag, bool on) { if (on) Flags.Add(flag); else Flags.Remove(flag); }

        public SourceInstance(string sourceId, KnowledgePackage package, float x, float y, float z)
        {
            SourceId = sourceId; Package = package; X = x; Y = y; Z = z;
        }
    }
}
