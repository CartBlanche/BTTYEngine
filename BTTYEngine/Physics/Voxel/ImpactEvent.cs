using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    /// <summary>
    /// A hard contact, reported once (not every step it lasts). A blittable struct read from <see cref="VoxelPhysics.Impacts"/> after the step.
    /// <see cref="A"/> is always a body; <see cref="B"/> is none when A hit terrain, and <see cref="MaterialB"/> is then the terrain voxel's material.
    /// </summary>
    public readonly struct ImpactEvent
    {
        public readonly PhysicsBody A, B;
        /// <summary>World position of the deepest or fastest contact.</summary>
        public readonly Vector3 Point;
        /// <summary>Unit surface normal pointing away from what A hit (from B or the terrain, into A): up for a crate landing on a floor.</summary>
        public readonly Vector3 Normal;
        /// <summary>Closing speed along the normal just before the solver changes the velocities, metres per second.</summary>
        public readonly float ApproachSpeed;
        public readonly byte MaterialA, MaterialB;

        public ImpactEvent(PhysicsBody a, PhysicsBody b, Vector3 point, Vector3 normal, float approachSpeed, byte materialA, byte materialB)
        { A = a; B = b; Point = point; Normal = normal; ApproachSpeed = approachSpeed; MaterialA = materialA; MaterialB = materialB; }
    }
}
