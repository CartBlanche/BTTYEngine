using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using System;
using System.Runtime.CompilerServices;
using BNum = System.Numerics;

namespace BTTYEngine.Physics
{
    /// <summary>
    /// Real rigid body physics for the voxel world (design: Design_BepuAdapter.md). An <see cref="ISimSystem"/> on the shared clock that owns its
    /// own BEPU simulation, builds terrain colliders lazily from <see cref="VoxelWorld"/> and keeps every BEPU type inside. Game code holds
    /// <see cref="PhysicsBody"/> handles. All calls are made on the main thread, between steps.
    /// </summary>
    public sealed partial class VoxelPhysics : ISimSystem, IDisposable
    {
        struct Slot
        {
            public bool InUse;
            public int Generation;
            public BodyHandle Handle;
            public TypedIndex Shape;
            public bool Kinematic, Expendable;
            public bool RestitutionFixed; public float Restitution, Radius, Mass, GravityScale, LinearDamping, AngularDamping;
            public byte Material;
            public float BottomOffset, SlipWet, BaseFriction;
            public BodyShape ShapeKind; public Vector3 ShapeSize; public bool FrictionFixed;
            public long CreatedOrder;
            public Chemistry.ChemistryBody Chemistry;
            public object Owner;
        }

        readonly VoxelWorld _world;
        readonly DefinitionDb _db;
        readonly VoxelPhysicsConfig _cfg;
        readonly Telemetry _telemetry;
        readonly BufferPool _pool = new BufferPool();
        readonly PhysicsShared _shared = new PhysicsShared();
        readonly TerrainColliders _terrain;
        readonly Slot[] _slots;
        readonly int[] _freeSlots;
        int _freeCount, _slotHighWater;
        int _dynamicCount, _kinematicCount;
        long _createCounter, _stepIndex;
        bool _inStep, _disposed;
        float _lastDt = 1f / 60f;
        readonly PushContact[] _pushOut = new PushContact[128];
        int _pushOutCount;
        readonly int[] _removeScratch;
        readonly ImpactEvent[] _impactOut; readonly PhysicsShared.ImpactRecord[] _impactScratch;
        int _impactOutCount;
        // Cooldown per pair: open addressing, key = both bodies' slot and generation packed, value = the step it last reported.
        const int CooldownSize = 1024, CooldownProbe = 8;
        readonly ulong[] _cooldownKey = new ulong[CooldownSize]; readonly long[] _cooldownStep = new long[CooldownSize];

        /// <summary>The BEPU simulation. Internal: it must not leak into game code.</summary>
        internal Simulation Simulation { get; }

        public VoxelPhysics(VoxelWorld world, DefinitionDb db = null, VoxelPhysicsConfig config = null, Telemetry telemetry = null)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _db = db; _cfg = config ?? new VoxelPhysicsConfig(); _telemetry = telemetry;
            if (_cfg.Divisor < 1) throw new ArgumentOutOfRangeException(nameof(config), "Divisor must be 1 or more.");

            _shared.DefaultFriction = _cfg.DefaultFriction;
            if (db != null) foreach (var m in db.Materials) { _shared.MaterialFriction[m.Id] = m.Friction; _materialRestitution[m.Id] = m.Restitution; _materialRolling[m.Id] = m.RollingResistance; }

            Simulation = Simulation.Create(_pool, new VoxelNarrowPhase(_shared), new VoxelPoseIntegrator(ToNum(_cfg.Gravity)),
                new SolveDescription(_cfg.VelocityIterations, _cfg.Substeps));
            _terrain = new TerrainColliders(world, Simulation, _pool, _shared, _cfg.TerrainBuilder ?? new MergedBoxTerrainBuilder());

            int cap = _cfg.MaxBodies + _cfg.MaxKinematic;
            _slots = new Slot[cap]; _freeSlots = new int[cap]; _removeScratch = new int[cap];
            _shared.ConfigureWorkers(1, 64, Math.Max(1, _cfg.EventBufferCapacity));
            _shared.MinImpactSpeed = _cfg.MinImpactSpeed;
            _impactOut = new ImpactEvent[Math.Max(1, _cfg.EventBufferCapacity)]; _impactScratch = new PhysicsShared.ImpactRecord[Math.Max(1, _cfg.EventBufferCapacity)];
            InitStats();
        }

        partial void InitStats();

        // ------------------------------------------------------------------------------------------------ ISimSystem

