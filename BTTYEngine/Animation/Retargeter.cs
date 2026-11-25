using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Proportional retargeting: plays a pose made for one skeleton on another with the same kind of body but different proportions (a child, a giant, a
    /// long-legged variant). Joints are matched by name (or by a name map); rotations carry over unchanged, which is right for rigs whose rest pose
    /// is the same stance; the whole-body movement is scaled by how high the target's root sits compared with the source's, so a short character
    /// does not bob like a tall one. Target joints with no match are left at rest and listed in <see cref="Unmapped"/>.
    /// </summary>
    public sealed class Retargeter
    {
        readonly int[] _targetOfSource;      // for each source joint, the target joint or -1
        readonly int[] _sourceOfTarget;
        public Skeleton Source { get; }
        public Skeleton Target { get; }
        /// <summary>Target root height divided by source root height; whole-body movement is multiplied by this.</summary>
        public float RootScale { get; }
        public int MappedCount { get; }
        /// <summary>Names of target joints that no source joint drives.</summary>
        public IReadOnlyList<string> Unmapped { get; }

        /// <param name="nameMap">Optional: source joint name to target joint name, for joints that are named differently. Names not in it are matched as they are.</param>
        public Retargeter(Skeleton source, Skeleton target, IReadOnlyDictionary<string, string> nameMap = null)
        {
            Source = source; Target = target;
            _targetOfSource = new int[source.JointCount]; _sourceOfTarget = new int[target.JointCount];
            Array.Fill(_targetOfSource, -1); Array.Fill(_sourceOfTarget, -1);
            int mapped = 0;
            for (int i = 0; i < source.JointCount; i++)
            {
                string name = source.Joints[i].Name;
                if (nameMap != null && nameMap.TryGetValue(name, out var renamed)) name = renamed;
                int t = target.IndexOf(name);
                if (t < 0 || _sourceOfTarget[t] >= 0) continue;
                _targetOfSource[i] = t; _sourceOfTarget[t] = i; mapped++;
            }
            MappedCount = mapped;
            var unmapped = new List<string>();
            for (int t = 0; t < target.JointCount; t++) if (_sourceOfTarget[t] < 0) unmapped.Add(target.Joints[t].Name);
            Unmapped = unmapped;
            float sh = Math.Abs(source.Joints[0].Offset.Y), th = Math.Abs(target.Joints[0].Offset.Y);
            RootScale = sh > 1e-6f ? th / sh : 1f;
        }

        /// <summary>Writes the target pose for a source pose. Allocation-free.</summary>
        public void Retarget(Pose source, Pose target)
        {
            target.Reset();
            for (int t = 0; t < _sourceOfTarget.Length; t++)
                if (_sourceOfTarget[t] >= 0) target.Rotations[t] = source.Rotations[_sourceOfTarget[t]];
            target.RootTranslation = source.RootTranslation * RootScale;
        }

        /// <summary>
        /// How much faster (above 1) or slower (below 1) the target should play a walk or run cycle to keep its feet from sliding: shorter legs take
        /// shorter steps, so the same cycle covers less ground. Multiply a layer's TimeScale by this to match the source's ground speed.
        /// </summary>
        public float StrideSpeedScale => RootScale > 1e-6f ? 1f / RootScale : 1f;
    }
}
