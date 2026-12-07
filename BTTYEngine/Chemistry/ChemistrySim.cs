using System;
using System.Collections.Generic;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Chemistry
{
    /// <summary>
    /// Rule-based element simulation over a <see cref="VoxelWorld"/>, after the "elements act, materials never do" model.
    ///
    /// State is a sparse side layer (one entry per cell that is burning or wet), never stored in the voxel.
    /// Each step visits only those cells. The only writes outside that layer are the burn-out conversion
    /// (voxel replaced by its burnsInto material, or removed) and the telemetry. Materials never read other
    /// materials: spread is always "a burning element acts on a neighbour's material".
    ///
    /// Full 3D: six face neighbours (+X -X +Y -Y +Z -Z). A world with one Z chunk is the 2.5D special case.
    /// Deterministic for a given seed: iteration is in insertion order and randomness comes from the step.
    /// </summary>
    public sealed class ChemistrySim : ISimSystem
    {
        struct Cell
        {
            public byte Fire;      // element id, 0 = not burning
            public int BurnLeft;   // sim steps remaining
            public byte Wet;       // 0..255
            public byte Fuel;      // 0..255, how much accelerant is left
            public float Factor;   // ignition chance multiplier at full Fuel
            public byte Slick;     // 0..255, how much slippery coating is left (soap, oil)
            public float SlickFactor; // grip multiplier at full Slick, below 1
        }

        static readonly int[] Dx = { 1, -1, 0, 0, 0, 0 };
        static readonly int[] Dy = { 0, 0, 1, -1, 0, 0 };
        static readonly int[] Dz = { 0, 0, 0, 0, 1, -1 };

        readonly VoxelWorld _world;
        readonly DefinitionDb _db;
        readonly Telemetry _tel;
        readonly Dictionary<long, Cell> _cells = new Dictionary<long, Cell>();
        List<long> _order = new List<long>();
        List<long> _scratch = new List<long>();
        readonly List<(long key, byte element)> _ignitions = new List<(long, byte)>();
        readonly List<long> _burnouts = new List<long>();
        readonly HashSet<long> _litNow = new HashSet<long>();
        readonly List<(int x, int y, int z, int wx, int wy, int wz)> _waterHits = new List<(int, int, int, int, int, int)>();
        byte _waterId;

        // Looks for a neighbouring cell holding enough water to count as contact. Fixed neighbour order, so the choice is deterministic.
        bool FindAdjacentWater(int x, int y, int z, out int wx, out int wy, out int wz)
        {
            for (int d = 0; d < 6; d++)
            {
                int nx = x + Dx[d], ny = y + Dy[d], nz = z + Dz[d];
                if (nx < 0 || ny < 0 || nz < 0) continue;
                if (Fluid.WaterLevel(nx, ny, nz) >= WaterContactLevel) { wx = nx; wy = ny; wz = nz; return true; }
            }
            wx = wy = wz = 0;
            return false;
        }
        readonly List<(long key, byte element)> _bodyIgnitions = new List<(long, byte)>();

        // rule lookup: [element, material] -> rule chance for ignite / wet; [element, element] -> extinguish
        readonly float[,] _igniteChance;
        readonly float[,] _wetChance;
        readonly float[,] _soakFactor;
        readonly float[,] _slickFactor;
        readonly bool[,] _extinguishes;

        public string Name => "chemistry";
        public int Divisor { get; set; } = 4; // 30 Hz at the 120 Hz base

        /// <summary>Multiplier on spread chance per direction, order +X -X +Y -Y +Z -Z. Fire climbs, so +Y is above 1 by default.</summary>
        public float[] DirectionBias { get; } = { 1f, 1f, 1.5f, 0.5f, 1f, 1f };

        /// <summary>Wind direction as a unit-ish vector and strength. Spread chance is multiplied by 1 + strength * dot(dir, wind), floored at 0.</summary>
        public Vector3 WindDirection { get; set; } = Vector3.Zero;
        public float WindStrength { get; set; } = 0f;

        /// <summary>Sim steps a fully wet cell takes to dry out.</summary>
        public int WetSteps { get; set; } = 150;
        /// <summary>Game-wide multiplier on every spread chance. 1 = as authored in the definitions; lower is slower, higher is faster.
        /// Per-cell acceleration (petrol and the like) is data: see the "soak" effect.</summary>
        public float SpreadRate { get; set; } = 1f;

        /// <summary>Sim steps a fully soaked cell takes to lose its accelerant (evaporation). 0 = never.</summary>
        public int SoakSteps { get; set; } = 1200;

        /// <summary>Sim steps a full slippery coating (soap) takes to wear off. 0 = never. Much longer than water by default.</summary>
        public int SlickSteps { get; set; } = 3600;

        /// <summary>How strongly wetness suppresses ignition: chance *= 1 - WetResistance * wet/255.</summary>
        public float WetResistance { get; set; } = 0.9f;

        /// <summary>Raised with (x, y, z, true) when a cell catches fire and (x, y, z, false) when it stops burning, either extinguished
        /// or just before burn-out conversion. For visuals only: handlers must not call back into the simulation.</summary>
        public event Action<int, int, int, bool> BurningChanged;

        /// <summary>Raised with (x, y, z, wet, soaked) when a cell starts or stops being wet or soaked in an accelerant (not on every
        /// step of drying). Lets a visual layer tint and untint voxels. Handlers must not call back into the simulation.</summary>
        public event Action<int, int, int, bool, bool> CoatingChanged;

        /// <summary>Raised with (x, y, z, slick) when a cell gains or loses a slippery coating. For visuals.</summary>
        public event Action<int, int, int, bool> SlickChanged;

        /// <summary>Raised when a body catches fire (true) or stops burning because it was put out or burnt out (false).</summary>
        public event Action<ChemistryBody, bool> BodyBurningChanged;
        /// <summary>Raised once when a body has burnt out, after its material was replaced.</summary>
        public event Action<ChemistryBody> BodyBurntOut;

        readonly List<ChemistryBody> _bodies = new List<ChemistryBody>();
        public IReadOnlyList<ChemistryBody> Bodies => _bodies;
        public void AddBody(ChemistryBody body) { if (!_bodies.Contains(body)) _bodies.Add(body); }
        public bool RemoveBody(ChemistryBody body) => _bodies.Remove(body);

        /// <summary>
        /// Optional liquid in the world. When set, a burning cell next to water at or above <see cref="WaterContactLevel"/> is put out and left
        /// wet (rule 2, the water element acting on fire), the fire boils away some of that water (<see cref="EvaporationPerStep"/>, raising
        /// <see cref="Steam"/>), and a cell touching water is much harder to ignite. Without a fluid none of this happens.
        /// </summary>
        public IFluidSource Fluid
        {
            get => _fluid;
            set { _fluid = value; _waterId = value != null && _db.TryElement(WaterElement, out var el) ? el.Id : (byte)0; }
        }
        IFluidSource _fluid;
        /// <summary>The element in the definitions that stands for the liquid. It must have an extinguish rule on fire for the bridge to put anything out.</summary>
        public string WaterElement { get => _waterElement; set { _waterElement = value; Fluid = _fluid; } }
        string _waterElement = "water";
        /// <summary>Water of at least this level (of 1024 for a full cell) in a neighbouring cell counts as touching water.</summary>
        public int WaterContactLevel { get; set; } = 100;
        /// <summary>Water removed from a touching cell each time fire meets it.</summary>
        public int EvaporationPerStep { get; set; } = 24;
        /// <summary>Raised with the water cell's coordinates whenever fire boils water away. For visuals.</summary>
        public event Action<int, int, int> Steam;

        public int BurningCount { get; private set; }
        public int WetCount { get; private set; }
        public long TotalIgnitions { get; private set; }
        public long TotalBurnouts { get; private set; }
        public long TotalExtinguished { get; private set; }

        public ChemistrySim(VoxelWorld world, DefinitionDb db, Telemetry telemetry = null)
        {
            _world = world; _db = db; _tel = telemetry;
            _world.VoxelChanged += OnVoxelChanged;
            int e = db.Elements.Count + 1, m = db.Materials.Count + 1;
            _igniteChance = new float[e, m];
            _wetChance = new float[e, m];
            _soakFactor = new float[e, m];
            _slickFactor = new float[e, m];
            _extinguishes = new bool[e, e];
            foreach (var r in db.Rules)
            {
                switch (r.Effect)
                {
                    case ChemistryEffects.Ignite: _igniteChance[r.SourceElement, r.TargetMaterial] = r.Chance; break;
                    case ChemistryEffects.Wet: _wetChance[r.SourceElement, r.TargetMaterial] = r.Chance; break;
                    case ChemistryEffects.Soak: _soakFactor[r.SourceElement, r.TargetMaterial] = r.Factor; break;
                    case ChemistryEffects.Slick: _slickFactor[r.SourceElement, r.TargetMaterial] = r.Factor; break;
                    case ChemistryEffects.Extinguish: _extinguishes[r.SourceElement, r.TargetElement] = true; break;
                }
            }
        }

        // A voxel that disappears (dug away, blown up) takes its element state with it: nothing burns in thin air.
        void OnVoxelChanged(VoxelChange c)
        {
            if (c.After.Active) return;
            long key = Key(c.X, c.Y, c.Z);
            if (_cells.TryGetValue(key, out var cell))
            {
                _cells[key] = default; // Step evicts it; removing here would let a re-light list the key twice
                if (cell.Fire != 0) BurningChanged?.Invoke(c.X, c.Y, c.Z, false);
                if (cell.Wet > 0 || cell.Fuel > 0) CoatingChanged?.Invoke(c.X, c.Y, c.Z, false, false);
                if (cell.Slick > 0) SlickChanged?.Invoke(c.X, c.Y, c.Z, false);
            }
        }

        /// <summary>Stops listening to the world. Call when the simulation is discarded but the world lives on.</summary>
        public void Detach() => _world.VoxelChanged -= OnVoxelChanged;

        static long Key(int x, int y, int z) => (long)x | ((long)y << 21) | ((long)z << 42);
        static void Unkey(long k, out int x, out int y, out int z)
        {
            x = (int)(k & 0x1FFFFF); y = (int)((k >> 21) & 0x1FFFFF); z = (int)((k >> 42) & 0x1FFFFF);
        }

        public bool IsBurning(int x, int y, int z) => _cells.TryGetValue(Key(x, y, z), out var c) && c.Fire != 0;
        public int WetLevel(int x, int y, int z) => _cells.TryGetValue(Key(x, y, z), out var c) ? c.Wet : 0;
        public int FuelLevel(int x, int y, int z) => _cells.TryGetValue(Key(x, y, z), out var c) ? c.Fuel : 0;
        public int SlickLevel(int x, int y, int z) => _cells.TryGetValue(Key(x, y, z), out var c) ? c.Slick : 0;

        /// <summary>Grip multiplier from a slippery coating on this cell: 1 when clean, down to the coating's factor when fully coated.</summary>
        public float SlickGrip(int x, int y, int z)
            => _cells.TryGetValue(Key(x, y, z), out var c) && c.Slick > 0 ? 1f + (c.SlickFactor - 1f) * c.Slick / 255f : 1f;

        /// <summary>Burning cells in insertion order (for visual adapters).</summary>
        public IEnumerable<(int x, int y, int z, byte element)> BurningCells()
        {
            foreach (var k in _order)
                if (_cells.TryGetValue(k, out var c) && c.Fire != 0)
                {
                    Unkey(k, out int x, out int y, out int z);
                    yield return (x, y, z, c.Fire);
                }
        }

        public readonly record struct BurningCell(int X, int Y, int Z, byte Element);

        /// <summary>Copies the burning cells into a caller-owned list (cleared first). No allocation once the list has grown.</summary>
        public void GetBurning(List<BurningCell> into)
        {
            into.Clear();
            foreach (var k in _order)
                if (_cells.TryGetValue(k, out var c) && c.Fire != 0)
                {
                    Unkey(k, out int x, out int y, out int z);
                    into.Add(new BurningCell(x, y, z, c.Fire));
                }
        }

        /// <summary>
        /// An element acts on one cell from outside the simulation (a flaming arrow, rain, a hose). The rule chance is
        /// skipped: the caller decides how often to apply. Applies rule 1 to the voxel's material and rule 2 to any
        /// element already on the cell. Returns true if anything changed.
        /// </summary>
        public bool Apply(string element, int x, int y, int z)
        {
            if (!_db.TryElement(element, out var el)) return false;
            return ApplyElement(el.Id, x, y, z);
        }

        bool ApplyElement(byte element, int x, int y, int z)
        {
            var v = _world.GetVoxel(x, y, z);
            if (!v.Active) return false;
            long key = Key(x, y, z);
            _cells.TryGetValue(key, out var cell);
            bool changed = false;
            bool wetBefore = cell.Wet > 0, fuelBefore = cell.Fuel > 0, slickBefore = cell.Slick > 0;

            // Rule 2: element on element.
            if (cell.Fire != 0 && _extinguishes[element, cell.Fire])
            {
                cell.Fire = 0; cell.BurnLeft = 0;
                TotalExtinguished++; _tel?.Count("chem.extinguished");
                BurningChanged?.Invoke(x, y, z, false);
                changed = true;
            }

            // Rule 1: element on material.
            if (v.Material != 0)
            {
                float wet = _wetChance[element, v.Material];
                byte wetLevel = AbsorbedLevel(v.Material);
                if (wet > 0f && wetLevel > 0 && cell.Wet != wetLevel) { cell.Wet = wetLevel; changed = true; }

                float soak = _soakFactor[element, v.Material];
                if (soak > 0f && wetLevel > 0 && (cell.Fuel != wetLevel || cell.Factor != soak)) { cell.Fuel = wetLevel; cell.Factor = soak; changed = true; }

                float slick = _slickFactor[element, v.Material];
                if (slick > 0f && _db.Material(v.Material).Friction > 0f && (cell.Slick != 255 || cell.SlickFactor != slick))
                {
                    // A coat on top of a coat keeps the slipperier of the two.
                    cell.SlickFactor = cell.Slick > 0 ? Math.Min(cell.SlickFactor, slick) : slick;
                    cell.Slick = 255; changed = true;
                }

                float ig = _igniteChance[element, v.Material];
                if (ig > 0f && cell.Fire == 0)
                {
                    var mat = _db.Material(v.Material);
                    cell.Fire = element; cell.BurnLeft = Math.Max(1, mat.BurnTicks);
                    TotalIgnitions++; _tel?.Count("chem.ignitions");
                    BurningChanged?.Invoke(x, y, z, true);
                    changed = true;
                }
            }

            if (!changed) return false;
            Store(key, cell);
            if ((cell.Wet > 0) != wetBefore || (cell.Fuel > 0) != fuelBefore) CoatingChanged?.Invoke(x, y, z, cell.Wet > 0, cell.Fuel > 0);
            if ((cell.Slick > 0) != slickBefore) SlickChanged?.Invoke(x, y, z, cell.Slick > 0);
            return true;
        }

        // How much liquid a cell of this material holds when soaked: absorbency scales it, so a sponge-like material stays wet longer and
        // resists fire more, and a non-absorbent one (stone) is not wetted at all.
        byte AbsorbedLevel(byte material)
        {
            var m = _db.Material(material);
            if (m == null) return 0;
            // A material that holds no liquid is not soaked, but one with friction data still gets a surface film (wet stone is slippery) at the full level.
            if (m.Absorbency <= 0f) return m.Friction > 0f ? (byte)255 : (byte)0;
            return (byte)Math.Clamp((int)MathF.Round(255f * m.Absorbency), 1, 255);
        }

        void Store(long key, Cell cell)
        {
            bool had = _cells.ContainsKey(key);
            // An emptied cell stays in the layer (and in _order) until Step evicts it, so lighting it again before then cannot list it twice.
            if (cell.Fire == 0 && cell.Wet == 0 && cell.Fuel == 0 && cell.Slick == 0 && !had) return;
            _cells[key] = cell;
            if (!had) _order.Add(key);
        }

        /// <summary>
        /// A brief element (a spark) scatters from a point: every exposed cell within <paramref name="reach"/> voxels that has an ignite rule for it may catch,
        /// with the rule's chance x the material's flammability x any accelerant, and starts burning as <see cref="HeatElement"/>. Unlike <see cref="Apply"/> it is weak:
        /// nothing wet, or in or beside water, ever catches. Returns how many cells caught.
        /// </summary>
        public int Strike(byte element, int x, int y, int z, int reach, ref SimRng rng)
        {
            if (element == 0 || element > _db.Elements.Count || !_db.TryElement(HeatElement, out var heat)) return 0;
            int lit = 0;
            for (int cy = y - reach; cy <= y + reach; cy++)
                for (int cz = z - reach; cz <= z + reach; cz++)
                    for (int cx = x - reach; cx <= x + reach; cx++)
                    {
                        if (cx < 0 || cy < 0 || cz < 0 || cx >= _world.X_SIZE || cy >= _world.Y_SIZE || cz >= _world.Z_SIZE) continue;
                        var v = _world.GetVoxel(cx, cy, cz);
                        if (!v.Active || v.Material == 0) continue;
                        float rule = _igniteChance[element, v.Material];
                        if (rule <= 0f || !Exposed(cx, cy, cz)) continue;
                        long key = Key(cx, cy, cz);
                        _cells.TryGetValue(key, out var cell);
                        if (cell.Fire != 0 || cell.Wet > 0) continue;
                        if (Fluid != null && (Fluid.WaterLevel(cx, cy, cz) > 0 || FindAdjacentWater(cx, cy, cz, out _, out _, out _))) continue;
                        float accel = cell.Fuel == 0 ? 1f : 1f + (cell.Factor - 1f) * cell.Fuel / 255f;
                        if (!rng.Chance(rule * _db.Material(v.Material).Flammability * accel)) continue;
                        cell.Fire = heat.Id; cell.BurnLeft = Math.Max(1, _db.Material(v.Material).BurnTicks);
                        TotalIgnitions++; _tel?.Count("chem.ignitions");
                        Store(key, cell);
                        BurningChanged?.Invoke(cx, cy, cz, true);
                        lit++;
                    }
            return lit;
        }

        // A spark flies through air: a cell with solid voxels on all six sides cannot be reached.
        bool Exposed(int x, int y, int z)
        {
            for (int d = 0; d < 6; d++)
            {
                int nx = x + Dx[d], ny = y + Dy[d], nz = z + Dz[d];
                if (nx < 0 || ny < 0 || nz < 0 || nx >= _world.X_SIZE || ny >= _world.Y_SIZE || nz >= _world.Z_SIZE) continue;
                if (!_world.GetVoxel(nx, ny, nz).Active) return true;
            }
            return false;
        }

        /// <summary>An element acts on a body from outside: fire ignites it (rule 1), water wets it or puts it out (rules 1 and 2). Chance is skipped.</summary>
        public bool ApplyToBody(string element, ChemistryBody body)
        {
            if (!_db.TryElement(element, out var el) || body.Burnt) return false;
            bool changed = false;
            if (body.Fire != 0 && _extinguishes[el.Id, body.Fire])
            {
                SetBodyFire(body, 0, 0); TotalExtinguished++; _tel?.Count("chem.extinguished"); changed = true;
            }
            if (body.Material != 0)
            {
                byte bodyWet = AbsorbedLevel(body.Material);
                if (_wetChance[el.Id, body.Material] > 0f && bodyWet > 0 && body.Wet != bodyWet) { body.Wet = bodyWet; changed = true; }
                if (_igniteChance[el.Id, body.Material] > 0f && body.Fire == 0)
                {
                    SetBodyFire(body, el.Id, Math.Max(1, _db.Material(body.Material).BurnTicks)); changed = true;
                }
            }
            return changed;
        }

        /// <summary>The element that heat alone ignites bodies with (it needs an ignite rule on the body's material, and the material needs ignitionHeat).</summary>
        public string HeatElement { get; set; } = "fire";
        /// <summary>How fast the flames climb a standing body, as a fraction of its height per second.</summary>
        public float FireClimbPerSecond { get; set; } = 0.08f;
        /// <summary>How fast a body's heat falls when it is not being heated, as a fraction of full per second.</summary>
        public float HeatCoolPerSecond { get; set; } = 0.25f;

        /// <summary>
        /// Radiant heat acts on a body from outside: <paramref name="samples"/> are the heat (0 to 1) from the feet up. A wet body only dries (faster, see StepBodies); a dry one
        /// heats while the exposure is high enough and cools when it is not; at full heat it ignites, with the flames starting at the sample where the heat is strongest.
        /// Rule 1 stays true: ignition needs an ignite rule from <see cref="HeatElement"/> on the material, and the material needs ignitionHeat.
        /// </summary>
        public void Expose(ChemistryBody b, ReadOnlySpan<float> samples, float dt)
        {
            float e = 0f; int top = -1;
            for (int i = 0; i < samples.Length; i++) if (samples[i] > e) { e = samples[i]; top = i; }       // the flames start where the heat is strongest
            b.Exposure = e;
            if (b.Burnt || b.Fire != 0 || b.Material == 0) { if (b.Fire != 0) b.Heat = 0f; return; }
            var mat = _db.Material(b.Material);
            if (mat == null || mat.IgnitionHeat <= 0f) return;
            if (b.Wet > 0) { b.Heat = Math.Max(0f, b.Heat - HeatCoolPerSecond * dt); return; }
            float rate = e / mat.IgnitionHeat - HeatCoolPerSecond * (1f - e);
            b.Heat = Math.Clamp(b.Heat + rate * dt, 0f, 1f);
            if (b.Heat < 1f) return;
            if (!_db.TryElement(HeatElement, out var el) || _igniteChance[el.Id, b.Material] <= 0f) { b.Heat = 1f; return; }
            SetBodyFire(b, el.Id, Math.Max(1, mat.BurnTicks));
            b.Heat = 0f;
            b.FireLevel = b.Height > 0f && samples.Length > 0 ? (Math.Max(0, top) + 0.5f) / samples.Length : 0f;
            _tel?.Count("chem.body.heatignitions");
        }

        void SetBodyFire(ChemistryBody body, byte element, int burnLeft)
        {
            bool was = body.Fire != 0;
            body.Fire = element; body.BurnLeft = burnLeft;
            if (element != 0 && !was && body.Height > 0f) body.FireLevel = Math.Max(body.FireLevel, 0.15f);       // lit by contact: low to start, heat ignition sets its own level
            if (element != 0) { body.Wet = 0; TotalIgnitions++; _tel?.Count("chem.body.ignitions"); }
            else { body.FireLevel = 0f; }
            if (was != (element != 0)) BodyBurningChanged?.Invoke(body, element != 0);
        }

        readonly List<long> _overlap = new List<long>();

        // Voxel cells a body overlaps: voxel centres within radius + half a voxel of the body centre. Fills _overlap (no allocation).
        void GatherOverlap(ChemistryBody b)
        {
            _overlap.Clear();
            float S = Voxel.SIZE;
            int x0 = (int)MathF.Floor((b.Position.X - b.Radius) / S), x1 = (int)MathF.Floor((b.Position.X + b.Radius) / S);
            int y0 = (int)MathF.Floor((b.Position.Y - b.Radius) / S), y1 = (int)MathF.Floor((b.Position.Y + b.Radius) / S);
            int z0 = (int)MathF.Floor((b.Position.Z - b.Radius) / S), z1 = (int)MathF.Floor((b.Position.Z + b.Radius) / S);
            float reach = b.Radius + S * 0.5f, reach2 = reach * reach;
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
            {
                if (x < 0 || y < 0 || z < 0) continue;
                var c = new Vector3((x + 0.5f) * S, (y + 0.5f) * S, (z + 0.5f) * S);
                if (Vector3.DistanceSquared(c, b.Position) <= reach2) _overlap.Add(Key(x, y, z));
            }
        }

        void StepBodies(ref SimRng rng, float wetDrop, float dt)
        {
            for (int bi = 0; bi < _bodies.Count; bi++)
            {
                var b = _bodies[bi];
                if (b.Burnt) continue;
                var mat = b.Material != 0 ? _db.Material(b.Material) : null;
                GatherOverlap(b);
                if (b.Fire != 0)
                {
                    if (b.Height > 0f) b.FireLevel = Math.Min(1f, b.FireLevel + FireClimbPerSecond * dt);
                    // A burning body acts on every flammable voxel it touches, exactly like a burning cell on its neighbours.
                    byte el = b.Fire;
                    foreach (long k in _overlap)
                    {
                        Unkey(k, out int x, out int y, out int z);
                        var v = _world.GetVoxel(x, y, z);
                        if (!v.Active || v.Material == 0) continue;
                        float rule = _igniteChance[el, v.Material];
                        if (rule <= 0f) continue;
                        _cells.TryGetValue(k, out var cell);
                        if (cell.Fire != 0) continue;
                        float accel = cell.Fuel == 0 ? 1f : 1f + (cell.Factor - 1f) * cell.Fuel / 255f;
                        float chance = rule * _db.Material(v.Material).Flammability * SpreadRate * accel * (1f - WetResistance * cell.Wet / 255f);
                        if (chance > 0f && rng.Chance(Math.Min(1f, chance))) _bodyIgnitions.Add((k, el));
                    }
                    if (--b.BurnLeft <= 0)
                    {
                        byte into = mat?.BurnsInto ?? 0;
                        SetBodyFire(b, 0, 0);
                        b.Burnt = true; b.Material = into;
                        TotalBurnouts++; _tel?.Count("chem.body.burnouts");
                        BodyBurntOut?.Invoke(b);
                    }
                }
                else
                {
                    if (b.Wet > 0 && !b.WetManaged)
                        b.Wet = Drain(b.Wet, wetDrop * (1f + b.Exposure * ((mat != null && mat.DryBoost > 1f ? mat.DryBoost : 1f) - 1f)), ref rng);       // heat dries it faster
                    // Catch fire from burning cells it touches: one roll, stronger with more burning cells (capped at 3).
                    if (mat != null && mat.Flammability > 0f)
                    {
                        byte source = 0; float rule = 0f; int n = 0;
                        foreach (long k in _overlap)
                        {
                            if (n >= 3 || !_cells.TryGetValue(k, out var c) || c.Fire == 0) continue;
                            float r = _igniteChance[c.Fire, b.Material];
                            if (r <= 0f) continue;
                            if (source == 0) { source = c.Fire; rule = r; }
                            n++;
                        }
                        if (n > 0)
                        {
                            float p = rule * mat.Flammability * SpreadRate * (1f - WetResistance * b.Wet / 255f);
                            float chance = 1f - MathF.Pow(1f - Math.Min(1f, Math.Max(0f, p)), n);
                            if (rng.Chance(chance)) SetBodyFire(b, source, Math.Max(1, mat.BurnTicks));
                        }
                    }
                }
            }
        }

        public void Step(in SimStep step)
        {
            var rng = SimRng.ForStep(step, "chemistry");
            _ignitions.Clear(); _burnouts.Clear();
            float wetDrop = 255f / Math.Max(1, WetSteps);
            float fuelDrop = SoakSteps > 0 ? 255f / SoakSteps : 0f;
            float slickDrop = SlickSteps > 0 ? 255f / SlickSteps : 0f;

            // Pass 1: decide (reads state as it was at the start of the step).
            foreach (long key in _order)
            {
                if (!_cells.TryGetValue(key, out var cell) || cell.Fire == 0) continue;
                Unkey(key, out int x, out int y, out int z);

                // Fire next to enough water goes out instead of spreading (applied after this loop, so the layer is not changed while read).
                if (Fluid != null && _waterId != 0 && FindAdjacentWater(x, y, z, out int wx, out int wy, out int wz))
                {
                    _waterHits.Add((x, y, z, wx, wy, wz));
                    continue;
                }

                for (int d = 0; d < 6; d++)
                {
                    int nx = x + Dx[d], ny = y + Dy[d], nz = z + Dz[d];
                    if (nx < 0 || ny < 0 || nz < 0) continue;
                    var nv = _world.GetVoxel(nx, ny, nz);
                    if (!nv.Active || nv.Material == 0) continue;
                    float rule = _igniteChance[cell.Fire, nv.Material];
                    if (rule <= 0f) continue;
                    long nk = Key(nx, ny, nz);
                    _cells.TryGetValue(nk, out var ncell);
                    if (ncell.Fire != 0) continue;

                    var nmat = _db.Material(nv.Material);
                    float wind = 1f + WindStrength * (Dx[d] * WindDirection.X + Dy[d] * WindDirection.Y + Dz[d] * WindDirection.Z);
                    float accel = ncell.Fuel == 0 ? 1f : 1f + (ncell.Factor - 1f) * ncell.Fuel / 255f;
                    float chance = rule * nmat.Flammability * DirectionBias[d] * Math.Max(0f, wind) * SpreadRate * accel
                                   * (1f - WetResistance * ncell.Wet / 255f);
                    if (Fluid != null && FindAdjacentWater(nx, ny, nz, out _, out _, out _)) chance *= 1f - WetResistance;   // a bank beside water is damp
                    if (chance > 0f && rng.Chance(Math.Min(1f, chance))) _ignitions.Add((nk, cell.Fire));
                }
            }

            // Water meets fire: put it out (rule 2), leave the cell wet, and boil a little of the water away.
            foreach (var (x, y, z, wx, wy, wz) in _waterHits)
            {
                if (ApplyElement(_waterId, x, y, z))
                {
                    int taken = Fluid.TakeWater(wx, wy, wz, EvaporationPerStep);
                    if (taken > 0) { _tel?.Count("chem.steam"); Steam?.Invoke(wx, wy, wz); }
                }
            }
            _waterHits.Clear();

            // Bodies act on the same snapshot as cells: their voxel ignitions join the pending list.
            _bodyIgnitions.Clear();
            StepBodies(ref rng, wetDrop, step.Dt);
            _ignitions.AddRange(_bodyIgnitions);

            // Pass 2: apply. Cells lit this step keep a full timer until the next step.
            _litNow.Clear();
            foreach (var (nk, element) in _ignitions)
            {
                _cells.TryGetValue(nk, out var ncell);
                if (ncell.Fire != 0) continue; // two neighbours lit it in the same step
                Unkey(nk, out int x, out int y, out int z);
                var mat = _db.Material(_world.GetVoxel(x, y, z).Material);
                ncell.Fire = element; ncell.BurnLeft = Math.Max(1, mat.BurnTicks);
                Store(nk, ncell);
                _litNow.Add(nk);
                TotalIgnitions++; _tel?.Count("chem.ignitions");
                BurningChanged?.Invoke(x, y, z, true);
            }

            int burning = 0, wetCount = 0;
            _scratch.Clear();
            foreach (long key in _order)
            {
                if (!_cells.TryGetValue(key, out var cell)) continue;
                bool wetBefore = cell.Wet > 0, fuelBefore = cell.Fuel > 0, slickBefore = cell.Slick > 0;
                if (cell.Slick > 0 && slickDrop > 0f) cell.Slick = Drain(cell.Slick, slickDrop, ref rng);
                if (cell.Fire != 0)
                {
                    cell.Wet = 0; // heat dries a cell
                    cell.Slick = 0; // and burns a coating off
                    if (!_litNow.Contains(key)) cell.BurnLeft--;
                    if (cell.BurnLeft <= 0) { _burnouts.Add(key); cell.Fire = 0; cell.BurnLeft = 0; cell.Fuel = 0; } // fuel is consumed with the voxel
                }
                else
                {
                    if (cell.Wet > 0) cell.Wet = Drain(cell.Wet, wetDrop, ref rng);
                    if (cell.Fuel > 0 && fuelDrop > 0f) cell.Fuel = Drain(cell.Fuel, fuelDrop, ref rng);
                }
                if ((cell.Wet > 0) != wetBefore || (cell.Fuel > 0) != fuelBefore)
                {
                    Unkey(key, out int cx, out int cy, out int cz);
                    CoatingChanged?.Invoke(cx, cy, cz, cell.Wet > 0, cell.Fuel > 0);
                }
                if ((cell.Slick > 0) != slickBefore) { Unkey(key, out int sx, out int sy, out int sz); SlickChanged?.Invoke(sx, sy, sz, cell.Slick > 0); }
                if (cell.Fire == 0 && cell.Wet == 0 && cell.Fuel == 0 && cell.Slick == 0) { _cells.Remove(key); continue; }
                _cells[key] = cell;
                _scratch.Add(key);
                if (cell.Fire != 0) burning++;
                if (cell.Wet > 0) wetCount++;
            }
            (_order, _scratch) = (_scratch, _order);

            // Burn-out conversion: the only place the voxel world is written.
            foreach (long key in _burnouts)
            {
                Unkey(key, out int x, out int y, out int z);
                BurningChanged?.Invoke(x, y, z, false);
                BurnOut(x, y, z);
            }

            BurningCount = burning; WetCount = wetCount;
            _tel?.Gauge("chem.burning", burning);
            _tel?.Gauge("chem.wet", wetCount);
        }

        /// <summary>
        /// Lowers a 0..255 level by a drop that is usually a fraction of a level per step. Casting the fraction away would take a whole level every step and
        /// make "Steps" settings mean something else, so the remainder rounds up now and then, from the step's own random stream (deterministic).
        /// </summary>
        static byte Drain(byte level, float drop, ref SimRng rng)
        {
            int whole = (int)drop;
            int d = whole + (rng.Chance(drop - whole) ? 1 : 0);
            return (byte)Math.Max(0, level - d);
        }

        void BurnOut(int x, int y, int z)
        {
            var v = _world.GetVoxel(x, y, z);
            var mat = _db.Material(v.Material);
            TotalBurnouts++; _tel?.Count("chem.burnouts");
            if (mat == null || mat.BurnsInto == 0)
            {
                _world.SetVoxelActive(x, y, z, false);
                _world.SetMaterial(x, y, z, 0);
                return;
            }
            var into = _db.Material(mat.BurnsInto);
            var top = into.HasColor ? new Color((int)(into.ColorRgb >> 16 & 0xFF), (int)(into.ColorRgb >> 8 & 0xFF), (int)(into.ColorRgb & 0xFF)) : new Color(v.TR, v.TG, v.TB);
            var side = into.HasColor ? top * 0.7f : new Color(v.SR, v.SG, v.SB);
            side.A = 255;
            _world.SetVoxel(x, y, z, true, v.Destructable, v.Type, top, side, into.Id);
            _world.QueueRebuild(x, y, z); // SetVoxel does not queue; the converted voxel must become visible
        }

        /// <summary>Wipes the water and the slippery coating off a cell at once (fire and accelerant are left alone). For tests and for a game that mops a floor. Returns true if anything changed.</summary>
        public bool Dry(int x, int y, int z)
        {
            long key = Key(x, y, z);
            if (!_cells.TryGetValue(key, out var cell) || (cell.Wet == 0 && cell.Slick == 0)) return false;
            bool wasWet = cell.Wet > 0, wasSlick = cell.Slick > 0;
            cell.Wet = 0; cell.Slick = 0;
            _cells[key] = cell;      // Step evicts it if nothing else is left
            if (wasWet) CoatingChanged?.Invoke(x, y, z, false, cell.Fuel > 0);
            if (wasSlick) SlickChanged?.Invoke(x, y, z, false);
            return true;
        }

        /// <summary>Forgets every burning and wet cell and zeroes the totals. Does not touch the voxel world and raises no events.</summary>
        public void Reset()
        {
            foreach (var b in _bodies) { b.Fire = 0; b.BurnLeft = 0; b.Wet = 0; }
            _cells.Clear(); _order.Clear(); _scratch.Clear(); _ignitions.Clear(); _burnouts.Clear(); _litNow.Clear();
            BurningCount = WetCount = 0;
            TotalIgnitions = TotalBurnouts = TotalExtinguished = 0;
        }

        /// <summary>Fingerprint of the element layer (sorted, so it does not depend on insertion order). Voxel state is hashed by callers.</summary>
        public ulong StateHash()
        {
            var keys = new List<long>(_cells.Keys);
            keys.Sort();
            var h = SimHash.Create();
            foreach (var k in keys)
            {
                var c = _cells[k];
                if (c.Fire == 0 && c.Wet == 0 && c.Fuel == 0 && c.Slick == 0) continue;
                h.Add(k); h.Add(c.Fire); h.Add(c.BurnLeft); h.Add(c.Wet); h.Add(c.Fuel); h.Add(c.Factor); h.Add(c.Slick); h.Add(c.SlickFactor);
            }
            return h.Value;
        }
    }
}
