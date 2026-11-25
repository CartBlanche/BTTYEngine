using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>One joint: where it sits relative to its parent (world units) and which part, if any, turns about it.</summary>
    public sealed class Joint
    {
        public string Name { get; init; }
        /// <summary>Index of the parent joint, -1 for the root. A parent always has a lower index than its children.</summary>
        public int Parent { get; init; }
        /// <summary>Rest position relative to the parent joint, in world units.</summary>
        public Vector3 Offset { get; init; }
        /// <summary>Index into <see cref="Skeleton.Parts"/>, or -1 for a joint with nothing drawn.</summary>
        public int Part { get; init; }
    }

    /// <summary>A pose: one local rotation per joint plus a movement of the root. Everything else comes from the skeleton's rest offsets.</summary>
    public sealed class Pose
    {
        public readonly Quaternion[] Rotations;
        public Vector3 RootTranslation;

        public Pose(int jointCount)
        {
            Rotations = new Quaternion[jointCount];
            Reset();
        }

        public void Reset() { for (int i = 0; i < Rotations.Length; i++) Rotations[i] = Quaternion.Identity; RootTranslation = Vector3.Zero; }

        public void CopyFrom(Pose other)
        {
            Array.Copy(other.Rotations, Rotations, Rotations.Length);
            RootTranslation = other.RootTranslation;
        }
    }

    /// <summary>
    /// A rigid-part voxel skeleton. Joints form a tree (parents first); each can carry one <see cref="VoxelPart"/> that rotates about its pivot at
    /// the joint. Forward kinematics only: a <see cref="Pose"/> goes in, one world matrix per part comes out. No graphics device is involved.
    /// Coordinates: Y up, the character faces +Z, units are world units (a voxel is <see cref="Voxel.SIZE"/>).
    /// </summary>
    public sealed class Skeleton
    {
        public string Id { get; }
        public IReadOnlyList<Joint> Joints { get; }
        public IReadOnlyList<VoxelPart> Parts { get; }
        public int JointCount => Joints.Count;

        readonly Dictionary<string, int> _jointIndex;

        public Skeleton(string id, IReadOnlyList<Joint> joints, IReadOnlyList<VoxelPart> parts)
        {
            Id = id; Joints = joints; Parts = parts;
            _jointIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < joints.Count; i++) _jointIndex[joints[i].Name] = i;
        }

        public int IndexOf(string jointName) => _jointIndex.TryGetValue(jointName, out int i) ? i : -1;

        public Pose NewPose() => new Pose(JointCount);

        /// <summary>
        /// Computes each joint's world transform for a pose, then the matrix that places each part: the part's pivot is moved to the joint,
        /// then the part turns with the joint. <paramref name="jointWorld"/> must have <see cref="JointCount"/> entries; the result for each
        /// part is written to <paramref name="partWorld"/> (one per part). <paramref name="root"/> places the whole character in the world.
        /// </summary>
        public void Evaluate(Pose pose, in Matrix root, Matrix[] jointWorld, Matrix[] partWorld)
        {
            for (int i = 0; i < Joints.Count; i++)
            {
                var j = Joints[i];
                // Row-vector convention: rotate about the joint, then move to its place in the parent, then apply the parent's transform.
                var local = Matrix.CreateFromQuaternion(pose.Rotations[i]);
                var offset = j.Offset + (j.Parent < 0 ? pose.RootTranslation : Vector3.Zero);
                local.Translation = offset;
                jointWorld[i] = j.Parent < 0 ? local * root : local * jointWorld[j.Parent];

                if (j.Part >= 0) partWorld[j.Part] = Matrix.CreateTranslation(-Parts[j.Part].PivotInMesh) * jointWorld[i];
            }
        }

        /// <summary>Position of a joint in the world for a pose (convenience for tests, IK targets and gizmos).</summary>
        public Vector3 JointPosition(Pose pose, in Matrix root, int joint)
        {
            var joints = new Matrix[JointCount];
            var parts = new Matrix[Parts.Count];
            Evaluate(pose, root, joints, parts);
            return joints[joint].Translation;
        }

        public int TotalVertices { get { int n = 0; foreach (var p in Parts) n += p.VertexCount; return n; } }
        public int TotalQuads => TotalVertices / 4;
    }
}
