using System;
using System.Collections.Generic;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Chemistry
{
    /// <summary>How hot air rises above heat (data from the fire element). Speed 0 means no updraft.</summary>
    public struct PlumeProfile
    {
        public float Speed, Height, Radius, CountFull;
        public bool Active => Speed > 0f && Height > 0f && Radius > 0f && CountFull > 0f;
    }

    /// <summary>Something that gives off heat: it adds heat points to the field each time the field is rebuilt.</summary>
    public interface IHeatSource
    {
        void Emit(HeatField field);
    }

    /// <summary>A heat source the game owns outright (a campfire, a torch): a position and a strength in burning cells. Off gives nothing.</summary>
    public sealed class PointHeat : IHeatSource
    {
        public Vector3 Position;
        /// <summary>Strength as a number of burning cells in one column; the plume is full at the profile's countFull.</summary>
        public float Power = 1f;
        public bool Enabled = true;
        public PointHeat(Vector3 position, float power) { Position = position; Power = power; }
        public void Emit(HeatField field) { if (Enabled && Power > 0f) field.Add(Position, Power); }
    }

    /// <summary>Burning cells of a chemistry simulation as heat: one point per cell, at the top of the cell. A fire put out by water stops here on the next rebuild.</summary>
    public sealed class ChemistryHeat : IHeatSource
    {
        readonly ChemistrySim _sim; readonly List<ChemistrySim.BurningCell> _cells = new List<ChemistrySim.BurningCell>();
        public ChemistryHeat(ChemistrySim sim) { _sim = sim; }
        public void Emit(HeatField field)
        {
            _sim.GetBurning(_cells);
            for (int i = 0; i < _cells.Count; i++)
            {
                var c = _cells[i];
                field.Add(new Vector3(c.X * Voxel.SIZE, c.Y * Voxel.SIZE + Voxel.HALF_SIZE, c.Z * Voxel.SIZE), 1f);
            }
        }
    }

    /// <summary>
    /// Heat gathered into columns (one per voxel column: the burning count and the highest point), rebuilt every chemistry step from the heat sources, so asking for the
    /// updraft at a point is a handful of lookups and not a sum over every burning cell. Nothing allocates once the table has grown to the fire's size.
    /// </summary>
    public sealed class HeatField
    {
        public struct Column { public float Power; public float Top; }

        readonly Dictionary<long, Column> _cols = new Dictionary<long, Column>();
        public PlumeProfile Profile;
        /// <summary>How many columns (of voxel width) to search either side of a point: a plume wider than this is cut off.</summary>
        public int Reach { get; set; } = 3;

        public int ColumnCount => _cols.Count;
        public bool Any => _cols.Count > 0;

        static long Key(int ix, int iz) => ((long)ix << 32) ^ (uint)iz;

        public void Clear() { _cols.Clear(); }

        /// <summary>Adds heat at a world position: <paramref name="power"/> is a number of burning cells; the point is the top of the heat.</summary>
        public void Add(Vector3 position, float power)
        {
            int ix = (int)MathF.Round(position.X / Voxel.SIZE), iz = (int)MathF.Round(position.Z / Voxel.SIZE);
            long k = Key(ix, iz);
            if (_cols.TryGetValue(k, out var c)) { c.Power += power; c.Top = Math.Max(c.Top, position.Y); }
            else c = new Column { Power = power, Top = position.Y };
            _cols[k] = c;
        }

        public bool TryColumn(int ix, int iz, out Column column) => _cols.TryGetValue(Key(ix, iz), out column);

        /// <summary>The upward air speed at a point (world units per second). Zero with no heat, no profile, below the heat or away from it.</summary>
        public float UpdraftAt(Vector3 p)
        {
            if (_cols.Count == 0 || !Profile.Active) return 0f;
            int cx = (int)MathF.Round(p.X / Voxel.SIZE), cz = (int)MathF.Round(p.Z / Voxel.SIZE);
            float sum = 0f;
            for (int dx = -Reach; dx <= Reach; dx++)
                for (int dz = -Reach; dz <= Reach; dz++)
                {
                    int ix = cx + dx, iz = cz + dz;
                    if (!_cols.TryGetValue(Key(ix, iz), out var col)) continue;
                    float h = p.Y - col.Top;
                    float ramp = Math.Clamp((h + 0.25f) / 0.5f, 0f, 1f);             // builds over the top of the fire, nothing well below its top
                    if (ramp <= 0f) continue;
                    float above = Math.Max(0f, h);
                    float plumeHeight = Profile.Height * MathF.Sqrt(Math.Max(1f, col.Power));
                    float decay = 1f - above / plumeHeight;
                    if (decay <= 0f) continue;
                    float sigma = Profile.Radius * (1f + above / Profile.Height);   // widens with height
                    float ddx = p.X - ix * Voxel.SIZE, ddz = p.Z - iz * Voxel.SIZE;
                    float side = MathF.Exp(-(ddx * ddx + ddz * ddz) / (2f * sigma * sigma));
                    float strength = Math.Min(1f, col.Power / Profile.CountFull);
                    sum += Profile.Speed * strength * side * ramp * decay;
                }
            return Profile.Speed * (1f - MathF.Exp(-sum / Profile.Speed));          // several columns add, smoothly up to the full speed and no further
        }
    }

    /// <summary>Rebuilds the heat field on the shared clock (after chemistry, so the field sees this step's fires), and carries the chemistry wind into the air.</summary>
    public sealed class HeatSystem : ISimSystem
    {
        readonly List<IHeatSource> _sources = new List<IHeatSource>();
        readonly AirField _air; readonly ChemistrySim _wind;

        /// <param name="windFrom">Optional: the air takes its wind from this simulation's wind settings.</param>
        public HeatSystem(AirField air, ChemistrySim windFrom = null) { _air = air; _wind = windFrom; }
        public string Name => "heat";
        public int Divisor { get; set; } = 4;       // 30 Hz, with chemistry

        public void Add(IHeatSource source) { if (!_sources.Contains(source)) _sources.Add(source); }
        public bool Remove(IHeatSource source) => _sources.Remove(source);

        public void Step(in SimStep step) { Rebuild(); }

        /// <summary>Rebuilds now (the clock does it every step; tests and tools may call it directly).</summary>
        public void Rebuild()
        {
            _air.Heat.Clear();
            for (int i = 0; i < _sources.Count; i++) _sources[i].Emit(_air.Heat);
            if (_wind != null) _air.FollowWind(_wind);
        }
    }
}