        public string Name => _cfg.SystemName;
        public int Divisor => _cfg.Divisor;

        /// <summary>Dynamic bodies alive.</summary>
        public int BodyCount => _dynamicCount;
        public int KinematicCount => _kinematicCount;
        public int BuiltChunkCount => _terrain.BuiltChunkCount;
        public long TerrainBuilds => _terrain.BuildCount;
        public long TerrainRebuilds => _terrain.RebuildCount;
        public double LastTerrainBuildMs => _terrain.LastBuildMs;
        public long StepsRun => _stepIndex;

        public void Step(in SimStep step)
        {
            if (_disposed || step.Dt <= 0f) return;
            _inStep = true;
            try
            {
                _lastDt = step.Dt;
                _stepIndex++;
                _shared.StepDt = step.Dt;
                PrepareStep(step.Dt);
                Simulation.Timestep(step.Dt);
                ApplyRollingResistance(step.Dt);
                AfterStep(step);
            }
            finally { _inStep = false; }
        }

        void PrepareStep(float dt)
        {
            UpdateTerrain(dt);
            RefreshFriction();
            ApplyPerBodyForces(dt);
            BeforeTimestep(dt);
        }

        partial void BeforeTimestep(float dt);

        /// <summary>
        /// Where the grip under a body comes from (surface material, wetness, slippery coatings): usually a <see cref="Chemistry.ChemistryGripProbe"/>.
        /// Read on the main thread once per step. Without one, terrain friction comes from the material of the voxel touched.
        /// </summary>
        public Animation.IGripProbe GripProbe { get; set; }
        partial void AfterStepExtra(in SimStep step);

        // Design 4.3 step 5: read what the workers gathered, write poses back, then remove what must go (never during the step).
        void AfterStep(in SimStep step)
        {
            AfterStepExtra(step);
            MergePushContacts();
            GatherImpacts(step.Dt);
            var bodies = Simulation.Bodies;
            int removing = 0;
            float minX = -_cfg.OutsideMargin, maxX = _world.X_SIZE * Voxel.SIZE + _cfg.OutsideMargin;
            float minZ = -_cfg.OutsideMargin, maxZ = _world.Z_SIZE * Voxel.SIZE + _cfg.OutsideMargin;
            for (int s = 0; s < _slotHighWater; s++)
            {
                ref var slot = ref _slots[s];
                if (!slot.InUse) continue;
                var p = bodies.GetBodyReference(slot.Handle).Pose.Position;
                if (slot.Chemistry != null) slot.Chemistry.Position = FromNum(p);
                if (!slot.Kinematic && (p.Y < _cfg.WorldFloorY || p.X < minX || p.X > maxX || p.Z < minZ || p.Z > maxZ || float.IsNaN(p.X + p.Y + p.Z)))
                    _removeScratch[removing++] = s;
            }
            for (int k = 0; k < removing; k++) RemoveSlot(_removeScratch[k], RemoveReason.FellOutOfWorld);
        }

        // Merge the workers' hits, put them in a fixed order (so a replay and a multi threaded run agree), drop repeats of the same pair inside the cooldown.
        void GatherImpacts(float dt)
        {
            _impactOutCount = 0;
            int n = 0;
            for (int w = 0; w < _shared.Impact.Length; w++)
            {
                for (int i = 0; i < _shared.ImpactCount[w]; i++)
                {
                    if (n < _impactScratch.Length) _impactScratch[n++] = _shared.Impact[w][i]; else DroppedImpacts++;
                }
                DroppedImpacts += _shared.ImpactDropped[w];
                _shared.ImpactCount[w] = 0; _shared.ImpactDropped[w] = 0;
            }
            // Insertion sort by (A, B, fastest first): a handful of entries.
            for (int i = 1; i < n; i++)
            {
                var x = _impactScratch[i]; int j = i - 1;
                while (j >= 0 && ImpactBefore(in x, in _impactScratch[j])) { _impactScratch[j + 1] = _impactScratch[j]; j--; }
                _impactScratch[j + 1] = x;
            }
            long cooldownSteps = Math.Max(1, (long)MathF.Ceiling(_cfg.ImpactCooldownSeconds / dt));
            for (int i = 0; i < n && _impactOutCount < _impactOut.Length; i++)
            {
                ref var rec = ref _impactScratch[i];
                ref var a = ref _slots[rec.SlotA];
                if (!_shared.SpringBounce) ApplyRestitution(in rec);
                ulong key = ((ulong)Pack(rec.SlotA, a.Generation) << 32) | Pack(rec.SlotB, rec.SlotB >= 0 ? _slots[rec.SlotB].Generation : 0);
                if (!ClaimCooldown(key, cooldownSteps)) continue;
                var b = rec.SlotB >= 0 ? new PhysicsBody(rec.SlotB, _slots[rec.SlotB].Generation) : PhysicsBody.None;
                _impactOut[_impactOutCount++] = new ImpactEvent(new PhysicsBody(rec.SlotA, a.Generation), b, FromNum(rec.Point), FromNum(rec.Normal), rec.Speed, rec.MaterialA, rec.MaterialB);
                ImpactsReported++;
            }
        }

