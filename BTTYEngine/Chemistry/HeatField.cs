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
        /// <summary>Strength of the gusts in the plume as a fraction of Speed (0 = a smooth steady updraft).</summary>
        public float Turbulence;
        public bool Active => Speed > 0f && Height > 0f && Radius > 0f && CountFull > 0f;
    }

    /// <summary>How far heat reaches by radiation (data from the fire element). Radius 0 means none.</summary>
    public struct RadiantProfile
    {
        public float Radius, Scale;
        public bool Active => Radius > 0f && Scale > 0f;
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
        /// <summary>The body this heat belongs to (the hero holding a torch): its radiant heat never warms that body.</summary>
        public object Owner;
        public void Emit(HeatField field) { if (Enabled && Power > 0f) field.Add(Position, Power, Owner); }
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
        public RadiantProfile Radiant;

        struct Point { public Vector3 Position; public float Power; public object Owner; }
        // Radiant heat: burning cells are merged into one-unit cells (summed power, power-weighted centre) so a big fire is a few dozen points, not hundreds.
        readonly Dictionary<long, Point> _coarse = new Dictionary<long, Point>();
        readonly List<Point> _owned = new List<Point>();
        Point[] _points = new Point[64]; int _pointCount; bool _dirty;
        /// <summary>How many columns (of voxel width) to search either side of a point: a plume wider than this is cut off.</summary>
        public int Reach { get; set; } = 3;

        public int ColumnCount => _cols.Count;
        public bool Any => _cols.Count > 0;

        static long Key(int ix, int iz) => ((long)ix << 32) ^ (uint)iz;

        public void Clear() { _cols.Clear(); _coarse.Clear(); _owned.Clear(); _pointCount = 0; _dirty = false; }

        /// <summary>Adds heat at a world position: <paramref name="power"/> is a number of burning cells; the point is the top of the heat.</summary>
        /// <param name="owner">A body this heat never warms (see <see cref="RadiantAt"/>); null for heat that warms everything.</param>
        public void Add(Vector3 position, float power, object owner = null)
        {
            _dirty = true;
            if (owner != null) _owned.Add(new Point { Position = position, Power = power, Owner = owner });
            else
            {
                long ck = ((long)(int)MathF.Round(position.X) & 0x1FFFFF) << 42 | ((long)(int)MathF.Round(position.Y) & 0x1FFFFF) << 21 | ((long)(int)MathF.Round(position.Z) & 0x1FFFFF);
                _coarse.TryGetValue(ck, out var cp);
                cp.Position += position * power; cp.Power += power;
                _coarse[ck] = cp;
            }
            int ix = (int)MathF.Round(position.X / Voxel.SIZE), iz = (int)MathF.Round(position.Z / Voxel.SIZE);
            long k = Key(ix, iz);
            if (_cols.TryGetValue(k, out var c)) { c.Power += power; c.Top = Math.Max(c.Top, position.Y); }
            else c = new Column { Power = power, Top = position.Y };
            _cols[k] = c;
        }

        public bool TryColumn(int ix, int iz, out Column column) => _cols.TryGetValue(Key(ix, iz), out column);

        void Finish()
        {
            _dirty = false; _pointCount = 0;
            int need = _coarse.Count + _owned.Count;
            if (_points.Length < need) Array.Resize(ref _points, Math.Max(need, _points.Length * 2));
            foreach (var kv in _coarse) { var p = kv.Value; p.Position /= p.Power; _points[_pointCount++] = p; }
            for (int i = 0; i < _owned.Count; i++) _points[_pointCount++] = _owned[i];
        }

        /// <summary>
        /// Radiant heat at a point, 0 to 1: the sum over heat sources within the radius of power times (1 - distance / radius) squared, passed through 1 - exp(-scale * sum) so it
        /// saturates smoothly. Distance is in three dimensions. Sources owned by <paramref name="ignore"/> are skipped (a hero holding a torch is not warmed by it).
        /// </summary>
        public float RadiantAt(Vector3 p, object ignore = null)
        {
            if (!Radiant.Active) return 0f;
            if (_dirty) Finish();
            float sum = 0f, r = Radiant.Radius;
            for (int i = 0; i < _pointCount; i++)
            {
                ref var pt = ref _points[i];
                if (ignore != null && ReferenceEquals(pt.Owner, ignore)) continue;
                float d = Vector3.Distance(pt.Position, p);
                if (d >= r) continue;
                float t = 1f - d / r;
                sum += pt.Power * t * t;
            }
            return sum <= 0f ? 0f : 1f - MathF.Exp(-Radiant.Scale * sum);
        }

        /// <summary>The upward air speed at a point (world units per second). Zero with no heat, no profile, below the heat or away from it.</summary>
        public float UpdraftAt(Vector3 p) => UpdraftAt(p, out _);

        /// <summary>
        /// As <see cref="UpdraftAt(Vector3)"/>, and also how much plume there is at the point (0 to 1), counting a margin above the top where the updraft has faded but
        /// the air is still stirred. The gusts use it, so they are strongest in the plume and carry things out of it at the top.
        /// </summary>
        public float UpdraftAt(Vector3 p, out float presence)
        {
            presence = 0f;
            if (_cols.Count == 0 || !Profile.Active) return 0f;
            float pres = 0f;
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
                    float stir = 1f - above / (plumeHeight * 1.5f);                  // the stirred air reaches half as high again as the updraft
                    if (stir <= 0f) continue;
                    float sigma = Profile.Radius * (1f + above / Profile.Height);   // widens with height
                    float ddx = p.X - ix * Voxel.SIZE, ddz = p.Z - iz * Voxel.SIZE;
                    float side = MathF.Exp(-(ddx * ddx + ddz * ddz) / (2f * sigma * sigma));
                    float strength = Math.Min(1f, col.Power / Profile.CountFull);
                    pres += strength * side * ramp * stir;
                    if (decay <= 0f) continue;
                    sum += Profile.Speed * strength * side * ramp * decay;
                }
                presence = Math.Min(1f, pres);
            return Profile.Speed * (1f - MathF.Exp(-sum / Profile.Speed));          // several columns add, smoothly up to the full speed and no further
        }
    }

    /// <summary>Rebuilds the heat field on the shared clock (after chemistry, so the field sees this step's fires), and carries the chemistry wind into the air.</summary>
    public sealed class HeatSystem : ISimSystem
    {
        readonly List<IHeatSource> _sources = new List<IHeatSource>();
        readonly AirField _air; readonly ChemistrySim _wind;

        /// <summary>Heights up a body, as fractions of its height, at which the radiant heat is sampled.</summary>
        static readonly float[] SampleFractions = { 0.1f, 0.33f, 0.6f, 0.8f };

        /// <param name="windFrom">Optional: the air takes its wind from this simulation's wind settings, and the heat warms the simulation's bodies.</param>
        public HeatSystem(AirField air, ChemistrySim windFrom = null) { _air = air; _wind = windFrom; }
        public string Name => "heat";
        public int Divisor { get; set; } = 4;       // 30 Hz, with chemistry

        public void Add(IHeatSource source) { if (!_sources.Contains(source)) _sources.Add(source); }
        public bool Remove(IHeatSource source) => _sources.Remove(source);

        public void Step(in SimStep step) { _air.Time = (float)(step.Tick % 12000000L * SimClock.BaseDt); Rebuild(); ExposeBodies(step.Dt); }

        /// <summary>Gives every body of the simulation the radiant heat at its feet, knees, waist and chest (or at its centre when it has no height).</summary>
        public void ExposeBodies(float dt)
        {
            if (_wind == null || !_air.Heat.Radiant.Active) return;
            var bodies = _wind.Bodies;
            Span<float> samples = stackalloc float[SampleFractions.Length];
            for (int i = 0; i < bodies.Count; i++)
            {
                var b = bodies[i];
                if (b.Height > 0f)
                {
                    float feet = b.Position.Y - b.Height * 0.5f;
                    for (int k = 0; k < samples.Length; k++)
                        samples[k] = _air.Heat.RadiantAt(new Vector3(b.Position.X, feet + SampleFractions[k] * b.Height, b.Position.Z), b);
                    _wind.Expose(b, samples, dt);
                }
                else
                {
                    samples[0] = _air.Heat.RadiantAt(b.Position, b);
                    _wind.Expose(b, samples.Slice(0, 1), dt);
                }
            }
        }

        /// <summary>Rebuilds now (the clock does it every step; tests and tools may call it directly).</summary>
        public void Rebuild()
        {
            _air.Heat.Clear();
            for (int i = 0; i < _sources.Count; i++) _sources[i].Emit(_air.Heat);
            if (_wind != null) _air.FollowWind(_wind);
        }
    }
}
