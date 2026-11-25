using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>Per-joint influence from 0 to 1, used to apply an animation to part of the body (an upper-body wave while the legs walk).</summary>
    public sealed class BoneMask
    {
        public readonly float[] Weights;
        public BoneMask(int jointCount, float fill = 1f) { Weights = new float[jointCount]; Array.Fill(Weights, fill); }

        public static BoneMask All(Skeleton s) => new BoneMask(s.JointCount, 1f);

        /// <summary>1 for the named joint and everything below it in the tree, 0 elsewhere.</summary>
        public static BoneMask Subtree(Skeleton s, params string[] roots)
        {
            var m = new BoneMask(s.JointCount, 0f);
            foreach (var name in roots)
            {
                int root = s.IndexOf(name);
                if (root < 0) throw new ArgumentException($"No joint named '{name}'");
                for (int i = root; i < s.JointCount; i++)
                    if (i == root || (s.Joints[i].Parent >= 0 && m.Weights[s.Joints[i].Parent] > 0f && IsUnder(s, i, root))) m.Weights[i] = 1f;
            }
            return m;
        }

        static bool IsUnder(Skeleton s, int joint, int root)
        {
            for (int j = joint; j >= 0; j = s.Joints[j].Parent) if (j == root) return true;
            return false;
        }

        /// <summary>The complement: 1 where this mask is 0 and the other way round.</summary>
        public BoneMask Inverse()
        {
            var m = new BoneMask(Weights.Length);
            for (int i = 0; i < Weights.Length; i++) m.Weights[i] = 1f - Weights[i];
            return m;
        }

        /// <summary>Sets a joint's weight, for example to feather a spine joint to 0.5 so the blend between upper and lower body is soft.</summary>
        public BoneMask With(Skeleton s, string joint, float weight)
        {
            int i = s.IndexOf(joint);
            if (i < 0) throw new ArgumentException($"No joint named '{joint}'");
            Weights[i] = weight;
            return this;
        }
    }

    /// <summary>Operations on poses. All write into a caller-supplied pose and allocate nothing.</summary>
    public static class PoseOps
    {
        /// <summary>result = a blended towards b by t (slerp per joint, lerp for the root). t = 0 gives a, t = 1 gives b.</summary>
        public static void Blend(Pose a, Pose b, float t, Pose result)
        {
            for (int i = 0; i < result.Rotations.Length; i++) result.Rotations[i] = Quaternion.Slerp(a.Rotations[i], b.Rotations[i], t);
            result.RootTranslation = Vector3.Lerp(a.RootTranslation, b.RootTranslation, t);
        }

        /// <summary>
        /// Lays <paramref name="layer"/> over <paramref name="target"/> (in place) as an override: each joint moves towards the layer's rotation by
        /// weight x mask. The root moves by weight x the mask weight of the root joint.
        /// </summary>
        public static void Override(Pose target, Pose layer, float weight, BoneMask mask)
        {
            for (int i = 0; i < target.Rotations.Length; i++)
            {
                float w = weight * (mask == null ? 1f : mask.Weights[i]);
                if (w > 0f) target.Rotations[i] = Quaternion.Slerp(target.Rotations[i], layer.Rotations[i], w);
            }
            float rw = weight * (mask == null ? 1f : mask.Weights[0]);
            if (rw > 0f) target.RootTranslation = Vector3.Lerp(target.RootTranslation, layer.RootTranslation, rw);
        }

        /// <summary>
        /// Adds an additive pose (deltas from rest) on top of <paramref name="target"/> (in place), scaled by weight x mask: the base rotation is kept
        /// and the delta, scaled by slerping it from the identity, is applied after it. A weight of 0 changes nothing and 1 applies the whole delta.
        /// </summary>
        public static void AddAdditive(Pose target, Pose delta, float weight, BoneMask mask)
        {
            for (int i = 0; i < target.Rotations.Length; i++)
            {
                float w = weight * (mask == null ? 1f : mask.Weights[i]);
                if (w <= 0f) continue;
                var scaled = Quaternion.Slerp(Quaternion.Identity, delta.Rotations[i], w);
                target.Rotations[i] = Quaternion.Normalize(Quaternion.Concatenate(target.Rotations[i], scaled));
            }
            float rw = weight * (mask == null ? 1f : mask.Weights[0]);
            if (rw > 0f) target.RootTranslation += delta.RootTranslation * rw;
        }
    }
}
