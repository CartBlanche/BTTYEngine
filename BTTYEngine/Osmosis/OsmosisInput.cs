using System;
using System.Collections.Generic;
using System.Linq;

namespace BTTYEngine.Osmosis
{
    /// <summary>Answers the input manager's "may the player do this?" from what an <see cref="OsmosisRuntime"/> has resolved.</summary>
    public sealed class OsmosisCapabilityContext : ICapabilityContext
    {
        readonly Func<ResolvedSet> _resolved;
        public OsmosisCapabilityContext(OsmosisRuntime runtime) { _resolved = () => runtime.Resolved; }
        public OsmosisCapabilityContext(ResolvedSet resolved) { _resolved = () => resolved; }
        public bool Has(string capabilityId) => _resolved().Has(capabilityId);
    }

    /// <summary>
    /// Hands out each granted capability's cooldown, in the package's own numbers: <see cref="TryUse"/> says yes only when the capability is granted
    /// and has not been used within its <c>cooldownSeconds</c>. Time is whatever the game passes (seconds, from its own clock), so it stays testable
    /// and deterministic. A capability keeps its last-use time while it is lost and regained, so dropping and re-taking a weapon cannot skip the cooldown.
    /// </summary>
    public sealed class CapabilityCooldowns
    {
        readonly Dictionary<string, double> _lastUse = new Dictionary<string, double>(StringComparer.Ordinal);
        readonly Func<ResolvedSet> _resolved;
        public CapabilityCooldowns(OsmosisRuntime runtime) { _resolved = () => runtime.Resolved; }
        public CapabilityCooldowns(ResolvedSet resolved) { _resolved = () => resolved; }

        /// <summary>Seconds until the capability may be used again: 0 when ready, or -1 when it is not granted at all.</summary>
        public float Remaining(string capabilityId, double now)
        {
            if (!TryGrant(capabilityId, out var grant)) return -1f;
            if (!_lastUse.TryGetValue(capabilityId, out double last)) return 0f;
            return (float)Math.Max(0.0, last + grant.Capability.CooldownSeconds - now);
        }

        /// <summary>Uses the capability if it is granted and ready, and starts its cooldown.</summary>
        public bool TryUse(string capabilityId, double now)
        {
            if (Remaining(capabilityId, now) != 0f) return false;
            _lastUse[capabilityId] = now; return true;
        }

        public void Reset() => _lastUse.Clear();

        bool TryGrant(string id, out Grant grant)
        {
            foreach (var g in _resolved().Grants) if (g.CapabilityId == id) { grant = g; return true; }
            grant = default; return false;
        }
    }

    public static class OsmosisInputExtensions
    {
        /// <summary>
        /// Gates actions from package data: every action whose enum name matches (ignoring case) an <c>inputHints</c> entry on some capability needs
        /// one of the capabilities that carry that hint. A package saying <c>"inputHints": ["fire"]</c> on <c>weapon.fire</c> makes the game's Fire action
        /// usable only while something grants a capability hinting "fire". Actions with no matching hint are left alone. Returns the actions it gated.
        /// </summary>
        public static IReadOnlyList<TAction> RequireFromHints<TAction>(this InputManager<TAction> input, OsmosisDb db) where TAction : Enum
        {
            var byHint = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var pkg in db.Packages) foreach (var cap in pkg.Capabilities) foreach (var hint in cap.InputHints)
            {
                if (!byHint.TryGetValue(hint, out var set)) byHint[hint] = set = new SortedSet<string>(StringComparer.Ordinal);
                set.Add(cap.CapabilityId);
            }
            var gated = new List<TAction>();
            foreach (TAction action in Enum.GetValues(typeof(TAction)))
                if (byHint.TryGetValue(action.ToString(), out var ids)) { input.Require(action, ids.ToArray()); gated.Add(action); }
            return gated;
        }
    }
}