        /// <summary>How bounce is made: <see cref="BounceMode.Impulse"/> reflects the velocity after a hard terrain hit; <see cref="BounceMode.Spring"/> softens the contact spring of bouncy bodies (BEPU's BouncinessDemo recipe).</summary>
        public BounceMode Bounce
        {
            get => _shared.SpringBounce ? BounceMode.Spring : BounceMode.Impulse;
            set
            {
                bool spring = value == BounceMode.Spring;
                _shared.SpringBounce = spring;
                // A spring contact is only lively when the solver runs fast compared with the contact (BEPU's demo uses 8 substeps of 1 iteration), so spring mode
                // trades the configured substeps for those (the same total iterations as the defaults).
                Simulation.Solver.SubstepCount = spring ? SpringSubsteps : _cfg.Substeps;
                Simulation.Solver.VelocityIterationCount = spring ? 1 : _cfg.VelocityIterations;
            }
        }
        const int SpringSubsteps = 8;
        /// <summary>Contact spring frequency (Hz) used in spring mode. Higher is stiffer and more faithful to the ideal bounce only with more substeps.</summary>
        public float SpringBounceFrequency { get => _shared.BounceFrequency; set => _shared.BounceFrequency = Math.Max(1f, value); }

        // A spring contact returns exp(-pi z / sqrt(1 - z^2)) of the approach speed (z = damping ratio); this inverts it for a wanted restitution.
        static float DampingForRestitution(float e)
        {
            if (e <= 0f) return -1f;
            if (e >= 1f) return 0f;
            float l = MathF.Log(e);
            return -l / MathF.Sqrt(MathF.PI * MathF.PI + l * l);
        }

        readonly float[] _materialRestitution = new float[256];
        readonly float[] _materialRolling = new float[256];

        // BEPU has no rolling resistance, so a ball would roll for ever. A ball that touched the ground in the last step loses r x g of horizontal speed per second,
        // taken from travel and spin together so it keeps rolling rather than skidding. r is the higher of the ball's and the ground's material.
        void ApplyRollingResistance(float dt)
        {
            float g = _cfg.Gravity.Length();
            for (int id = 0; id < _slotHighWater; id++)
            {
                ref var slot = ref _slots[id];
                if (!slot.InUse || slot.Kinematic) continue;
                int hv = slot.Handle.Value, ground = _shared.Ground[hv];
                if (ground == 0) continue;
                _shared.Ground[hv] = 0;
                float r = MathF.Max(_materialRolling[slot.Material], _materialRolling[ground - 1]);
                if (r <= 0f) continue;
                var body = Simulation.Bodies.GetBodyReference(slot.Handle);
                if (!body.Awake) continue;
                var v = body.Velocity.Linear;
                float speed = MathF.Sqrt(v.X * v.X + v.Z * v.Z);
                if (speed < 1e-4f) continue;
                float keep = MathF.Max(0f, speed - r * g * dt) / speed;
                body.Velocity.Linear = new System.Numerics.Vector3(v.X * keep, v.Y, v.Z * keep);
                body.Velocity.Angular *= keep;
            }
        }

