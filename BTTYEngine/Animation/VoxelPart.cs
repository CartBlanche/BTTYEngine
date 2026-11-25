using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// One rigid piece of a character: a small voxel model with a pivot, the point it turns about. The mesh is the engine's normal voxel mesh
    /// (<see cref="AnimChunk"/>), which is centred on its own volume; <see cref="PivotInMesh"/> says where the pivot sits in that centred mesh,
    /// so a renderer can move the pivot to the joint before rotating.
    /// </summary>
    public sealed class VoxelPart
    {
        public string Name { get; }
        public AnimChunk Chunk { get; }
        /// <summary>The pivot in voxel cell coordinates.</summary>
        public Vector3 Pivot { get; }
        public int SizeX => Chunk.X_SIZE;
        public int SizeY => Chunk.Y_SIZE;
        public int SizeZ => Chunk.Z_SIZE;

        public VertexPositionNormalColor[] Vertices => Chunk.VertexArray;
        public short[] Indices => Chunk.IndexArray;
        public int VertexCount => Chunk.VertexArray.Length;
        public int QuadCount => Chunk.VertexArray.Length / 4;

        /// <summary>The pivot in the mesh's own space (world units, relative to the centre of the part's volume).</summary>
        public Vector3 PivotInMesh
        {
            get
            {
                var centre = new Vector3(SizeX, SizeY, SizeZ) * Voxel.SIZE / 2f - Vector3.One * Voxel.HALF_SIZE;
                return Pivot * Voxel.SIZE - centre;
            }
        }

        public VoxelPart(string name, AnimChunk chunk, Vector3 pivot) { Name = name; Chunk = chunk; Pivot = pivot; }

        /// <summary>
        /// Builds a solid box of voxels with a gentle two-tone shading (so turning is visible) and optional marked voxels, and meshes it.
        /// No graphics device is needed.
        /// </summary>
        /// <param name="inset">Shrinks the part sideways (X and Z) about its pivot axis by this fraction, for example 0.04. A part that tucks into the part above it
        /// (an elbow or knee overlap) would otherwise share coplanar faces with it and flicker while it moves; slightly thinner, its overlapping
        /// section sits inside the parent and the limb loses only a few percent of its width.</param>
        public static VoxelPart Box(string name, int sx, int sy, int sz, Color colour, Vector3 pivot, IEnumerable<(int x, int y, int z, Color color)> marks = null, float inset = 0f)
        {
            var chunk = new AnimChunk(sx, sy, sz, false);
            for (int x = 0; x < sx; x++) for (int y = 0; y < sy; y++) for (int z = 0; z < sz; z++)
            {
                // Alternate the shade a little by cell so edges and rotation read clearly, without hiding the base colour.
                float k = ((x + y + z) & 1) == 0 ? 1f : 0.93f;
                chunk.SetVoxel(x, y, z, true, new Color((int)(colour.R * k), (int)(colour.G * k), (int)(colour.B * k)));
            }
            if (marks != null) foreach (var m in marks) chunk.SetVoxel(m.x, m.y, m.z, true, m.color);
            chunk.UpdateMesh();
            var part = new VoxelPart(name, chunk, pivot);
            if (inset > 0f)
            {
                var c = part.PivotInMesh; float k = 1f - inset;
                var v = chunk.VertexArray;
                for (int i = 0; i < v.Length; i++)
                {
                    var pos = v[i].position;
                    pos.X = c.X + (pos.X - c.X) * k; pos.Z = c.Z + (pos.Z - c.Z) * k;
                    v[i].position = pos;
                }
            }
            return part;
        }
    }
}
