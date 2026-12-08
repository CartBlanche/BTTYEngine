using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    public enum JointKind : byte
    {
        /// <summary>A shoulder or a hip: B swings inside a cone and twists inside a range.</summary>
        Ball,
        /// <summary>A knee or an elbow: B turns about one axis, inside a range.</summary>
        Hinge,
    }

    /// <summary>
    /// How two bodies are joined. Everything is given in the bodies' own frames, so it does not depend on how they are posed when joined.
    /// Angles are radians, right handed about the axis, zero where the two references line up.
    /// </summary>
    public struct JointSpec
    {
        public JointKind Kind;
        /// <summary>The joint's point, from each body's centre, in that body's frame.</summary>
        public Vector3 AnchorA, AnchorB;
        /// <summary>Ball: the centre of the swing cone on A and the bone on B (also the twist axes). Hinge: the hinge axis on each.</summary>
        public Vector3 AxisA, AxisB;
        /// <summary>A direction at right angles to the axis on each body: the twist or hinge angle is measured between them.</summary>
        public Vector3 ReferenceA, ReferenceB;
        /// <summary>Ball: half angle of the cone.</summary>
        public float Swing;
        /// <summary>Ball: the twist range. Hinge: the angle range.</summary>
        public float Min, Max;
        /// <summary>Torque that resists turning (newton metres): stiffness of a slack limb. 0 = free.</summary>
        public float Friction;
    }

    /// <summary>A handle to a joint made by <see cref="VoxelPhysics.Connect"/>.</summary>
    public readonly struct PhysicsJoint : IEquatable<PhysicsJoint>
    {
        public readonly int Id;
        public readonly int Generation;
        internal PhysicsJoint(int id, int generation) { Id = id; Generation = generation; }
        public static PhysicsJoint None => default;
        public bool IsNone => Generation == 0;
        public bool Equals(PhysicsJoint other) => Id == other.Id && Generation == other.Generation;
        public override bool Equals(object obj) => obj is PhysicsJoint j && Equals(j);
        public override int GetHashCode() => HashCode.Combine(Id, Generation);
    }
}