        // BEPU 2.4 has no restitution: after a hard hit the two sides are given a separating speed of e x the approach speed along the normal, by one impulse shared by
        // mass, so momentum is kept (terrain and kinematic bodies do not move). It only ever adds speed up to that target, so a body touching two terrain boxes bounces
        // once. Runs before the cooldown so every real bounce counts. Linear velocities only: an off centre hit does not add or remove spin.
        void ApplyRestitution(in PhysicsShared.ImpactRecord rec)
        {
            ref var a = ref _slots[rec.SlotA];
            float e = MathF.Max(a.Restitution, rec.SlotB >= 0 ? _slots[rec.SlotB].Restitution : _materialRestitution[rec.MaterialB]);
            if (e <= 0f) return;
            float invA = a.Kinematic ? 0f : 1f / a.Mass, invB = 0f;
            var bodyA = Simulation.Bodies.GetBodyReference(a.Handle);
            BodyReference bodyB = default; var velocityB = System.Numerics.Vector3.Zero;
            if (rec.SlotB >= 0)
            {
                ref var b = ref _slots[rec.SlotB];
                invB = b.Kinematic ? 0f : 1f / b.Mass;
                bodyB = Simulation.Bodies.GetBodyReference(b.Handle);
                velocityB = bodyB.Velocity.Linear;
            }
            if (invA + invB <= 0f) return;
            var n = rec.Normal;                                                              // from B (or the terrain) into A
            // A character walking into something pushes it; he does not strike it like a bat. No bounce when the kinematic side is the one moving in.
            if (a.Kinematic && System.Numerics.Vector3.Dot(bodyA.Velocity.Linear, -n) > 0.1f) return;
            if (rec.SlotB >= 0 && _slots[rec.SlotB].Kinematic && System.Numerics.Vector3.Dot(velocityB, n) > 0.1f) return;
            float separating = System.Numerics.Vector3.Dot(bodyA.Velocity.Linear - velocityB, n), target = e * rec.Speed;
            if (separating >= target) return;
            var impulse = n * ((target - separating) / (invA + invB));
            if (invA > 0f) { bodyA.Awake = true; bodyA.Velocity.Linear += impulse * invA; }
            if (invB > 0f) { bodyB.Awake = true; bodyB.Velocity.Linear -= impulse * invB; }
        }

        static bool ImpactBefore(in PhysicsShared.ImpactRecord x, in PhysicsShared.ImpactRecord y)
        {
            if (x.SlotA != y.SlotA) return x.SlotA < y.SlotA;
            if (x.SlotB != y.SlotB) return x.SlotB < y.SlotB;
            if (x.Speed != y.Speed) return x.Speed > y.Speed;
            if (x.Point.X != y.Point.X) return x.Point.X < y.Point.X;
            if (x.Point.Y != y.Point.Y) return x.Point.Y < y.Point.Y;
            return x.Point.Z < y.Point.Z;
        }

        static uint Pack(int slot, int generation) => ((uint)(slot & 0x3FF) << 22) | ((uint)generation & 0x3FFFFF);

        // True when this pair may report now (and records it); false when it reported within the cooldown.
        bool ClaimCooldown(ulong key, long cooldownSteps)
        {
            uint h = (uint)((key * 0x9E3779B97F4A7C15UL) >> 54);       // 10 bits
            int free = -1;
            for (int p = 0; p < CooldownProbe; p++)
            {
                int i = (int)((h + (uint)p) & (CooldownSize - 1));
                bool stale = _cooldownKey[i] == 0 || _stepIndex - _cooldownStep[i] >= cooldownSteps;
                if (_cooldownKey[i] == key) { if (!stale) return false; _cooldownStep[i] = _stepIndex; return true; }
                if (stale && free < 0) free = i;
            }
            if (free < 0) free = (int)(h & (CooldownSize - 1));          // every probe is fresh and foreign: overwrite the first
            _cooldownKey[free] = key; _cooldownStep[free] = _stepIndex;
            return true;
        }

        /// <summary>Hard contacts of the last step (above <see cref="VoxelPhysicsConfig.MinImpactSpeed"/>, once per pair per cooldown), in a fixed order. Valid until the next step.</summary>
        public ReadOnlySpan<ImpactEvent> Impacts => new ReadOnlySpan<ImpactEvent>(_impactOut, 0, _impactOutCount);
        /// <summary>Impacts lost because a buffer was full.</summary>
        public long DroppedImpacts { get; private set; }
        public long ImpactsReported { get; private set; }

        void MergePushContacts()
        {
            _pushOutCount = 0;
            for (int w = 0; w < _shared.Push.Length; w++)
            {
                for (int i = 0; i < _shared.PushCount[w] && _pushOutCount < _pushOut.Length; i++)
                {
                    ref var rec = ref _shared.Push[w][i];
                    ref var a = ref _slots[rec.PusherSlot]; ref var b = ref _slots[rec.BodySlot];
                    _pushOut[_pushOutCount++] = new PushContact(new PhysicsBody(rec.PusherSlot, a.Generation), new PhysicsBody(rec.BodySlot, b.Generation), FromNum(rec.Normal), rec.Pressing, b.Mass);
                }
                _shared.PushCount[w] = 0;
            }
        }

