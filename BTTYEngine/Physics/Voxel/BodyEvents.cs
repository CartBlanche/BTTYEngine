using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    public enum RemoveReason : byte
    {
        /// <summary>The body fell below the world floor or far outside the loaded area.</summary>
        FellOutOfWorld,
        /// <summary>The body cap was reached and this was the oldest expendable body.</summary>
        Recycled,
    }

    /// <summary>Reported when the adapter (not the owner) removes a body. The handle is already stale.</summary>
    public readonly struct BodyRemoval
    {
        public readonly PhysicsBody Body;
        public readonly object Owner;
        public readonly RemoveReason Reason;
        public readonly Vector3 Position;
        public BodyRemoval(PhysicsBody body, object owner, RemoveReason reason, Vector3 position) { Body = body; Owner = owner; Reason = reason; Position = position; }
    }

    /// <summary>
    /// A kinematic body (the hero) pressing on a dynamic body this step. Reported every step the two touch, with what the controller needs for
    /// <see cref="PushResistance"/>: the body, its mass and how fast the pusher moves into it.
    /// </summary>
    public readonly struct PushContact
    {
        public readonly PhysicsBody Pusher, Body;
        /// <summary>Unit vector from the pusher towards the body.</summary>
        public readonly Vector3 Normal;
        /// <summary>The pusher's own speed along <see cref="Normal"/>, metres per second (0 when he is moving away). Not the relative speed: a pushed crate soon moves with him.</summary>
        public readonly float Pressing;
        /// <summary>Kilograms.</summary>
        public readonly float Mass;
        public PushContact(PhysicsBody pusher, PhysicsBody body, Vector3 normal, float pressing, float mass) { Pusher = pusher; Body = body; Normal = normal; Pressing = pressing; Mass = mass; }
    }
}
