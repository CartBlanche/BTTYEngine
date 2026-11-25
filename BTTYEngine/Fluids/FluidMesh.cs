using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Fluids
{
    /// <summary>One draw call's worth of water geometry. Indices are 16 bit, so a batch holds at most 16000 vertices.</summary>
    public sealed class FluidBatch
    {
        public const int MaxVertices = 16000;
        public readonly VertexPositionNormalColor[] Vertices = new VertexPositionNormalColor[MaxVertices];
        public readonly short[] Indices = new short[MaxVertices / 4 * 6];
        public int VertexCount;
        public int QuadCount => VertexCount / 4;
    }

    /// <summary>
    /// Builds renderable water geometry from a <see cref="FluidSim"/> without touching the GPU: a top face for every cell with no
    /// water above it, and side faces only where the neighbouring cell holds less water (the exposed part). Surfaces are partial
    /// voxel heights, so a half-full cell looks half full. Rebuild when <see cref="FluidSim.Version"/> changes.
    /// </summary>
    public sealed class FluidMesh
    {
        public Color ShallowColor = new Color(90, 170, 255, 170);
        public Color DeepColor = new Color(20, 70, 190, 215);

        readonly List<FluidBatch> _batches = new List<FluidBatch>();
        readonly List<FluidCell> _cells = new List<FluidCell>();
        int _used;
        long _builtVersion = -1;

        public IReadOnlyList<FluidBatch> Batches => _batches;
        public int BatchCount => _used;
        public int QuadCount { get { int n = 0; for (int i = 0; i < _used; i++) n += _batches[i].QuadCount; return n; } }

        /// <summary>Rebuilds if the simulation changed since the last build. Returns true when it did.</summary>
        public bool Update(FluidSim sim)
        {
            if (sim.Version == _builtVersion) return false;
            Build(sim);
            return true;
        }

        public void Build(FluidSim sim)
        {
            _builtVersion = sim.Version;
            _used = 0;
            sim.GetCells(_cells);
            // Stable order so the output does not depend on dictionary enumeration.
            _cells.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X));

            float S = Voxel.SIZE, H = Voxel.HALF_SIZE;
            foreach (var c in _cells)
            {
                float cx = c.X * S, cz = c.Z * S;
                float floor = c.Y * S - H;
                float top = floor + S * c.Level / FluidSim.MaxLevel;
                Color col = Color.Lerp(ShallowColor, DeepColor, MathHelper.Clamp(DepthBelow(sim, c) / 4f, 0f, 1f));

                // Top face, unless water sits above (then this cell is full and the top is internal).
                if (sim.Level(c.X, c.Y + 1, c.Z) == 0)
                    Quad(new Vector3(cx - H, top, cz - H), new Vector3(cx + H, top, cz - H), new Vector3(cx + H, top, cz + H), new Vector3(cx - H, top, cz + H), Vector3.UnitY, col);

                // Sides: exposed from the neighbour's water height (or the floor) up to this cell's surface.
                Side(sim, c, 1, 0, floor, top, cx, cz, H, col);
                Side(sim, c, -1, 0, floor, top, cx, cz, H, col);
                Side(sim, c, 0, 1, floor, top, cx, cz, H, col);
                Side(sim, c, 0, -1, floor, top, cx, cz, H, col);
            }
        }

        static int DepthBelow(FluidSim sim, FluidCell c)
        {
            int d = 0;
            for (int y = c.Y - 1; y >= 0 && d < 4; y--) { if (sim.Level(c.X, y, c.Z) > 0) d++; else break; }
            return d;
        }

        void Side(FluidSim sim, FluidCell c, int dx, int dz, float floor, float top, float cx, float cz, float H, Color col)
        {
            int nx = c.X + dx, nz = c.Z + dz;
            if (nx < 0 || nz < 0 || sim.IsSolid(nx, c.Y, nz)) return;
            int nl = sim.Level(nx, c.Y, nz);
            if (nl >= c.Level) return;
            float from = floor + Voxel.SIZE * nl / FluidSim.MaxLevel;
            float ex = cx + dx * H, ez = cz + dz * H;
            Vector3 n = new Vector3(dx, 0, dz);
            if (dx != 0)
                Quad(new Vector3(ex, top, cz - H), new Vector3(ex, top, cz + H), new Vector3(ex, from, cz + H), new Vector3(ex, from, cz - H), n, col);
            else
                Quad(new Vector3(cx - H, top, ez), new Vector3(cx + H, top, ez), new Vector3(cx + H, from, ez), new Vector3(cx - H, from, ez), n, col);
        }

        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, Color col)
        {
            FluidBatch batch = _used > 0 ? _batches[_used - 1] : null;
            if (batch == null || batch.VertexCount + 4 > FluidBatch.MaxVertices)
            {
                if (_used == _batches.Count) _batches.Add(new FluidBatch());
                batch = _batches[_used++];
                batch.VertexCount = 0;
            }
            int v = batch.VertexCount, i = v / 4 * 6;
            batch.Vertices[v] = new VertexPositionNormalColor(a, n, col);
            batch.Vertices[v + 1] = new VertexPositionNormalColor(b, n, col);
            batch.Vertices[v + 2] = new VertexPositionNormalColor(c, n, col);
            batch.Vertices[v + 3] = new VertexPositionNormalColor(d, n, col);
            batch.Indices[i] = (short)v; batch.Indices[i + 1] = (short)(v + 1); batch.Indices[i + 2] = (short)(v + 2);
            batch.Indices[i + 3] = (short)(v + 2); batch.Indices[i + 4] = (short)(v + 3); batch.Indices[i + 5] = (short)v;
            batch.VertexCount += 4;
        }
    }
}