        /// <summary>Kinematic bodies (the hero) pressing on dynamic bodies in the last step. Valid until the next step.</summary>
        public ReadOnlySpan<PushContact> PushContacts => new ReadOnlySpan<PushContact>(_pushOut, 0, _pushOutCount);

        /// <summary>Raised when the adapter removes a body itself (recycled at the cap, fell out of the world). Not raised for <see cref="Remove"/>.</summary>
        public event Action<BodyRemoval> BodyRemoved;

        /// <summary>Total capacity of BEPU's shape registry. It only grows when shapes are leaked (freed shapes return their ids), so it is flat after warm-up.</summary>
        public int ShapeCapacity
        {
            get
            {
                int total = 0;
                for (int t = 0; t < Simulation.Shapes.RegisteredTypeSpan; t++) { var batch = Simulation.Shapes[t]; if (batch != null) total += batch.Capacity; }
                return total;
            }
        }

        // ------------------------------------------------------------------------------------------------ terrain

        void UpdateTerrain(float dt)
        {
            bool anyRebuilt = false;
            long idleSteps = (long)MathF.Ceiling(_cfg.ChunkIdleSeconds / dt);
            var bodies = Simulation.Bodies;
            for (int s = 0; s < _slotHighWater; s++)
            {
                ref var slot = ref _slots[s];
                if (!slot.InUse || slot.Kinematic) continue;
                var r = bodies.GetBodyReference(slot.Handle);
                float reach = slot.Radius + r.Velocity.Linear.Length() * dt * 2f + 0.1f;
                var p = r.Pose.Position;
                anyRebuilt |= _terrain.Require(p - new BNum.Vector3(reach), p + new BNum.Vector3(reach), _stepIndex);
            }
            _terrain.RetireIdle(_stepIndex - idleSteps, _stepIndex);
            if (anyRebuilt) WakeBodiesNearEditedTerrain(dt);
        }

        // A removed or replaced static does not wake what rests on it, so wake every body that is near terrain which was rebuilt this step.
        void WakeBodiesNearEditedTerrain(float dt)
        {
            var bodies = Simulation.Bodies;
            for (int s = 0; s < _slotHighWater; s++)
            {
                ref var slot = ref _slots[s];
                if (!slot.InUse || slot.Kinematic) continue;
                var r = bodies.GetBodyReference(slot.Handle);
                if (!r.Awake) Simulation.Awakener.AwakenBody(slot.Handle);
            }
        }

        // ------------------------------------------------------------------------------------------------ friction (design 6)

        // Main thread, once per step, before the workers run: write each awake body's own friction (wetness takes some off) and the grip of the
        // surface under it into flat arrays the narrow phase reads. Nothing writes chemistry during the step, so this is deterministic.
        void RefreshFriction()
        {
            var probe = GripProbe;
            var bodies = Simulation.Bodies;
            for (int s = 0; s < _slotHighWater; s++)
            {
                ref var slot = ref _slots[s];
                if (!slot.InUse || slot.Kinematic) continue;
                var r = bodies.GetBodyReference(slot.Handle);
                if (!r.Awake) continue;
                int hv = slot.Handle.Value;
                float own = slot.BaseFriction;
                if (slot.Chemistry != null && slot.SlipWet > 0f) own *= 1f - slot.SlipWet * (slot.Chemistry.Wet / 255f);
                _shared.Friction[hv] = own;
                float mu = -1f;
                if (probe != null)
                {
                    var p = r.Pose.Position;
                    if (!probe.TryGrip(p.X, p.Z, p.Y - slot.BottomOffset, out mu)) mu = -1f;
                }
                _shared.Grip[hv] = mu;
            }
        }

        // ------------------------------------------------------------------------------------------------ per body forces

        void ApplyPerBodyForces(float dt)
        {
            var bodies = Simulation.Bodies;
            float gy = _cfg.Gravity.Y;
            for (int s = 0; s < _slotHighWater; s++)
            {
                ref var slot = ref _slots[s];
                if (!slot.InUse || slot.Kinematic) continue;
                var r = bodies.GetBodyReference(slot.Handle);
                if (!r.Awake) continue;
                ref var v = ref r.Velocity;
                if (slot.GravityScale != 1f) v.Linear += ToNum(_cfg.Gravity) * ((slot.GravityScale - 1f) * dt);
                if (slot.LinearDamping > 0f) v.Linear *= MathF.Max(0f, 1f - slot.LinearDamping * dt);
                if (slot.AngularDamping > 0f) v.Angular *= MathF.Max(0f, 1f - slot.AngularDamping * dt);
            }
        }

