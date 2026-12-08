using System;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    /// <summary>A blast that has happened, for the flash, camera shake, sound and anything that should be alarmed.</summary>
    public readonly struct BlastEvent
    {
        public readonly Vector3 Position;
        public readonly float Radius, Power;
        /// <summary>Voxels destroyed.</summary>
        public readonly int Removed;
        public BlastEvent(Vector3 position, float radius, float power, int removed) { Position = position; Radius = radius; Power = power; Removed = removed; }
    }

    /// <summary>
    /// What of a blast reached one thing, for the game to use as it likes (damage, sound, something that shatters or goes off). The engine has already done the
    /// pushing, breaking and burning; this changes nothing. Everything falls off with distance and cover.
    /// </summary>
    public readonly struct BlastHit
    {
        /// <summary>The body reached; none for a point asked about with <see cref="BlastCoupler.Reach"/> (a character).</summary>
        public readonly PhysicsBody Body;
        /// <summary>Where the thing was, and the way from the blast to it (a unit vector).</summary>
        public readonly Vector3 Position, Direction;
        public readonly float Distance;
        /// <summary>The share (0 to 1) that got past what was in the way.</summary>
        public readonly float Exposure;
        /// <summary>In the units of a material's blastResistance: compare it with how tough a thing is.</summary>
        public readonly float Strength;
        /// <summary>The kick per square metre on offer here (newton seconds), whether or not the thing moved.</summary>
        public readonly float Pressure;
        /// <summary>The velocity the blast gave it (zero if too weak to stir it; for a character, the knock the game should apply).</summary>
        public readonly Vector3 Velocity;
        /// <summary>That velocity as momentum, newton seconds.</summary>
        public readonly float Impulse;
        /// <summary>Heat in the units of the blast's <c>heat</c> (a number of burning cells). A strength to compare, not a temperature.</summary>
        public readonly float Heat;
        /// <summary>Seconds after the blast that the front would get here at its waveSpeed.</summary>
        public readonly float Delay;
        public bool IsNone => Exposure <= 0f;

        public BlastHit(PhysicsBody body, Vector3 position, Vector3 direction, float distance, float exposure, float strength, float pressure, Vector3 velocity, float impulse, float heat, float delay)
        {
            Body = body; Position = position; Direction = direction; Distance = distance; Exposure = exposure; Strength = strength; Pressure = pressure;
            Velocity = velocity; Impulse = impulse; Heat = heat; Delay = delay;
        }
    }

    /// <summary>
    /// One explosion for every source (design 8.1 and decisions 8 and 9). The blast's strength falls off with distance and each solid voxel on the way soaks up its
    /// material's <c>blastResistance</c>, so cover shields by thickness and material; a voxel that more than its resistance arrives at is destroyed. Bodies are pushed
    /// by what reaches them (their mass decides how far), dry flammable things nearby catch, a crater is carved (a bowl, so it can be climbed out of), pieces are
    /// thrown and a short burst of heat is left behind. Each body reached is reported (<see cref="Reached"/>). Characters are the
    /// game's: ask <see cref="Reach"/> (or just <see cref="KnockOn"/>) before detonating. Register it on the clock so the heat fades.
    /// Call from the main thread between steps.
    /// </summary>
    public sealed class BlastCoupler : ISimSystem
    {
        const int MaxTargets = 256, MaxDestroyed = 4096;
        const float Lift = 0.15f;                       // the centre is taken a little above where the thing lay
        /// <summary>The character a knock speed is quoted for, kilograms.</summary>
        public const float ReferenceMass = 75f;
        /// <summary>How much faster a lighter character is knocked (and slower a heavier one): shared by blasts and strikes.</summary>
        public static float KnockScale(float mass) => MathF.Sqrt(ReferenceMass / mass);
        const float HeatSeconds = 1f;

        readonly VoxelWorld _world;
        readonly VoxelPhysics _physics;
        readonly DefinitionDb _db;
        readonly ChemistrySim _chem;
        readonly PhysicsBody[] _targets = new PhysicsBody[MaxTargets];
        readonly (int x, int y, int z)[] _destroyed = new (int, int, int)[MaxDestroyed];
        readonly PointHeat[] _heat = new PointHeat[4];
        readonly float[] _heatPeak = new float[4];
        readonly BlastHit[] _hits = new BlastHit[MaxTargets * 4];     // a stack, so a report may set off another blast
        int _hitCount;
        int _nextHeat;
        SimRng _rng;                                    // a struct: not readonly, or it would repeat itself

        public BlastCoupler(VoxelWorld world, VoxelPhysics physics, DefinitionDb db, ChemistrySim chemistry = null, HeatSystem heat = null, ulong seed = 1)
        {
            _world = world; _physics = physics; _db = db; _chem = chemistry; _rng = SimRng.ForStream(seed, "blast");
            if (heat != null)
                for (int i = 0; i < _heat.Length; i++) heat.Add(_heat[i] = new PointHeat(Vector3.Zero, 0f) { Enabled = false });
        }

        public string Name => "blast";
        public int Divisor => _physics.Divisor;
        /// <summary>Resistance of a solid voxel that has no material.</summary>
        public float DefaultResistance { get; set; } = 1f;

        /// <summary>A piece thrown out as an expendable body, with the voxel it came from. The game draws it and removes it when it likes.</summary>
        public event Action<PhysicsBody, Voxel> DebrisThrown;
        public event Action<BlastEvent> Blasted;
        /// <summary>Raised once for each dynamic body the blast reached, after the blast has done its work, so the handler may remove bodies or detonate again.</summary>
        public event Action<BlastHit> Reached;

        public void Step(in SimStep step)
        {
            for (int i = 0; i < _heat.Length; i++)
            {
                var h = _heat[i];
                if (h == null || !h.Enabled) continue;
                h.Power -= _heatPeak[i] * step.Dt / HeatSeconds;
                if (h.Power <= 0f) h.Enabled = false;
            }
        }

        /// <summary>Sets off a blast and returns the number of voxels destroyed.</summary>
        public int Detonate(BlastDef blast, Vector3 position)
        {
            var centre = position + new Vector3(0f, Lift, 0f);
            int first = _hitCount;
            PushBodies(blast, centre);                  // before anything breaks: cover is what stood there when it went off
            LightBodies(blast, centre);
            int removed = Carve(blast, centre);
            LightRim(blast, centre);
            if (blast.Heat > 0f && _heat[0] != null)
            {
                var h = _heat[_nextHeat];
                h.Position = centre; h.Power = _heatPeak[_nextHeat] = blast.Heat; h.Enabled = true;
                _nextHeat = (_nextHeat + 1) % _heat.Length;
            }
            int last = _hitCount;
            Blasted?.Invoke(new BlastEvent(position, blast.Radius, blast.Power, removed));
            for (int i = first; i < last; i++) Reached?.Invoke(_hits[i]);
            _hitCount = first;
            return removed;
        }

        /// <summary>The share (0 to 1) of the blast that gets from its centre to a point: 1 in the open, 0 behind enough cover or beyond the radius.</summary>
        public float Exposure(BlastDef blast, Vector3 from, Vector3 to)
        {
            float d = Vector3.Distance(from, to);
            if (d >= blast.Radius) return 0f;
            float open = blast.Power * Falloff(blast, d);
            return open <= 0f ? 0f : Math.Max(0f, open - Absorbed(from, to)) / open;
        }

        /// <summary>The velocity to give a character: level, away from the blast, less behind cover, more for a lighter one. Zero out of reach.</summary>
        public Vector3 KnockOn(BlastDef blast, Vector3 position, Vector3 characterCentre, float mass)
        {
            var centre = position + new Vector3(0f, Lift, 0f);
            var away = characterCentre - centre; away.Y = 0f;
            float d = away.Length();
            if (d >= blast.Radius || mass <= 0f) return Vector3.Zero;
            float share = Exposure(blast, centre, characterCentre);
            var dir = d < 0.01f ? Vector3.UnitX : away / d;
            return dir * (blast.Knock * (1f - d / blast.Radius) * share * KnockScale(mass));
        }

        /// <summary>
        /// What would reach a character (or any point the game cares about) of this mass: nothing (<see cref="BlastHit.IsNone"/>) beyond the radius or fully
        /// covered. Its velocity is <see cref="KnockOn"/>. Ask before <see cref="Detonate"/>, while the cover still stands.
        /// </summary>
        public BlastHit Reach(BlastDef blast, Vector3 position, Vector3 characterCentre, float mass)
        {
            var centre = position + new Vector3(0f, Lift, 0f);
            float share = Exposure(blast, centre, characterCentre);
            if (share <= 0f) return default;
            var velocity = KnockOn(blast, position, characterCentre, mass);
            return Report(blast, centre, PhysicsBody.None, characterCentre, share, velocity, velocity.Length() * mass);
        }

        static BlastHit Report(BlastDef blast, Vector3 centre, PhysicsBody body, Vector3 at, float share, Vector3 velocity, float impulse)
        {
            var away = at - centre; float d = away.Length();
            float reaching = Falloff(blast, d) * share;
            return new BlastHit(body, at, d < 0.01f ? Vector3.UnitY : away / d, d, share, blast.Power * reaching, blast.Impulse * reaching, velocity, impulse,
                blast.Heat * reaching, d / blast.WaveSpeed);
        }

        static float Falloff(BlastDef blast, float distance)
        {
            float f = Math.Max(0f, 1f - distance / blast.Radius);
            return f * f;
        }

        float Resistance(in Voxel v) => v.Material == 0 ? DefaultResistance : _db.Material(v.Material)?.BlastResistance ?? DefaultResistance;

        static int Cell(float world) => (int)MathF.Round(world / Voxel.SIZE);
        bool Inside(int x, int y, int z) => x >= 0 && y >= 0 && z >= 0 && x < _world.X_SIZE && y < _world.Y_SIZE && z < _world.Z_SIZE;

        // What the solid voxels strictly between the two points soak up (the cells holding the ends are not counted).
        float Absorbed(Vector3 from, Vector3 to)
        {
            var line = to - from;
            int steps = (int)MathF.Ceiling(line.Length() / (Voxel.SIZE * 0.25f));
            int fx = Cell(from.X), fy = Cell(from.Y), fz = Cell(from.Z), tx = Cell(to.X), ty = Cell(to.Y), tz = Cell(to.Z);
            int lx = fx, ly = fy, lz = fz;
            float total = 0f;
            for (int i = 1; i < steps; i++)
            {
                var p = from + line * (i / (float)steps);
                int x = Cell(p.X), y = Cell(p.Y), z = Cell(p.Z);
                if (x == lx && y == ly && z == lz) continue;
                lx = x; ly = y; lz = z;
                if ((x == fx && y == fy && z == fz) || (x == tx && y == ty && z == tz) || !Inside(x, y, z)) continue;
                var v = _world.GetVoxel(x, y, z);
                if (v.Active) total += Resistance(in v);
            }
            return total;
        }

        void PushBodies(BlastDef blast, Vector3 centre)
        {
            int n = _physics.BodiesWithin(centre, blast.Radius, _targets);
            for (int i = 0; i < n; i++)
            {
                var body = _targets[i];
                var at = _physics.GetPosition(body);
                var away = at - centre; float d = away.Length();
                float share = Exposure(blast, centre, at), mass = _physics.GetMass(body);
                if (share <= 0f || mass <= 0f) continue;
                var dir = (d < 0.01f ? Vector3.UnitY : away / d) + new Vector3(0f, blast.Upward, 0f);
                dir.Normalize();
                // The blast presses on the area a body shows it and its mass resists, so paper flies where a grenade only rolls and a crate hardly shifts.
                // The cap (falling with distance) keeps light things from leaving too fast, or through the ground; too weak a push does not stir it.
                float speed = Math.Min(blast.MaxSpeed * (1f - d / blast.Radius), blast.Impulse * Falloff(blast, d) * _physics.BlastArea(body) / mass) * share;
                if (speed < blast.MinSpeed) speed = 0f;
                if (_hitCount < _hits.Length) _hits[_hitCount++] = Report(blast, centre, body, at, share, dir * speed, speed * mass);
                if (speed <= 0f) continue;
                _physics.Wake(body);
                _physics.ApplyImpulse(body, dir * (speed * mass));
            }
        }

        void LightBodies(BlastDef blast, Vector3 centre)
        {
            if (_chem == null || blast.FireRadius <= 0f) return;
            var bodies = _chem.Bodies;
            for (int i = 0; i < bodies.Count; i++)
            {
                var b = bodies[i];
                if (b.Burnt || b.Wet > 0 || Vector3.Distance(b.Position, centre) > blast.FireRadius) continue;
                if (Exposure(blast, centre, b.Position) <= 0f || !_rng.Chance(blast.IgniteChance)) continue;
                _chem.ApplyToBody(_chem.HeatElement, b);
            }
        }

        // Which voxels go: those more than their resistance reaches. Below the ground's surface only inside the bowl (so every step down is one voxel at
        // most); standing things above it (walls, trunks) within the crater's reach. All are judged first, then removed, so the order does not matter.
        int Carve(BlastDef blast, Vector3 centre)
        {
            int radius = blast.CraterRadius;
            if (radius <= 0) return 0;
            int cx = Cell(centre.X), cy = Cell(centre.Y), cz = Cell(centre.Z);
            if (!Inside(cx, 0, cz)) return 0;
            int ground = Math.Min(cy, _world.Y_SIZE - 1);
            while (ground >= 0 && !_world.GetVoxel(cx, ground, cz).Active) ground--;
            bool onGround = ground >= 0 && centre.Y - (ground * Voxel.SIZE + Voxel.HALF_SIZE) <= 1f;
            if (!onGround) ground = cy - radius - 1;     // it went off in the air: only standing things are hit

            int count = 0;
            for (int y = Math.Max(1, ground - blast.CraterDepth + 1); y <= Math.Min(_world.Y_SIZE - 1, cy + radius); y++)
                for (int z = cz - radius; z <= cz + radius; z++)
                    for (int x = cx - radius; x <= cx + radius; x++)
                    {
                        if (x < 1 || z < 1 || x > _world.X_SIZE - 2 || z > _world.Z_SIZE - 2 || count >= MaxDestroyed) continue;
                        var v = _world.GetVoxel(x, y, z);
                        if (!v.Active) continue;
                        float flat = MathF.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz));
                        if (flat > radius) continue;
                        if (y <= ground)
                        {
                            int depth = (int)MathF.Ceiling(blast.CraterDepth * (1f - flat / radius));
                            if (depth <= 0 || y < ground - depth + 1) continue;
                        }
                        else if (flat * flat + (y - cy) * (y - cy) > radius * radius) continue;
                        var at = new Vector3(x, y, z) * Voxel.SIZE;
                        float arriving = blast.Power * Falloff(blast, Vector3.Distance(centre, at)) - Absorbed(centre, at);
                        if (arriving > Resistance(in v)) _destroyed[count++] = (x, y, z);
                    }
            if (count == 0) return 0;

            int pieces = Math.Min(blast.Debris, count), every = pieces > 0 ? count / pieces : 0;
            for (int i = 0; i < count; i++)
            {
                var (x, y, z) = _destroyed[i];
                var v = _world.GetVoxel(x, y, z);
                _world.SetVoxelActive(x, y, z, false);
                if (pieces > 0 && i % every == 0) { pieces--; Throw(v, new Vector3(x, y, z) * Voxel.SIZE, centre); }
            }
            return count;
        }

        void Throw(Voxel v, Vector3 at, Vector3 centre)
        {
            var dir = at - centre + new Vector3(_rng.NextFloat(-0.25f, 0.25f), 0.3f, _rng.NextFloat(-0.25f, 0.25f));
            dir.Y = Math.Abs(dir.Y);
            if (dir.LengthSquared() < 0.01f) dir = Vector3.UnitY;
            dir.Normalize();
            var velocity = dir * _rng.NextFloat(2.5f, 6.5f) + new Vector3(0f, 2.5f, 0f);
            var body = _physics.Create(BodySpec.Box(new Vector3(_rng.NextFloat(0.05f, 0.09f)), at) with { Velocity = velocity, Material = v.Material, Expendable = true });
            if (!body.IsNone) DebrisThrown?.Invoke(body, v);
        }

        // Fire on the rim: the dry flammable cells just outside the bowl catch, unless something shields them.
        void LightRim(BlastDef blast, Vector3 centre)
        {
            if (_chem == null || blast.IgniteChance <= 0f || blast.CraterRadius <= 0) return;
            int cx = Cell(centre.X), cy = Cell(centre.Y), cz = Cell(centre.Z), radius = blast.CraterRadius, reach = radius + 2;
            for (int x = cx - reach; x <= cx + reach; x++)
                for (int z = cz - reach; z <= cz + reach; z++)
                {
                    float flat = MathF.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz));
                    if (flat < radius - 0.5f || flat > radius + 2.2f || !Inside(x, 0, z)) continue;
                    int y = Math.Min(_world.Y_SIZE - 1, cy + 4);
                    while (y >= 0 && !_world.GetVoxel(x, y, z).Active) y--;
                    if (y < 0 || _chem.WetLevel(x, y, z) > 0) continue;
                    var top = new Vector3(x, y, z) * Voxel.SIZE + new Vector3(0f, Voxel.SIZE, 0f);
                    if (Exposure(blast, centre, top) > 0f) _chem.Apply(_chem.HeatElement, x, y, z);
                }
        }
    }
}
