using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>One draw call's worth of posed character geometry (16-bit indices, so at most 16000 vertices).</summary>
    public sealed class RigBatch
    {
        public const int MaxVertices = 16000;
        public readonly VertexPositionNormalColor[] Vertices = new VertexPositionNormalColor[MaxVertices];
        public readonly short[] Indices = new short[MaxVertices / 4 * 6];
        public int VertexCount;
        public int QuadCount => VertexCount / 4;
    }

    /// <summary>
    /// Poses any number of characters into a few shared vertex arrays on the CPU: every part's vertices are moved by its world matrix and
    /// appended, so a whole crowd costs a handful of draw calls instead of one per part. Reuses its buffers; no GPU needed.
    /// The alternative is one draw per part with the part's matrix as the effect's world matrix (cheaper to write, many more draw calls).
    /// </summary>
    public sealed class RigBatcher
    {
        readonly List<RigBatch> _batches = new List<RigBatch>();
        int _used;

        public IReadOnlyList<RigBatch> Batches => _batches;
        public int BatchCount => _used;
        public int VertexCount { get { int n = 0; for (int i = 0; i < _used; i++) n += _batches[i].VertexCount; return n; } }

        public void Begin()
        {
            _used = 0;
            foreach (var b in _batches) b.VertexCount = 0;
        }

        /// <summary>Adds one posed character. <paramref name="partWorld"/> comes from <see cref="Skeleton.Evaluate"/>.</summary>
        public void Add(Skeleton skeleton, Matrix[] partWorld)
        {
            for (int p = 0; p < skeleton.Parts.Count; p++)
            {
                var part = skeleton.Parts[p];
                var src = part.Vertices; var idx = part.Indices;
                var m = partWorld[p];
                RigBatch batch = Current(src.Length);
                int baseV = batch.VertexCount, baseI = baseV / 4 * 6;
                for (int v = 0; v < src.Length; v++)
                {
                    var n = Vector3.Normalize(Vector3.TransformNormal(src[v].normal, m));
                    batch.Vertices[baseV + v] = new VertexPositionNormalColor(Vector3.Transform(src[v].position, m), n, src[v].color);
                }
                for (int i = 0; i < idx.Length; i++) batch.Indices[baseI + i] = (short)(idx[i] + baseV);
                batch.VertexCount += src.Length;
            }
        }

        /// <summary>Adds a single part (a held weapon, a hat) with its own world matrix.</summary>
        public void AddPart(VoxelPart part, in Matrix world)
        {
            var src = part.Vertices; var idx = part.Indices;
            RigBatch batch = Current(src.Length);
            int baseV = batch.VertexCount, baseI = baseV / 4 * 6;
            for (int v = 0; v < src.Length; v++)
            {
                var n = Vector3.Normalize(Vector3.TransformNormal(src[v].normal, world));
                batch.Vertices[baseV + v] = new VertexPositionNormalColor(Vector3.Transform(src[v].position, world), n, src[v].color);
            }
            for (int i = 0; i < idx.Length; i++) batch.Indices[baseI + i] = (short)(idx[i] + baseV);
            batch.VertexCount += src.Length;
        }

        RigBatch Current(int need)
        {
            if (_used > 0 && _batches[_used - 1].VertexCount + need <= RigBatch.MaxVertices) return _batches[_used - 1];
            if (_used == _batches.Count) _batches.Add(new RigBatch());
            var b = _batches[_used++]; b.VertexCount = 0;
            return b;
        }
    }
}
