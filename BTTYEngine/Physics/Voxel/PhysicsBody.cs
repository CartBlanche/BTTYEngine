using System;

namespace BTTYEngine.Physics
{
    /// <summary>
    /// An opaque handle to a body in a <see cref="VoxelPhysics"/>. Game code holds this and never sees BEPU types. The generation makes a stale handle
    /// (the body was removed and its slot reused) detectable instead of silently pointing at another body.
    /// </summary>
    public readonly struct PhysicsBody : IEquatable<PhysicsBody>
    {
        public readonly int Id;
        public readonly int Generation;

        internal PhysicsBody(int id, int generation) { Id = id; Generation = generation; }

        public static PhysicsBody None => default;
        public bool IsNone => Generation == 0;

        public bool Equals(PhysicsBody other) => Id == other.Id && Generation == other.Generation;
        public override bool Equals(object obj) => obj is PhysicsBody b && Equals(b);
        public override int GetHashCode() => HashCode.Combine(Id, Generation);
        public static bool operator ==(PhysicsBody a, PhysicsBody b) => a.Equals(b);
        public static bool operator !=(PhysicsBody a, PhysicsBody b) => !a.Equals(b);
        public override string ToString() => IsNone ? "PhysicsBody(none)" : $"PhysicsBody({Id}.{Generation})";
    }
}
