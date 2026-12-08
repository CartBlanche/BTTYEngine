using System;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    /// <summary>
    /// The pieces of something that broke: small expendable bodies that scatter, lie for a while and go. A fixed number of places, the oldest reused;
    /// nothing is allocated after construction. The game draws them.
    /// </summary>
    public sealed class ShardBurst
    {
        const int Group = 2;                    // shards pass through each other

        readonly VoxelPhysics _physics;
        readonly PhysicsBody[] _bodies;
        readonly float[] _left;
        int _next;
        SimRng _rng;                            // a struct: not readonly, or it would repeat itself

        public ShardBurst(VoxelPhysics physics, int capacity = 48, ulong seed = 7)
        {
            _physics = physics ?? throw new ArgumentNullException(nameof(physics));
            _bodies = new PhysicsBody[capacity]; _left = new float[capacity]; _rng = new SimRng(seed);
        }

        public int Capacity => _bodies.Length;
        public Vector3 HalfExtents { get; set; } = new Vector3(0.07f, 0.035f, 0.035f);
        public float Mass { get; set; } = 0.02f;
        public float Seconds { get; set; } = 3.5f;
        public float Scatter { get; set; } = 3.5f;

        /// <summary>Breaks at <paramref name="at"/>: the thing was moving at <paramref name="velocity"/> into a surface whose way out is <paramref name="away"/>.</summary>
        public void Burst(Vector3 at, Vector3 velocity, Vector3 away, int count, byte material = 0)
        {
            var carried = (velocity - away * (2f * Math.Min(0f, Vector3.Dot(velocity, away)))) * 0.15f;
            for (int i = 0; i < count; i++)
            {
                int s = _next; _next = (_next + 1) % _bodies.Length;
                Release(s);
                var spread = new Vector3(_rng.NextFloat(-1f, 1f), _rng.NextFloat(-0.4f, 1f), _rng.NextFloat(-1f, 1f));
                _bodies[s] = _physics.Create(BodySpec.Box(HalfExtents, at + away * 0.12f + spread * 0.06f) with
                {
                    Velocity = carried + (away + spread) * (Scatter * _rng.NextFloat(0.4f, 1f)),
                    AngularVelocity = spread * 14f, Mass = Mass, Material = material, Expendable = true, DragArea = -1f,
                    CollisionGroup = Group, CollisionIgnore = 1u,
                });
                _left[s] = _bodies[s].IsNone ? 0f : Seconds * _rng.NextFloat(0.8f, 1f);
            }
        }

        public void Update(float dt)
        {
            for (int s = 0; s < _bodies.Length; s++)
                if (_left[s] > 0f && (_left[s] -= dt) <= 0f) Release(s);
        }

        public void Clear()
        {
            for (int s = 0; s < _bodies.Length; s++) Release(s);
        }

        void Release(int s)
        {
            if (_physics.IsAlive(_bodies[s])) _physics.Remove(_bodies[s]);
            _bodies[s] = PhysicsBody.None; _left[s] = 0f;
        }

        public bool TryGet(int index, out Vector3 position, out Quaternion orientation)
        {
            if (_left[index] > 0f && _physics.IsAlive(_bodies[index]))
            {
                position = _physics.GetPosition(_bodies[index]); orientation = _physics.GetOrientation(_bodies[index]);
                return true;
            }
            position = default; orientation = Quaternion.Identity;
            return false;
        }
    }
}