        // ------------------------------------------------------------------------------------------------ bodies

        /// <summary>Creates a body now. Not allowed while the simulation is stepping (nothing the adapter calls back into game code during a step does).</summary>
        public PhysicsBody Create(in BodySpec spec)
        {
            if (_inStep) throw new InvalidOperationException("Bodies cannot be created during a physics step.");
            if (_disposed) throw new ObjectDisposedException(nameof(VoxelPhysics));
            if (!spec.Kinematic && _dynamicCount >= _cfg.MaxBodies && !RecycleOldestExpendable()) return PhysicsBody.None;
            if (spec.Kinematic && _kinematicCount >= _cfg.MaxKinematic) return PhysicsBody.None;

            int id = _freeCount > 0 ? _freeSlots[--_freeCount] : _slotHighWater++;
            ref var slot = ref _slots[id];
            int generation = slot.Generation + 1;
            slot = default; slot.Generation = generation; slot.InUse = true;

            var def = _db?.Material(spec.Material);
            float density = spec.Density > 0f ? spec.Density : def != null && def.Density > 0f ? def.Density : _cfg.DefaultDensity;
            float mass = spec.Mass > 0f ? spec.Mass : MathF.Max(1e-4f, density * spec.Volume);
            float friction = spec.Friction > 0f ? spec.Friction : def != null && def.Friction > 0f ? def.Friction : _cfg.DefaultFriction;

            var q = spec.Orientation; if (q.LengthSquared() < 1e-6f) q = Quaternion.Identity; else q.Normalize();
            var pose = new RigidPose(ToNum(spec.Position), ToNum(q));
            var vel = new BodyVelocity(ToNum(spec.Velocity), ToNum(spec.AngularVelocity));
            var cd = spec.Continuous ? ContinuousDetection.Continuous(1e-3f, 1e-3f) : ContinuousDetection.Passive;

            BodyInertia inertia = default;
            switch (spec.Shape)
            {
                case BodyShape.Sphere: { var sh = new Sphere(spec.Size.X); inertia = sh.ComputeInertia(mass); slot.Shape = Simulation.Shapes.Add(sh); break; }
                case BodyShape.Box: { var sh = new Box(spec.Size.X * 2f, spec.Size.Y * 2f, spec.Size.Z * 2f); inertia = sh.ComputeInertia(mass); slot.Shape = Simulation.Shapes.Add(sh); break; }
                default: { var sh = new Capsule(spec.Size.X, spec.Size.Y * 2f); inertia = sh.ComputeInertia(mass); slot.Shape = Simulation.Shapes.Add(sh); break; }
            }
            var collidable = new CollidableDescription(slot.Shape, 0f, float.MaxValue, cd);
            var desc = spec.Kinematic
                ? BodyDescription.CreateKinematic(pose, vel, collidable, new BodyActivityDescription(-1f))
                : BodyDescription.CreateDynamic(pose, vel, inertia, collidable, new BodyActivityDescription(0.05f));
            slot.Handle = Simulation.Bodies.Add(desc);

            slot.Kinematic = spec.Kinematic; slot.Expendable = spec.Expendable; slot.Radius = spec.BoundingRadius; slot.Mass = spec.Kinematic ? 0f : mass;
            slot.GravityScale = spec.GravityScale; slot.LinearDamping = spec.LinearDamping; slot.AngularDamping = spec.AngularDamping;
            slot.ShapeKind = spec.Shape; slot.ShapeSize = spec.Size; slot.FrictionFixed = spec.Friction > 0f;
            slot.BottomOffset = spec.Shape == BodyShape.Box ? spec.Size.Y : spec.Shape == BodyShape.Sphere ? spec.Size.X : spec.Size.X + spec.Size.Y;
            slot.SlipWet = def != null ? def.SlipWet : 0f; slot.BaseFriction = friction;
            slot.Material = spec.Material; slot.CreatedOrder = ++_createCounter; slot.Chemistry = spec.Chemistry; slot.Owner = spec.Owner;
            slot.RestitutionFixed = spec.Restitution >= 0f; slot.Restitution = slot.RestitutionFixed ? spec.Restitution : def != null ? def.Restitution : 0f;

            int hv = slot.Handle.Value;
            _shared.EnsureHandleCapacity(hv);
            _shared.Friction[hv] = friction; _shared.Grip[hv] = -1f; _shared.Material[hv] = spec.Material; _shared.SlotOfHandle[hv] = id; _shared.Kinematic[hv] = spec.Kinematic; _shared.Ground[hv] = 0; _shared.Rolls[hv] = spec.Shape == BodyShape.Sphere && !spec.Kinematic; _shared.BounceDamping[hv] = DampingForRestitution(slot.Restitution);
            if (spec.Kinematic) _kinematicCount++; else _dynamicCount++;
            OnBodyCreated(id, spec);
            return new PhysicsBody(id, generation);
        }

