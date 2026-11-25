using System;
using System.Collections.Generic;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Fluids
{
    /// <summary>One water cell for readers (renderers, queries).</summary>
    public readonly record struct FluidCell(int X, int Y, int Z, int Level);

    /// <summary>
    /// Cellular water over a <see cref="VoxelWorld"/> (Tier A of the fluids plan): one level per cell, 0 to <see cref="MaxLevel"/>,
    /// in full 3D with Y up. Water falls first, then levels out sideways. Volume is conserved: every move is a transfer, and the only
    /// ways water appears or disappears are sources, drains and water squeezed out of a cell a voxel was placed in (counted in
    /// <see cref="LostVolume"/> when it has nowhere to go).
    ///
    /// State is sparse and event driven: only cells whose level or surroundings changed are processed, so a settled lake costs nothing.
    /// Deterministic: cells are processed in a fixed order (lowest first), sideways neighbour order rotates with the tick, and there is
    /// no randomness. Any active voxel is solid. Cells outside the world count as solid.
    /// </summary>
    public sealed class FluidSim : ISimSystem, IFluidSource, IDisposable
    {
        public const int MaxLevel = 1024;

        static readonly int[] Dx = { 1, -1, 0, 0 };
        static readonly int[] Dz = { 0, 0, 1, -1 };

        readonly VoxelWorld _world;
        readonly Telemetry _tel;
        readonly Dictionary<long, int> _levels = new Dictionary<long, int>();
        HashSet<long> _active = new HashSet<long>();
        HashSet<long> _next = new HashSet<long>();
        readonly List<long> _order = new List<long>();
        readonly List<(long key, int delta)> _flows = new List<(long, int)>();
        readonly Dictionary<long, int> _inflow = new Dictionary<long, int>();
        readonly List<(long key, int rate)> _sources = new List<(long, int)>();
        readonly HashSet<long> _drains = new HashSet<long>();

        public string Name => "fluid";
        public int Divisor { get; set; } = 2; // 60 Hz at the 120 Hz base

        /// <summary>Most level a cell can pass downward in one step. 255 means water falls a whole cell per step.</summary>
        public int FallRate { get; set; } = MaxLevel;
        /// <summary>Divisor for sideways levelling: a cell passes (difference / SpreadDivisor) per lower neighbour per step. At least 5 so four neighbours can never take more than the cell has; lower values are clamped to 5.</summary>
        public int SpreadDivisor { get; set; } = 5;

        /// <summary>How many sideways levelling passes run per step. More passes make water spread faster; 1 is the cheapest.</summary>
        public int SpreadIterations { get; set; } = 3;

        /// <summary>Density of this liquid in kg/m3, used by body coupling.</summary>
        public float Density { get; set; } = 1000f;
        public float LinearDrag { get; set; } = 2.5f;
        public float AngularDrag { get; set; } = 1.5f;

        /// <summary>Takes the tuning values of a loaded fluid profile.</summary>
        public void ApplyProfile(FluidDef profile)
        {
            SpreadIterations = profile.SpreadIterations;
            FilmEvaporation = profile.FilmEvaporation;
            Density = profile.Density;
            LinearDrag = profile.LinearDrag;
            AngularDrag = profile.AngularDrag;
        }

        /// <summary>
        /// Turns the share of a cell's water that moved in a step into a current speed, in world units per second. 1 would mean a cell
        /// passing 20 percent of its water on moves at 6 units per second; the default keeps streams at a believable walking pace.
        /// </summary>
        public float CurrentScale { get; set; } = 0.2f;
        /// <summary>How much of the previous current survives each step (0 to 1). Higher is smoother and slower to settle.</summary>
        public float CurrentPersistence { get; set; } = 0.7f;

        readonly Dictionary<long, Vector3> _current = new Dictionary<long, Vector3>();
        readonly Dictionary<long, Vector3> _currentAcc = new Dictionary<long, Vector3>();
        readonly List<long> _currentKeys = new List<long>();

        /// <summary>Horizontal water velocity in a cell (world units per second), estimated from how water spread through it recently. Zero where nothing flows or only falls.</summary>
        public Vector3 CurrentAt(int x, int y, int z) => _current.TryGetValue(Key(x, y, z), out var v) ? v : Vector3.Zero;

        void AddCurrent(long key, Vector3 v)
        {
            _currentAcc.TryGetValue(key, out var cur);
            _currentAcc[key] = cur + v;
        }

        public long TotalAdded { get; private set; }
        public long TotalDrained { get; private set; }
        /// <summary>Water removed by <see cref="FilmEvaporation"/>.</summary>
        public long TotalEvaporated { get; private set; }

        /// <summary>Cells holding this level or less that cannot spread any further dry up. 0 (default) keeps every drop, so thin films of a few units can remain at the edge of a puddle.</summary>
        public int FilmEvaporation { get; set; }
        /// <summary>Water that had nowhere to go when a voxel took its cell.</summary>
        public long LostVolume { get; private set; }
        public int CellCount => _levels.Count;
        /// <summary>Cells waiting to be processed next step. Zero means the water has settled and a step costs nothing.</summary>
        public int PendingCount => _next.Count;
        /// <summary>Sum of all levels (MaxLevel = one full cell). Conserved apart from sources, drains and <see cref="LostVolume"/>.</summary>
        public long Volume { get; private set; }

        public FluidSim(VoxelWorld world, Telemetry telemetry = null)
        {
            _world = world; _tel = telemetry;
            _world.VoxelChanged += OnVoxelChanged;
        }

        public void Dispose() => _world.VoxelChanged -= OnVoxelChanged;

        // y is the most significant part so that sorting keys processes the lowest cells first.
        static long Key(int x, int y, int z) => ((long)y << 42) | ((long)z << 21) | (long)x;
        static void Unkey(long k, out int x, out int y, out int z)
        {
            x = (int)(k & 0x1FFFFF); z = (int)((k >> 21) & 0x1FFFFF); y = (int)((k >> 42) & 0x1FFFFF);
        }

        /// <summary>True for any active voxel and for cells outside the world (water treats both as walls).</summary>
        public bool IsSolid(int x, int y, int z) => Solid(x, y, z);

        /// <summary>Increases whenever any cell's level changes. Renderers use it to know when to rebuild.</summary>
        public long Version { get; private set; }

        bool Solid(int x, int y, int z)
        {
            if (x < 0 || y < 0 || z < 0 || x >= _world.X_SIZE || y >= _world.Y_SIZE || z >= _world.Z_SIZE) return true;
            return _world.GetVoxel(x, y, z).Active;
        }

        int IFluidSource.WaterLevel(int x, int y, int z) => Level(x, y, z);
        int IFluidSource.TakeWater(int x, int y, int z, int amount) => RemoveWater(x, y, z, amount);

        public int Level(int x, int y, int z) => _levels.TryGetValue(Key(x, y, z), out int l) ? l : 0;

        /// <summary>Copies every water cell into a caller-owned list (cleared first), in no particular order.</summary>
        public void GetCells(List<FluidCell> into)
        {
            into.Clear();
            foreach (var kv in _levels) { Unkey(kv.Key, out int x, out int y, out int z); into.Add(new FluidCell(x, y, z, kv.Value)); }
        }

        void Set(long key, int level)
        {
            _levels.TryGetValue(key, out int old);
            if (level == old) return;
            Volume += level - old;
            Version++;
            if (level <= 0) _levels.Remove(key); else _levels[key] = level;
            Wake(key);
        }

        void Wake(long key)
        {
            Unkey(key, out int x, out int y, out int z);
            _next.Add(key);
            if (y > 0) _next.Add(Key(x, y - 1, z));
            _next.Add(Key(x, y + 1, z));
            for (int d = 0; d < 4; d++) if (x + Dx[d] >= 0 && z + Dz[d] >= 0) _next.Add(Key(x + Dx[d], y, z + Dz[d]));
        }

        /// <summary>Adds water to a cell. What does not fit rises to the cell above. Returns the amount actually placed.</summary>
        public int AddWater(int x, int y, int z, int amount)
        {
            int placed = 0;
            for (int up = 0; up < 16 && amount > 0; up++, y++)
            {
                if (Solid(x, y, z)) break;
                long k = Key(x, y, z);
                _levels.TryGetValue(k, out int cur);
                int add = Math.Min(amount, MaxLevel - cur);
                if (add <= 0) continue;
                Set(k, cur + add);
                amount -= add; placed += add;
            }
            TotalAdded += placed;
            return placed;
        }

        /// <summary>Removes up to amount from a cell. Returns the amount removed.</summary>
        public int RemoveWater(int x, int y, int z, int amount)
        {
            long k = Key(x, y, z);
            if (!_levels.TryGetValue(k, out int cur)) return 0;
            int take = Math.Min(cur, amount);
            Set(k, cur - take);
            TotalDrained += take;
            return take;
        }

        /// <summary>A source adds <paramref name="ratePerStep"/> to its cell every fluid step (it rises when the cell is full).</summary>
        public void AddSource(int x, int y, int z, int ratePerStep) => _sources.Add((Key(x, y, z), ratePerStep));
        public void ClearSources() => _sources.Clear();
        /// <summary>A drain empties its cell every step.</summary>
        public void AddDrain(int x, int y, int z) => _drains.Add(Key(x, y, z));
        public void ClearDrains() => _drains.Clear();

        /// <summary>Forgets all water, sources and drains. The voxel world is untouched.</summary>
        public void Reset()
        {
            _levels.Clear(); _active.Clear(); _next.Clear(); _sources.Clear(); _drains.Clear(); _current.Clear(); _currentAcc.Clear();
            Volume = 0; TotalAdded = TotalDrained = TotalEvaporated = LostVolume = 0;
            Version++;   // renderers must notice that the water is gone
        }

        void OnVoxelChanged(VoxelChange c)
        {
            long k = Key(c.X, c.Y, c.Z);
            if (c.After.Active && _levels.TryGetValue(k, out int level))
            {
                // A voxel took this cell: push the water up, then sideways. Anything left over is lost and counted.
                Set(k, 0);
                int left = level;
                left -= PlaceNear(c.X, c.Y + 1, c.Z, left);
                for (int d = 0; d < 4 && left > 0; d++) left -= PlaceNear(c.X + Dx[d], c.Y, c.Z + Dz[d], left);
                if (left > 0) { LostVolume += left; _tel?.Count("fluid.lost", left); }
            }
            if (!c.After.Active) Wake(k);
        }

        int PlaceNear(int x, int y, int z, int amount)
        {
            if (x < 0 || z < 0 || Solid(x, y, z)) return 0;
            long k = Key(x, y, z);
            _levels.TryGetValue(k, out int cur);
            int add = Math.Min(amount, MaxLevel - cur);
            if (add > 0) Set(k, cur + add);
            return Math.Max(0, add);
        }

        public void Step(in SimStep step)
        {
            // Sources and drains first, so the new water is processed this step.
            foreach (var (key, rate) in _sources)
            {
                Unkey(key, out int x, out int y, out int z);
                AddWater(x, y, z, rate);
            }
            foreach (var key in _drains)
            {
                if (_levels.TryGetValue(key, out int l)) { TotalDrained += l; Set(key, 0); }
            }

            // Work on the cells woken since the last step, lowest first.
            (_active, _next) = (_next, _active);
            _next.Clear();
            _order.Clear();
            foreach (var k in _active) _order.Add(k);
            _order.Sort();
            int rot = (int)((step.Tick / Math.Max(1, Divisor)) & 3);   // the system only sees every Divisor-th tick, so count its own steps
            int processed = 0;

            // Phase A: fall, lowest cells first (a column drops through in one step; that cascade is vertical only, so it has no sideways bias).
            foreach (long key in _order)
            {
                if (!_levels.TryGetValue(key, out int L) || L <= 0) continue;
                processed++;
                Unkey(key, out int x, out int y, out int z);
                if (y > 0 && !Solid(x, y - 1, z))
                {
                    long bk = Key(x, y - 1, z);
                    _levels.TryGetValue(bk, out int bl);
                    int m = Math.Min(Math.Min(L, MaxLevel - bl), FallRate);
                    if (m > 0) { Set(bk, bl + m); Set(key, L - m); }   // falling is not turned into a current: a cell per step is an artefact, not a speed
                }
            }

            // Phase B: level out sideways, SpreadIterations times. Every flow in an iteration is decided from the same snapshot and applied
            // afterwards, so the processing order cannot push water in one direction. A cell only spreads when it is supported (solid or
            // full water below). Water reaching an unsupported neighbour (a ledge) is handed over whole, since it falls straight away.
            int evaporated = 0;
            for (int it = 0; it < Math.Max(1, SpreadIterations); it++)
            {
                _flows.Clear(); _inflow.Clear();
                foreach (long key in _order)
                {
                    if (!_levels.TryGetValue(key, out int L) || L < 1) continue;
                    Unkey(key, out int x, out int y, out int z);
                    if (y > 0 && !Solid(x, y - 1, z) && Level(x, y - 1, z) < MaxLevel) continue;   // still falling: not supported yet

                    int remaining = L;
                    int flowsBefore = _flows.Count;
                    for (int i = 0; i < 4 && remaining > 0; i++)
                    {
                        int d = (i + rot + it) & 3;
                        int nx = x + Dx[d], nz = z + Dz[d];
                        if (nx < 0 || nz < 0 || Solid(nx, y, nz)) continue;
                        long nk = Key(nx, y, nz);
                        int nl = Level(nx, y, nz);
                        int diff = L - nl;
                        if (diff < 2) continue;
                        int flow = Math.Min(remaining, diff / Math.Max(5, SpreadDivisor));
                        bool ledge = y > 0 && !Solid(nx, y - 1, nz) && Level(nx, y - 1, nz) < MaxLevel;
                        if (ledge)
                        {
                            _inflow.TryGetValue(nk, out int already);
                            flow = Math.Min(Math.Min(remaining, diff / 2), Math.Max(0, MaxLevel - nl - already));
                        }
                        // A drain takes everything that reaches it; no residue is left lying next to it.
                        if (_drains.Contains(nk)) flow = remaining;
                        if (flow < 1) continue;
                        _flows.Add((key, -flow)); _flows.Add((nk, flow));
                        var vSide = new Vector3(Dx[d], 0f, Dz[d]) * (Voxel.SIZE * CurrentScale * flow / Math.Max(L, 1));
                        AddCurrent(key, vSide); AddCurrent(nk, vSide);
                        _inflow.TryGetValue(nk, out int inf); _inflow[nk] = inf + flow;
                        remaining -= flow;
                    }
                    // A thin film that cannot spread any further dries up (optional; 0 keeps every drop).
                    if (it == 0 && FilmEvaporation > 0 && L <= FilmEvaporation && _flows.Count == flowsBefore)
                    { _flows.Add((key, -L)); evaporated += L; }
                }
                foreach (var (k, delta) in _flows)
                {
                    _levels.TryGetValue(k, out int cur);
                    Set(k, cur + delta);
                }
            }
            TotalEvaporated += evaporated;

            // Current: exponential moving average of the transfers seen this step (speed = share moved x cell size / step time).
            float dt = Math.Max(1, Divisor) / 120f;
            _currentKeys.Clear();
            foreach (var k in _current.Keys) _currentKeys.Add(k);
            foreach (var k in _currentKeys)
            {
                _currentAcc.TryGetValue(k, out var a);
                var v = _current[k] * CurrentPersistence + (a / dt) * (1f - CurrentPersistence);
                if (v.LengthSquared() < 1e-4f) _current.Remove(k); else _current[k] = v;
                _currentAcc.Remove(k);
            }
            foreach (var kv in _currentAcc)
            {
                var v = (kv.Value / dt) * (1f - CurrentPersistence);
                if (v.LengthSquared() >= 1e-4f) _current[kv.Key] = v;
            }
            _currentAcc.Clear();

            _tel?.Gauge("fluid.cells", _levels.Count);
            _tel?.Gauge("fluid.volume", Volume);
            _tel?.Gauge("fluid.processed", processed);
        }

        /// <summary>Fingerprint of all water cells, independent of insertion order.</summary>
        public ulong StateHash()
        {
            var keys = new List<long>(_levels.Keys);
            keys.Sort();
            var h = SimHash.Create();
            foreach (var k in keys) { h.Add(k); h.Add(_levels[k]); }
            return h.Value;
        }
    }
}
