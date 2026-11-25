using System;
using System.Collections.Generic;
using BTTYEngine.Osmosis;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>One limb reaching for a named socket (a grip on a held weapon). <see cref="Weight"/> eases in and out so the hand never snaps.</summary>
    public sealed class IkGoal
    {
        public string Slot { get; init; }
        public IkSlot Binding { get; init; }
        /// <summary>The socket the active package asked for, or null while easing out.</summary>
        public string Socket { get; internal set; }
        public float Weight { get; internal set; }
        internal Vector3 LastTarget;
        internal bool HasTarget;
    }

    /// <summary>
    /// Turns what Osmosis resolved into animation, using the intent metadata packages carry. Osmosis says what the character can do ("weapon.fire,
    /// tagged aim_pistol, right hand on grip_r"); a <see cref="BindingDb"/> says what that looks like on this rig; this class does the switching:
    /// <list type="bullet">
    /// <item>Each animation tag on a granted capability switches on its bound clip layer (masked to the arms, say) with the usual eased blend, and
    /// off again when the grant goes, after the package's linger time, so a dropped pistol is lowered smoothly rather than snapped.</item>
    /// <item>Each IK hint (slot to socket) makes that limb reach for the socket's world position, eased in and out.</item>
    /// </list>
    /// The bridge reads a <see cref="ResolvedSet"/> and never writes to Osmosis. Tags with no binding are listed in <see cref="UnboundTags"/> rather
    /// than failing: a rig may not have art for every tag. Deterministic.
    /// </summary>
    public sealed class OsmosisAnimationBridge
    {
        readonly Animator _animator;
        readonly Skeleton _rig;
        readonly BindingDb _bindings;
        readonly Dictionary<string, AnimLayer> _layers = new Dictionary<string, AnimLayer>(StringComparer.Ordinal);
        readonly List<IkGoal> _goals = new List<IkGoal>();
        readonly HashSet<string> _active = new HashSet<string>(StringComparer.Ordinal);
        readonly SortedSet<string> _unbound = new SortedSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string, string> _wantedSockets = new Dictionary<string, string>(StringComparer.Ordinal);

        public IReadOnlyList<IkGoal> Goals => _goals;
        /// <summary>Tags currently asked for by some grant and bound to a layer, in sorted order.</summary>
        public IEnumerable<string> ActiveTags => new SortedSet<string>(_active, StringComparer.Ordinal);
        /// <summary>Tags a grant asked for that this rig has no binding for.</summary>
        public IReadOnlyCollection<string> UnboundTags => _unbound;

        /// <summary>Adds one disabled layer per tag binding to the animator, named "osm:&lt;tag&gt;", above the existing layers.</summary>
        public OsmosisAnimationBridge(Animator animator, BindingDb bindings)
        {
            _animator = animator; _rig = animator.Skeleton; _bindings = bindings;
            foreach (var t in bindings.Tags)
                _layers[t.Tag] = animator.Add(new AnimLayer("osm:" + t.Tag, new ClipSource(t.Clip), t.Mode, t.Mask, false, t.Weight) { BlendSeconds = t.BlendSeconds });
            foreach (var s in bindings.Slots) _goals.Add(new IkGoal { Slot = s.Slot, Binding = s });
            _goals.Sort((a, b) => string.CompareOrdinal(a.Slot, b.Slot));
        }

        /// <summary>Reads the resolved grants (lingering ones included, so a drop eases off over the package's linger time) and sets layers and IK goals.</summary>
        public void Update(ResolvedSet resolved, float dt)
        {
            _active.Clear(); _unbound.Clear(); _wantedSockets.Clear();
            if (resolved != null)
                foreach (var g in resolved.Grants)
                {
                    foreach (var tag in g.Capability.AnimationTags)
                    {
                        if (_layers.ContainsKey(tag)) _active.Add(tag); else _unbound.Add(tag);
                    }
                    foreach (var hint in g.Capability.IkHints)
                        if (_bindings.TrySlot(hint.Key, out _)) _wantedSockets.TryAdd(hint.Key, hint.Value);       // the first grant to ask for a slot owns it
                }
            foreach (var kv in _layers) kv.Value.Enabled = _active.Contains(kv.Key);

            foreach (var goal in _goals)
            {
                bool wanted = _wantedSockets.TryGetValue(goal.Slot, out var socket);
                if (wanted) goal.Socket = socket;
                float rate = goal.Binding.BlendSeconds <= 1e-5f ? float.MaxValue : dt / goal.Binding.BlendSeconds;
                goal.Weight = wanted ? Math.Min(1f, goal.Weight + rate) : Math.Max(0f, goal.Weight - rate);
                if (goal.Weight <= 0f) { goal.Socket = null; goal.HasTarget = false; }
            }
        }

        /// <summary>
        /// Reaches each active limb for its socket. Call after <see cref="Animator.Evaluate"/> and before drawing. <paramref name="socketWorld"/> gives a
        /// socket's world position, or null when it is not available (the item was dropped this frame); a goal then keeps its last target while its
        /// weight eases out.
        /// </summary>
        public void SolveIk(Pose pose, in Matrix root, Func<string, Vector3?> socketWorld, Matrix[] scratch)
        {
            foreach (var goal in _goals)
            {
                if (goal.Weight <= 0f || goal.Socket == null) continue;
                var p = socketWorld(goal.Socket);
                if (p.HasValue) { goal.LastTarget = p.Value; goal.HasTarget = true; }
                if (!goal.HasTarget) continue;
                goal.Binding.Chain.Solve(pose, root, goal.LastTarget, null, goal.Weight, scratch);
            }
        }
    }
}
