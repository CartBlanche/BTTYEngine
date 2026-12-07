using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using System;
using System.Numerics;

namespace BTTYEngine.Physics
{
    /// <summary>
    /// Narrow phase of the voxel adapter's own simulation. Runs on BEPU worker threads: it reads the arrays the main thread filled
    /// (<see cref="PhysicsShared"/>) and writes nothing shared.
    /// </summary>
    internal struct VoxelNarrowPhase : INarrowPhaseCallbacks
    {
        readonly PhysicsShared _shared;

        public VoxelNarrowPhase(PhysicsShared shared) { _shared = shared; }

        public void Initialize(Simulation simulation) { _shared.Simulation = simulation; }
        public void Dispose() { }

        public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin)
        {
            // At least one side must be dynamic: terrain and the kinematic hero never collide with each other, and two kinematics never do.
            return a.Mobility == CollidableMobility.Dynamic || b.Mobility == CollidableMobility.Dynamic;
        }

        public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;

        public bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold, out PairMaterialProperties pairMaterial)
            where TManifold : unmanaged, IContactManifold<TManifold>
        {
            // BEPU 2.4 limits friction by the normal impulse of one contact, not the sum, so a face of four contacts grips with a quarter of the
            // coefficient (measured: a box holds on a slope up to atan(mu / 4), a sphere up to atan(mu)). Scaling by the contact count restores mu.
            float mu = PairFriction(pair, ref manifold) * Math.Max(1, manifold.Count);
            if (pair.A.Mobility == CollidableMobility.Static || pair.B.Mobility == CollidableMobility.Static) NeutraliseSeamContacts(pair, ref manifold);
            if (pair.A.Mobility == CollidableMobility.Kinematic || pair.B.Mobility == CollidableMobility.Kinematic) RecordPush(workerIndex, pair, ref manifold);
            RecordImpact(workerIndex, pair, ref manifold);
            RecordGround(pair, ref manifold);
            pairMaterial = new PairMaterialProperties { FrictionCoefficient = mu, MaximumRecoveryVelocity = 2f, SpringSettings = new SpringSettings(30f, 1f) };
            if (_shared.SpringBounce)
            {
                // BEPU's recipe for bounce without a restitution coefficient (Demos/BouncinessDemo): a softer, lightly damped contact spring that is allowed
                // to push back at any speed. The livelier of the two bodies' dampings wins; terrain has none.
                float zeta = float.MaxValue;
                if (pair.A.Mobility == CollidableMobility.Dynamic) { float d = _shared.BounceDamping[pair.A.BodyHandle.Value]; if (d >= 0f && d < zeta) zeta = d; }
                if (pair.B.Mobility == CollidableMobility.Dynamic) { float d = _shared.BounceDamping[pair.B.BodyHandle.Value]; if (d >= 0f && d < zeta) zeta = d; }
                if (zeta != float.MaxValue) { pairMaterial.MaximumRecoveryVelocity = 1e6f; pairMaterial.SpringSettings = new SpringSettings(_shared.BounceFrequency, zeta); }
            }
            return true;
        }

        public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold) => true;

        float PairFriction<TManifold>(CollidablePair pair, ref TManifold manifold) where TManifold : unmanaged, IContactManifold<TManifold>
        {
            float fa, fb;
            if (pair.A.Mobility == CollidableMobility.Static || pair.B.Mobility == CollidableMobility.Static)
            {
                // Terrain.
                bool aStatic = pair.A.Mobility == CollidableMobility.Static;
                var body = aStatic ? pair.B : pair.A;
                float fBody = _shared.Friction[body.BodyHandle.Value];
                float fTerrain = _shared.Grip[body.BodyHandle.Value];       // the probe's grip under the body: material, wetness and coating
                if (fTerrain < 0f)
                {
                    // No probe data: the contact point says which voxel (and so which material) was touched.
                    fTerrain = _shared.DefaultFriction;
                    if (manifold.Count > 0)
                    {
                        manifold.GetContact(0, out var offset, out var normal, out _, out _);
                        // The manifold is relative to A. BEPU's contact normal points from B to A, so step along it (static is A) or against it (static is B) to find the terrain voxel.
                        Vector3 at = PositionOf(pair.A) + offset;
                        at += aStatic ? normal * 0.05f : -normal * 0.05f;
                        fTerrain = _shared.FrictionOfMaterial(_shared.TerrainMaterialAt(at));
                    }
                }
                fa = fBody; fb = fTerrain;
            }
            else
            {
                fa = _shared.Friction[pair.A.BodyHandle.Value]; fb = _shared.Friction[pair.B.BodyHandle.Value];
            }
            return MathF.Sqrt(fa * fb);
        }

        // A ball touching terrain from above: note the ground under it for rolling resistance. Writes from several pairs of one ball are harmless (same kind of value).
        void RecordGround<TManifold>(CollidablePair pair, ref TManifold manifold) where TManifold : unmanaged, IContactManifold<TManifold>
        {
            bool aStatic = pair.A.Mobility == CollidableMobility.Static, bStatic = pair.B.Mobility == CollidableMobility.Static;
            if (aStatic == bStatic) return;
            var body = aStatic ? pair.B : pair.A;
            int h = body.BodyHandle.Value;
            if (!_shared.Rolls[h]) return;
            for (int i = 0; i < manifold.Count; i++)
            {
                manifold.GetContact(i, out var offset, out var normal, out var depth, out _);
                Vector3 up = aStatic ? -normal : normal;                    // from the terrain into the body
                if (depth < -0.01f || up.Y < 0.7f) continue;
                _shared.Ground[h] = 1 + _shared.TerrainMaterialAt(PositionOf(pair.A) + offset - up * 0.05f);
                return;
            }
        }

        // A hard contact: the closing speed along the normal, from the velocities before the solver changes them, for any contact that will touch
        // within this step (speculative contacts count: a fast body is stopped exactly at the surface, so the next step would read zero).
        void RecordImpact<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold) where TManifold : unmanaged, IContactManifold<TManifold>
        {
            bool aStatic = pair.A.Mobility == CollidableMobility.Static, bStatic = pair.B.Mobility == CollidableMobility.Static;
            var bodies = _shared.Simulation.Bodies;
            Vector3 vA = aStatic ? Vector3.Zero : bodies.GetBodyReference(pair.A.BodyHandle).Velocity.Linear;
            Vector3 vB = bStatic ? Vector3.Zero : bodies.GetBodyReference(pair.B.BodyHandle).Velocity.Linear;
            float dt = _shared.StepDt, best = 0f; int bi = -1;
            for (int i = 0; i < manifold.Count; i++)
            {
                manifold.GetContact(i, out _, out var normal, out var depth, out _);
                float closing = Vector3.Dot(vB - vA, normal);               // BEPU's normal points from B to A
                if (closing > best && depth + closing * dt >= -0.01f) { best = closing; bi = i; }
            }
            if (bi < 0 || best < _shared.MinImpactSpeed) return;

            manifold.GetContact(bi, out var offset, out var n, out _, out _);
            Vector3 point = PositionOf(pair.A) + offset;
            int slotA = aStatic ? -1 : _shared.SlotOfHandle[pair.A.BodyHandle.Value], slotB = bStatic ? -1 : _shared.SlotOfHandle[pair.B.BodyHandle.Value];
            byte matA = aStatic ? _shared.TerrainMaterialAt(point - n * 0.05f) : _shared.Material[pair.A.BodyHandle.Value];
            byte matB = bStatic ? _shared.TerrainMaterialAt(point - n * 0.05f) : _shared.Material[pair.B.BodyHandle.Value];
            // Report with a body as A and the normal pointing from B (or the terrain) into A.
            if (aStatic || (!bStatic && slotB < slotA))
            { (slotA, slotB) = (slotB, slotA); (matA, matB) = (matB, matA); n = -n; }
            int w = workerIndex < _shared.ImpactCount.Length ? workerIndex : 0, c = _shared.ImpactCount[w];
            if (c >= _shared.Impact[w].Length) { _shared.ImpactDropped[w]++; return; }
            _shared.Impact[w][c] = new PhysicsShared.ImpactRecord { SlotA = slotA, SlotB = slotB, Point = point, Normal = n, Speed = best, MaterialA = matA, MaterialB = matB };
            _shared.ImpactCount[w] = c + 1;
        }

        // A kinematic body (the hero) touching a dynamic one: remember who, which way and how hard he presses, for the controller.
        void RecordPush<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold) where TManifold : unmanaged, IContactManifold<TManifold>
        {
            bool aPusher = pair.A.Mobility == CollidableMobility.Kinematic;
            var pusher = aPusher ? pair.A : pair.B; var other = aPusher ? pair.B : pair.A;
            if (other.Mobility != CollidableMobility.Dynamic) return;
            float deepest = float.MinValue; Vector3 n = Vector3.Zero;
            for (int i = 0; i < manifold.Count; i++)
            {
                manifold.GetContact(i, out _, out var normal, out var depth, out _);
                if (depth > deepest) { deepest = depth; n = normal; }
            }
            if (deepest < -0.02f) return;                       // a speculative contact, not touching yet
            if (aPusher) n = -n;                                // BEPU's normal points from B to A; we want pusher to body
            var bodies = _shared.Simulation.Bodies;
            float pressing = MathF.Max(0f, Vector3.Dot(bodies.GetBodyReference(pusher.BodyHandle).Velocity.Linear, n));     // his own speed into it: a pushed crate soon moves with him
            int w = workerIndex < _shared.PushCount.Length ? workerIndex : 0, c = _shared.PushCount[w];
            if (c >= _shared.Push[w].Length) return;
            _shared.Push[w][c] = new PhysicsShared.PushRecord { PusherSlot = _shared.SlotOfHandle[pusher.BodyHandle.Value], BodySlot = _shared.SlotOfHandle[other.BodyHandle.Value], Normal = n, Pressing = pressing };
            _shared.PushCount[w] = c + 1;
        }

        // Contacts on the faces where two merged boxes meet are not terrain surface: push them far away so they carry no force.
        void NeutraliseSeamContacts<TManifold>(CollidablePair pair, ref TManifold manifold) where TManifold : unmanaged, IContactManifold<TManifold>
        {
            bool aStatic = pair.A.Mobility == CollidableMobility.Static;
            Vector3 origin = PositionOf(pair.A);
            for (int i = 0; i < manifold.Count; i++)
            {
                manifold.GetContact(i, out var offset, out var normal, out _, out _);
                Vector3 outward = aStatic ? -normal : normal;       // from the terrain towards the body (BEPU's normal points from B to A)
                if (_shared.IsInternalFace(origin + offset, outward)) manifold.GetDepth(ref manifold, i) = -1e4f;
            }
        }

        // The manifold's offsets are relative to A's position, body or static.
        Vector3 PositionOf(CollidableReference r) => r.Mobility == CollidableMobility.Static
            ? _shared.Simulation.Statics.GetStaticReference(r.StaticHandle).Pose.Position
            : _shared.Simulation.Bodies.GetBodyReference(r.BodyHandle).Pose.Position;
    }
}
