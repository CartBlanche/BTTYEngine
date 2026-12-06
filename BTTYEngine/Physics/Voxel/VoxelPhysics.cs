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
            public float Radius, Mass, GravityScale, LinearDamping, AngularDamping;
            public byte Material;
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

        /// <summary>The BEPU simulation. Internal: it must not leak into game code.</summary>
        internal Simulation Simulation { get; }

        public VoxelPhysics(VoxelWorld world, DefinitionDb db = null, VoxelPhysicsConfig config = null, Telemetry telemetry = null)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _db = db; _cfg = config ?? new VoxelPhysicsConfig(); _telemetry = telemetry;
            if (_cfg.Divisor < 1) throw new ArgumentOutOfRangeException(nameof(config), "Divisor must be 1 or more.");

            _shared.DefaultFriction = _cfg.DefaultFriction;
            if (db != null) foreach (var m in db.Materials) _shared.MaterialFriction[m.Id] = m.Friction;

            Simulation = Simulation.Create(_pool, new VoxelNarrowPhase(_shared), new VoxelPoseIntegrator(ToNum(_cfg.Gravity)),
                new SolveDescription(_cfg.VelocityIterations, _cfg.Substeps));
            _terrain = new TerrainColliders(world, Simulation, _pool, _shared, _cfg.TerrainBuilder ?? new MergedBoxTerrainBuilder());

            int cap = _cfg.MaxBodies + _cfg.MaxKinematic;
            _slots = new Slot[cap]; _freeSlots = new int[cap];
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
                PrepareStep(step.Dt);
                Simulation.Timestep(step.Dt);
                AfterStep(step);
            }
            finally { _inStep = false; }
        }

        void PrepareStep(float dt)
        {
            UpdateTerrain(dt);
            ApplyPerBodyForces(dt);
            BeforeTimestep(dt);
        }

        partial void BeforeTimestep(float dt);
        partial void AfterStepExtra(in SimStep step);

        void AfterStep(in SimStep step)
        {
            AfterStepExtra(step);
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
            var collidable = new CollidableDescription(slot.Shape, cd);
            var desc = spec.Kinematic
                ? BodyDescription.CreateKinematic(pose, vel, collidable, new BodyActivityDescription(-1f))
                : BodyDescription.CreateDynamic(pose, vel, inertia, collidable, new BodyActivityDescription(0.05f));
            slot.Handle = Simulation.Bodies.Add(desc);

            slot.Kinematic = spec.Kinematic; slot.Expendable = spec.Expendable; slot.Radius = spec.BoundingRadius; slot.Mass = spec.Kinematic ? 0f : mass;
            slot.GravityScale = spec.GravityScale; slot.LinearDamping = spec.LinearDamping; slot.AngularDamping = spec.AngularDamping;
            slot.Material = spec.Material; slot.CreatedOrder = ++_createCounter; slot.Chemistry = spec.Chemistry; slot.Owner = spec.Owner;

            int hv = slot.Handle.Value;
            _shared.EnsureHandleCapacity(hv);
            _shared.Friction[hv] = friction; _shared.Material[hv] = spec.Material; _shared.SlotOfHandle[hv] = id;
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
            RemoveSlot(best);
            return true;
        }

        /// <summary>Removes a body and everything the adapter allocated for it. A stale or empty handle is ignored.</summary>
        public void Remove(PhysicsBody body)
        {
            if (_inStep) throw new InvalidOperationException("Bodies cannot be removed during a physics step.");
            if (TrySlot(body, out int id)) RemoveSlot(id);
        }

        void RemoveSlot(int id)
        {
            ref var slot = ref _slots[id];
            Simulation.Bodies.Remove(slot.Handle);
            Simulation.Shapes.RemoveAndDispose(slot.Shape, _pool);
            if (slot.Kinematic) _kinematicCount--; else _dynamicCount--;
            OnBodyRemoved(id);
            slot.InUse = false; slot.Chemistry = null; slot.Owner = null;
            _freeSlots[_freeCount++] = id;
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
