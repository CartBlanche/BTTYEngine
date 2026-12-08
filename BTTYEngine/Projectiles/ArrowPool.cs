using System;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Projectiles
{
    public enum ArrowState : byte { None, Flying, InTerrain, InBody }

    /// <summary>An arrow struck something this step. For a body: which registered target, joint and part; the velocity is the one it arrived with.</summary>
    public readonly record struct ArrowHit(int Arrow, ArrowState Where, int Target, int Joint, int Part, Vector3 Point, Vector3 Velocity);

    /// <summary>
    /// Arrows with their own flight (Design_HumanShield.md section 4): long, thin and fast, so not physics bodies. Each step the segment travelled is tested
    /// against the voxel world and the posed parts of every registered target, so nothing is passed through and the point of entry is exact. An arrow in a body
    /// is kept in that joint's frame and moves with it; one in the world stays until its cell goes, then drops. A fixed pool, the oldest reused; no allocation
    /// after setup, and the same shot lands the same way every time.
    /// </summary>
    public sealed class ArrowPool
    {
        struct Arrow
        {
            public ArrowState State;
            public Vector3 Tip, Velocity, Along;
            public float Age;
            public int Target, Joint, Ignore;
            public Matrix Local;
            public Point3 Cell;
        }

        struct Target { public Skeleton Rig; public Matrix[] Joints, Parts; public int[] JointOfPart; }

        readonly VoxelWorld _world;
        readonly Arrow[] _arrows;
        readonly ArrowHit[] _hits;
        readonly Target[] _targets = new Target[8];
        int _targetCount, _next;

        public ArrowPool(VoxelWorld world, int capacity = 16) { _world = world; _arrows = new Arrow[capacity]; _hits = new ArrowHit[capacity]; }

        public float Gravity { get; set; } = 9.81f;
        /// <summary>The share of its speed the air takes each second.</summary>
        public float Drag { get; set; } = 0.05f;
        /// <summary>How far the tip goes into what it hits, world units.</summary>
        public float Bite { get; set; } = 0.1f;
        public float FlightSeconds { get; set; } = 6f;

        public int Capacity => _arrows.Length;
        public int HitCount { get; private set; }
        public ArrowHit Hit(int i) => _hits[i];
        public ArrowState State(int i) => _arrows[i].State;
        public Vector3 Velocity(int i) => _arrows[i].Velocity;

        /// <summary>A character that can be struck, by its live joint and part matrices (the arrays are read each step, not copied).</summary>
        public int AddTarget(Skeleton rig, Matrix[] joints, Matrix[] parts)
        {
            if (_targetCount == _targets.Length) throw new InvalidOperationException("No room for another arrow target.");
            var jointOfPart = new int[rig.Parts.Count];
            for (int j = 0; j < rig.JointCount; j++) if (rig.Joints[j].Part >= 0) jointOfPart[rig.Joints[j].Part] = j;
            _targets[_targetCount] = new Target { Rig = rig, Joints = joints, Parts = parts, JointOfPart = jointOfPart };
            return _targetCount++;
        }

        /// <param name="ignore">A target the arrow cannot hit (whoever shot it), or -1.</param>
        public int Shoot(Vector3 from, Vector3 velocity, int ignore = -1)
        {
            int i = _next; _next = (_next + 1) % _arrows.Length;
            _arrows[i] = new Arrow { State = ArrowState.Flying, Tip = from, Velocity = velocity, Along = Vector3.Normalize(velocity), Ignore = ignore };
            return i;
        }

        public void Clear() { Array.Clear(_arrows); HitCount = 0; _next = 0; }

        /// <summary>The launch velocity from <paramref name="from"/> that, with this gravity and drag stepped at <paramref name="dt"/>, passes through <paramref name="to"/>.</summary>
        public Vector3 Aim(Vector3 from, Vector3 to, float speed, float dt)
        {
            var aimed = to; var velocity = Vector3.UnitZ;
            for (int i = 0; i < 4; i++)
            {
                float flat = Vector2.Distance(new Vector2(from.X, from.Z), new Vector2(aimed.X, aimed.Z));
                float time = Math.Max(0.05f, flat / speed);
                var d = aimed - from;
                velocity = new Vector3(d.X / time, d.Y / time + 0.5f * Gravity * time, d.Z / time);
                // Fly it, and move the aim by however far it passes from the mark.
                var p = from; var v = velocity; float best = float.MaxValue; var nearest = p;
                for (int step = 0; step < 600; step++)
                {
                    var before = p;
                    Fly(ref p, ref v, dt);
                    var leg = p - before;
                    float along = leg.LengthSquared() > 0f ? Math.Clamp(Vector3.Dot(to - before, leg) / leg.LengthSquared(), 0f, 1f) : 0f;
                    var at = before + leg * along;
                    float gap = Vector3.DistanceSquared(at, to);
                    if (gap < best) { best = gap; nearest = at; } else break;
                }
                aimed += to - nearest;
            }
            return velocity;
        }

        void Fly(ref Vector3 position, ref Vector3 velocity, float dt)
        {
            velocity *= Math.Max(0f, 1f - Drag * dt);
            velocity.Y -= Gravity * dt;
            position += velocity * dt;
        }

        public void Update(float dt)
        {
            HitCount = 0;
            for (int i = 0; i < _arrows.Length; i++)
            {
                ref var a = ref _arrows[i];
                if (a.State == ArrowState.InTerrain && _world != null && !_world.GetVoxel(a.Cell.X, a.Cell.Y, a.Cell.Z).Active)
                { a.State = ArrowState.Flying; a.Velocity = Vector3.Zero; a.Age = 0f; }
                if (a.State != ArrowState.Flying) continue;

                var from = a.Tip; var to = from; var velocity = a.Velocity;
                Fly(ref to, ref velocity, dt);
                a.Age += dt;

                float best = float.MaxValue; int target = -1, part = -1; var cell = default(Point3); bool ground = false;
                if (_world != null && VoxelRaycast.Segment(_world, from, to, out float wall, out cell)) { best = wall; ground = true; }
                for (int k = 0; k < _targetCount; k++)
                    if (k != a.Ignore && PoseRaycast.Segment(_targets[k].Rig, _targets[k].Parts, from, to, out float t, out int p) && t < best)
                    { best = t; target = k; part = p; ground = false; }

                a.Velocity = velocity;
                if (velocity.LengthSquared() > 1e-6f) a.Along = Vector3.Normalize(velocity);
                if (!ground && target < 0)
                {
                    a.Tip = to;
                    if (a.Age > FlightSeconds || to.Y < -5f) a.State = ArrowState.None;
                    continue;
                }

                var point = Vector3.Lerp(from, to, best);
                a.Tip = point + a.Along * Bite;
                int joint = -1;
                if (ground) { a.State = ArrowState.InTerrain; a.Cell = cell; }
                else
                {
                    a.State = ArrowState.InBody; a.Target = target;
                    joint = _targets[target].JointOfPart[part]; a.Joint = joint;
                    a.Local = Pointing(a.Tip, a.Along) * Matrix.Invert(_targets[target].Joints[joint]);
                }
                _hits[HitCount++] = new ArrowHit(i, a.State, target, joint, part, point, velocity);
                a.Velocity = Vector3.Zero;
            }
        }

        /// <summary>Where an arrow is now: its tip at the translation, its length running back along the frame's -Z.</summary>
        public Matrix Frame(int i)
        {
            ref var a = ref _arrows[i];
            return a.State == ArrowState.InBody ? a.Local * _targets[a.Target].Joints[a.Joint] : Pointing(a.Tip, a.Along);
        }

        static Matrix Pointing(Vector3 tip, Vector3 along) =>
            Matrix.CreateWorld(tip, -along, MathF.Abs(along.Y) > 0.99f ? Vector3.UnitX : Vector3.Up);
    }
}