        partial void OnBodyCreated(int id, in BodySpec spec);

        bool RecycleOldestExpendable()
        {
            int best = -1; long order = long.MaxValue;
            for (int s = 0; s < _slotHighWater; s++)
                if (_slots[s].InUse && !_slots[s].Kinematic && _slots[s].Expendable && _slots[s].CreatedOrder < order) { order = _slots[s].CreatedOrder; best = s; }
            if (best < 0) return false;
            RemoveSlot(best, RemoveReason.Recycled);
            return true;
        }

        /// <summary>Removes a body and everything the adapter allocated for it. A stale or empty handle is ignored.</summary>
        public void Remove(PhysicsBody body)
        {
            if (_inStep) throw new InvalidOperationException("Bodies cannot be removed during a physics step.");
            if (TrySlot(body, out int id)) RemoveSlot(id, null);
        }

        // reason == null: the owner asked, nothing is reported.
        void RemoveSlot(int id, RemoveReason? reason)
        {
            ref var slot = ref _slots[id];
            var pose = Simulation.Bodies.GetBodyReference(slot.Handle).Pose.Position;
            var report = reason.HasValue ? new BodyRemoval(new PhysicsBody(id, slot.Generation), slot.Owner, reason.Value, FromNum(pose)) : default;
            Simulation.Bodies.Remove(slot.Handle);
            Simulation.Shapes.RemoveAndDispose(slot.Shape, _pool);
            if (slot.Kinematic) _kinematicCount--; else _dynamicCount--;
            OnBodyRemoved(id);
            slot.InUse = false; slot.Chemistry = null; slot.Owner = null;
            _freeSlots[_freeCount++] = id;
            if (reason.HasValue) BodyRemoved?.Invoke(report);
        }

        partial void OnBodyRemoved(int id);

        bool TrySlot(PhysicsBody b, out int id)
        {
            id = b.Id;
            return b.Generation != 0 && (uint)id < (uint)_slots.Length && _slots[id].InUse && _slots[id].Generation == b.Generation;
        }

        public bool IsAlive(PhysicsBody body) => TrySlot(body, out _);

        BodyReference Ref(PhysicsBody body)
        {
            if (!TrySlot(body, out int id)) throw new ArgumentException("Stale or empty body handle.", nameof(body));
            return Simulation.Bodies.GetBodyReference(_slots[id].Handle);
        }

        public Vector3 GetPosition(PhysicsBody body) => FromNum(Ref(body).Pose.Position);
        public Quaternion GetOrientation(PhysicsBody body) => FromNum(Ref(body).Pose.Orientation);
        public Vector3 GetVelocity(PhysicsBody body) => FromNum(Ref(body).Velocity.Linear);
        public Vector3 GetAngularVelocity(PhysicsBody body) => FromNum(Ref(body).Velocity.Angular);
        public bool IsAwake(PhysicsBody body) => Ref(body).Awake;
        public float GetMass(PhysicsBody body) => TrySlot(body, out int id) ? _slots[id].Mass : 0f;
        public byte GetMaterial(PhysicsBody body) => TrySlot(body, out int id) ? _slots[id].Material : (byte)0;
        public object GetOwner(PhysicsBody body) => TrySlot(body, out int id) ? _slots[id].Owner : null;

        public void SetVelocity(PhysicsBody body, Vector3 velocity)
        {
            var r = Ref(body); r.Velocity.Linear = ToNum(velocity); Wake(body);
        }

        public void SetAngularVelocity(PhysicsBody body, Vector3 angular)
        {
            var r = Ref(body); r.Velocity.Angular = ToNum(angular); Wake(body);
        }

