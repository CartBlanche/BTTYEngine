using System;
using BepuPhysics;
using BTTYEngine.Chemistry;
using BTTYEngine.Fluids;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    /// <summary>A body going into water: where it was, how fast it was falling and how wide it is, for ripples and sound.</summary>
    public readonly struct Splash
    {
        public readonly PhysicsBody Body;
        public readonly Vector3 Position;
        public readonly float Speed, Radius;
        public Splash(PhysicsBody body, Vector3 position, float speed, float radius) { Body = body; Position = position; Speed = speed; Radius = radius; }
    }

    // P6: water and moving air on the bodies (design 4.2). Main thread, before the workers run; the couplers know nothing of the physics engine.
    public sealed partial class VoxelPhysics
    {
        /// <summary>Water the bodies float and drift in. Null = none. Step it on the clock before the physics.</summary>
        public FluidSim Fluid { get; set; }
        /// <summary>Moving air (wind, hot air over fires) that carries light, wide bodies. Still air is left out, so throws are unchanged by it.</summary>
        public AirField Air { get; set; }

        /// <summary>Share of the body (0 to 1) that was under water at the last step.</summary>
        public float GetSubmerged(PhysicsBody body) => TrySlot(body, out int id) ? _slots[id].Submerged : 0f;

        /// <summary>A body has hit the water. Raised on the main thread inside the step: do not create or remove bodies in the handler.</summary>
        public event Action<Splash> Splashed;

        /// <summary>Fills <paramref name="into"/> with the dynamic bodies whose centre is within the radius, in a fixed order, and returns how many.</summary>
        public int BodiesWithin(Vector3 centre, float radius, Span<PhysicsBody> into)
        {
            int n = 0;
            for (int s = 0; s < _slotHighWater && n < into.Length; s++)
            {
                ref var slot = ref _slots[s];
                if (!slot.InUse || slot.Kinematic) continue;
                if (Vector3.DistanceSquared(FromNum(Simulation.Bodies.GetBodyReference(slot.Handle).Pose.Position), centre) <= radius * radius)
                    into[n++] = new PhysicsBody(s, slot.Generation);
            }
            return n;
        }

        // The area a body shows a blast: what the air can push on if that was given, else its average cross section.
        internal float BlastArea(PhysicsBody body) => !TrySlot(body, out int id) ? 0f : _slots[id].DragArea > 0f ? _slots[id].DragArea : _slots[id].Section;

        const float SplashSpeed = 1f;                  // metres per second downwards before an entry counts (a bobbing body does not)
        const float WaterDragShape = 0.3f;             // drag coefficient for pushing through water, growing with the square of the speed
        const float SurfaceDamping = 0.8f;             // how much of a floater's bounce the surface takes (it goes into waves)
        const float WakeAcceleration = 0.5f;           // metres per second squared a force needs to wake a sleeping body
        const float MaxSpinChange = 2f;                // radians per second the water may add in one step (thin things have very little inertia)
        const float StillAir = 0.1f;

        static readonly Vector3[] CoarseBox = FluidCoupler.BoxSamples(Vector3.One, 3), FineBox = FluidCoupler.BoxSamples(Vector3.One, 5), Ball = FluidCoupler.SphereSamples(1f, 5);
        readonly Vector3[] _samples = new Vector3[125];

        partial void BeforeTimestep(float dt)
        {
            if (Fluid == null && Air == null) return;
            var bodies = Simulation.Bodies;
            for (int s = 0; s < _slotHighWater; s++)
            {
                ref var slot = ref _slots[s];
                if (!slot.InUse || slot.Kinematic) continue;
                var body = bodies.GetBodyReference(slot.Handle);
                var position = FromNum(body.Pose.Position);
                var q = FromNum(body.Pose.Orientation);
                bool awake = body.Awake;
                var velocity = awake ? FromNum(body.Velocity.Linear) : Vector3.Zero;
                var spin = awake ? FromNum(body.Velocity.Angular) : Vector3.Zero;

                Vector3 lift = Vector3.Zero, drag = Vector3.Zero, moment = Vector3.Zero, wind = Vector3.Zero;
                var current = Vector3.Zero;
                float under = 0f, before = slot.Submerged;
                if (Fluid != null && slot.Displacement > 0f)
                {
                    int count = Samples(in slot, q);
                    var f = FluidCoupler.Evaluate(Fluid, position, velocity, spin, new ReadOnlySpan<Vector3>(_samples, 0, count), slot.Displacement, slot.Mass);
                    under = f.Submerged;
                    if (under > 0f)
                    {
                        lift = f.Buoyancy / slot.Mass;
                        drag = f.Drag / slot.Mass;
                        current = f.Current;
                        moment = Vector3.Cross(f.CentreOfBuoyancy - position, f.Buoyancy);
                    }
                }
                slot.Submerged = under;
                if (under > 0f && before <= 0f && -velocity.Y > SplashSpeed)
                    Splashed?.Invoke(new Splash(new PhysicsBody(s, slot.Generation), position, -velocity.Y, slot.Radius));
                if (Air != null && slot.DragArea > 0f && under < 1f && Air.VelocityAt(position).LengthSquared() > StillAir * StillAir)
                    wind = AirCoupler.Evaluate(Air, position, velocity, slot.Mass, slot.DragArea, 1f, dt) * (1f - under);

                if (under <= 0f && wind == Vector3.Zero && before <= 0f) continue;
                if (!awake)
                {
                    // Wake only for a real change: pushed up or along, or the water that held it has gone. A calm world stays asleep.
                    float rising = under > 0f ? lift.Y + _cfg.Gravity.Y * slot.GravityScale : 0f;
                    bool moved = rising > WakeAcceleration || drag.Length() > WakeAcceleration || wind.Length() > WakeAcceleration || under < before - 0.05f;
                    if (!moved) continue;
                    Simulation.Awakener.AwakenBody(slot.Handle);
                }
                ref var v = ref body.Velocity;
                v.Linear += ToNum((lift + drag + wind) * dt);
                if (under > 0f)
                {
                    Resist(ref v, in slot, ToNum(current), under, dt);
                    Turn(body, ref slot, moment, under, q, dt);
                }
            }
        }

        // What soaks up the energy: the resistance of pushing water aside (by the square of the speed through it) and, while it breaks the surface, damping
        // of the bobbing matched to how stiffly the water springs it back. Both only ever slow it, however long the step.
        void Resist(ref BodyVelocity v, in Slot slot, System.Numerics.Vector3 current, float under, float dt)
        {
            var relative = v.Linear - current;
            float k = 0.5f * Fluid.Density * WaterDragShape * slot.Section * under / slot.Mass;
            relative /= 1f + k * relative.Length() * dt;
            if (under < 1f)
            {
                float stiffness = Fluid.Density * FluidCoupler.Gravity * slot.Displacement / slot.Mass / MathF.Max(0.05f, 2f * slot.BottomOffset);
                relative.Y /= 1f + SurfaceDamping * MathF.Sqrt(stiffness) * dt;
            }
            v.Linear = relative + current;
        }

        // The lift turns the body through its own inertia; the water then damps the spin (as the fluid's angular drag, never past stopping it).
        void Turn(BodyReference body, ref Slot slot, Vector3 moment, float under, Quaternion q, float dt)
        {
            var i = body.LocalInertia.InverseInertiaTensor;
            var local = Vector3.Transform(moment, Quaternion.Conjugate(q));
            var change = Vector3.Transform(new Vector3(
                i.XX * local.X + i.YX * local.Y + i.ZX * local.Z,
                i.YX * local.X + i.YY * local.Y + i.ZY * local.Z,
                i.ZX * local.X + i.ZY * local.Y + i.ZZ * local.Z), q) * dt;
            float size = change.Length();
            if (size > MaxSpinChange) change *= MaxSpinChange / size;
            float rate = Fluid.AngularDrag * under * slot.Mass * (i.XX + i.YY + i.ZZ) / 3f;
            ref var v = ref body.Velocity;
            v.Angular = (v.Angular + ToNum(change)) * MathF.Max(0f, 1f - MathF.Min(rate * dt, 0.5f));
        }

        // Sample points filling the shape, turned with the body, so a tipped body is lifted where it really is under water.
        int Samples(in Slot slot, Quaternion q)
        {
            Vector3[] unit; Vector3 half;
            var size = slot.ShapeSize;
            if (slot.ShapeKind == BodyShape.Sphere) { unit = Ball; half = new Vector3(size.X); }
            else
            {
                half = slot.ShapeKind == BodyShape.Box ? size : new Vector3(size.X, size.Y + size.X, size.X);
                unit = slot.Radius > 0.5f ? FineBox : CoarseBox;
            }
            for (int k = 0; k < unit.Length; k++) _samples[k] = Vector3.Transform(unit[k] * half, q);
            return unit.Length;
        }

        // Called when a body is made: what it displaces and what the air can push on.
        void SetForceShape(ref Slot slot, in BodySpec spec, float mass, float density)
        {
            slot.Displacement = spec.Displacement > 0f ? spec.Displacement : spec.Displacement < 0f ? 0f : MathF.Min(spec.Volume, mass / density);
            var h = spec.Size;
            // The average area a convex shape shows is a quarter of its surface.
            float area = spec.Shape == BodyShape.Sphere ? MathF.PI * h.X * h.X
                : spec.Shape == BodyShape.Box ? 2f * (h.X * h.Y + h.Y * h.Z + h.Z * h.X)
                : MathF.PI * h.X * (h.X + h.Y);
            slot.Section = area;
            slot.DragArea = spec.DragArea > 0f ? spec.DragArea : spec.DragArea < 0f ? 0f : area;
        }
    }
}