        public void SetPose(PhysicsBody body, Vector3 position, Quaternion orientation)
        {
            var r = Ref(body); r.Pose = new RigidPose(ToNum(position), ToNum(orientation)); Wake(body);
        }

        /// <summary>Changes the velocity by impulse / mass (an instant push) and wakes the body.</summary>
        public void ApplyImpulse(PhysicsBody body, Vector3 impulse)
        {
            var r = Ref(body);
            if (_slots[body.Id].Kinematic) return;
            r.Velocity.Linear += ToNum(impulse) / _slots[body.Id].Mass; Wake(body);
        }

        /// <summary>
        /// Swaps the body's material on the fly (a crate that burns into ash): density gives a new mass and inertia, and the body's own friction follows
        /// the material unless the spec fixed it. The shape is unchanged.
        /// </summary>
        public void SetMaterial(PhysicsBody body, byte material)
        {
            if (!TrySlot(body, out int id)) throw new ArgumentException("Stale or empty body handle.", nameof(body));
            ref var slot = ref _slots[id];
            slot.Material = material; _shared.Material[slot.Handle.Value] = material;
            var def = _db?.Material(material);
            slot.SlipWet = def != null ? def.SlipWet : 0f;
            if (!slot.RestitutionFixed) { slot.Restitution = def != null ? def.Restitution : 0f; _shared.BounceDamping[slot.Handle.Value] = DampingForRestitution(slot.Restitution); }
            if (!slot.FrictionFixed) { slot.BaseFriction = def != null && def.Friction > 0f ? def.Friction : _cfg.DefaultFriction; _shared.Friction[slot.Handle.Value] = slot.BaseFriction; }
            if (slot.Kinematic) return;
            var spec = new BodySpec { Shape = slot.ShapeKind, Size = slot.ShapeSize };
            float density = def != null && def.Density > 0f ? def.Density : _cfg.DefaultDensity;
            float mass = MathF.Max(1e-4f, density * spec.Volume);
            slot.Mass = mass;
            BodyInertia inertia;
            switch (slot.ShapeKind)
            {
                case BodyShape.Sphere: inertia = new Sphere(slot.ShapeSize.X).ComputeInertia(mass); break;
                case BodyShape.Box: inertia = new Box(slot.ShapeSize.X * 2f, slot.ShapeSize.Y * 2f, slot.ShapeSize.Z * 2f).ComputeInertia(mass); break;
                default: inertia = new Capsule(slot.ShapeSize.X, slot.ShapeSize.Y * 2f).ComputeInertia(mass); break;
            }
            Simulation.Bodies.SetLocalInertia(slot.Handle, inertia);
            Wake(body);
        }

        public void Wake(PhysicsBody body)
        {
            var r = Ref(body);
            if (!r.Awake) Simulation.Awakener.AwakenBody(r.Handle);
        }

        /// <summary>Hash of every live body's pose and velocity in slot order, for replay checks.</summary>
        public ulong StateHash()
        {
            var h = SimHash.Create();
            var bodies = Simulation.Bodies;
            for (int s = 0; s < _slotHighWater; s++)
            {
                if (!_slots[s].InUse) continue;
                var r = bodies.GetBodyReference(_slots[s].Handle);
                h.Add(s);
                h.Add(r.Pose.Position.X); h.Add(r.Pose.Position.Y); h.Add(r.Pose.Position.Z);
                h.Add(r.Pose.Orientation.X); h.Add(r.Pose.Orientation.Y); h.Add(r.Pose.Orientation.Z); h.Add(r.Pose.Orientation.W);
                h.Add(r.Velocity.Linear.X); h.Add(r.Velocity.Linear.Y); h.Add(r.Velocity.Linear.Z);
            }
            return h.Value;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _terrain.Dispose();
            Simulation.Dispose();
            _pool.Clear();
        }

        // Same layout in XNA and System.Numerics: a reinterpret, kept in one place.
        [MethodImpl(MethodImplOptions.AggressiveInlining)] internal static BNum.Vector3 ToNum(Vector3 v) => Unsafe.As<Vector3, BNum.Vector3>(ref v);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] internal static Vector3 FromNum(BNum.Vector3 v) => Unsafe.As<BNum.Vector3, Vector3>(ref v);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] internal static BNum.Quaternion ToNum(Quaternion q) => Unsafe.As<Quaternion, BNum.Quaternion>(ref q);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] internal static Quaternion FromNum(BNum.Quaternion q) => Unsafe.As<BNum.Quaternion, Quaternion>(ref q);
    }
}
