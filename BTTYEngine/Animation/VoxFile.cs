using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BTTYEngine.Diagnostics;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>One model from a MagicaVoxel file: its name (from the scene graph, when it has one), size and coloured voxels, already turned to the engine's axes.</summary>
    public sealed class VoxModel
    {
        public string Name { get; init; }
        public int SizeX { get; init; }
        public int SizeY { get; init; }
        public int SizeZ { get; init; }
        /// <summary>x, y, z in the engine's axes (Y up, +Z forward) and the colour.</summary>
        public IReadOnlyList<(int x, int y, int z, Color color)> Voxels { get; init; }
    }

    /// <summary>
    /// Reads and writes the parts of the MagicaVoxel .vox format the engine uses: model sizes, voxels, the palette and the scene-graph names that
    /// say which model is which part. Everything else (materials, layers, cameras) is skipped. Bad files give coded diagnostics (ANM500 to ANM509),
    /// never an exception.
    /// <para>MagicaVoxel is Z-up. Models are turned into the engine's axes by (x, y, z) to (x, z, size.y - 1 - y), a rotation, not a mirror: MagicaVoxel's
    /// -Y becomes the engine's +Z (forward), which assumes characters are built facing MagicaVoxel's front. If a model arrives facing the wrong way,
    /// that is the one place to change.</para>
    /// </summary>
    public static class VoxFile
    {
        const int MaxModels = 4096, MaxModelSize = 256;

        sealed class FormatError : Exception { public readonly string Code; public FormatError(string code, string message) : base(message) { Code = code; } }

        public static LoadResult<IReadOnlyList<VoxModel>> Read(Stream stream, string name = "")
        {
            var diags = new List<Diagnostic>();
            try
            {
                var bytes = ReadAll(stream);
                var models = Parse(bytes, name, diags);
                bool failed = diags.Any(d => d.Severity == Severity.Error);
                return new LoadResult<IReadOnlyList<VoxModel>>(failed ? null : models, diags);
            }
            catch (FormatError e) { diags.Add(new Diagnostic(Severity.Error, e.Code, e.Message, name)); }
            catch (Exception e) when (e is IOException || e is EndOfStreamException) { diags.Add(new Diagnostic(Severity.Error, "ANM502", "The file ended early: " + e.Message, name)); }
            return new LoadResult<IReadOnlyList<VoxModel>>(null, diags);
        }

        public static LoadResult<IReadOnlyList<VoxModel>> ReadFile(string path)
        {
            try { using var fs = File.OpenRead(path); return Read(fs, path); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            { return new LoadResult<IReadOnlyList<VoxModel>>(null, new[] { new Diagnostic(Severity.Error, "ANM500", e.Message, path) }); }
        }

        static byte[] ReadAll(Stream s) { using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); }

        // A bounds-checked reader: any read past the end is a coded format error, not a crash.
        sealed class R
        {
            readonly byte[] _b; public int Pos;
            public R(byte[] b, int pos = 0) { _b = b; Pos = pos; }
            public int Length => _b.Length;
            void Need(int n) { if (n < 0 || Pos < 0 || Pos + n > _b.Length) throw new FormatError("ANM502", "The file ended early or a chunk size is wrong."); }
            public int Int() { Need(4); int v = BitConverter.ToInt32(_b, Pos); Pos += 4; return v; }
            public byte Byte() { Need(1); return _b[Pos++]; }
            public string Tag() { Need(4); var s = Encoding.ASCII.GetString(_b, Pos, 4); Pos += 4; return s; }
            public string Str() { int n = Int(); if (n < 0 || n > 4096) throw new FormatError("ANM502", "A string has an impossible length."); Need(n); var s = Encoding.UTF8.GetString(_b, Pos, n); Pos += n; return s; }
            public Dictionary<string, string> Dict()
            {
                int n = Int(); if (n < 0 || n > 1024) throw new FormatError("ANM502", "A dictionary has an impossible size.");
                var d = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int i = 0; i < n; i++) { var k = Str(); d[k] = Str(); }
                return d;
            }
        }

        sealed class Node { public int Id; public string Kind; public string Name; public int Child = -1; public List<int> Children = new List<int>(); public List<int> Models = new List<int>(); }

        static IReadOnlyList<VoxModel> Parse(byte[] bytes, string name, List<Diagnostic> diags)
        {
            var r = new R(bytes);
            if (bytes.Length < 20 || r.Tag() != "VOX ") throw new FormatError("ANM500", "Not a MagicaVoxel .vox file (bad magic).");
            int version = r.Int();
            if (version < 150 || version > 300) throw new FormatError("ANM501", $"Unsupported .vox version {version} (expected 150 or 200).");
            if (r.Tag() != "MAIN") throw new FormatError("ANM502", "Missing MAIN chunk.");
            int mainContent = r.Int(), mainChildren = r.Int();
            r.Pos += mainContent;
            int end = Math.Min(bytes.Length, r.Pos + mainChildren);
            if (r.Pos + mainChildren > bytes.Length) diags.Add(new Diagnostic(Severity.Warning, "ANM507", "The MAIN chunk claims more data than the file has; reading what is there.", name));

            var sizes = new List<(int x, int y, int z)>(); var voxels = new List<List<(int x, int y, int z, int i)>>();
            Color[] palette = null; var nodes = new Dictionary<int, Node>();
            while (r.Pos + 12 <= end)
            {
                string id = r.Tag(); int content = r.Int(), kids = r.Int();
                if (content < 0 || kids < 0 || r.Pos + content > bytes.Length) throw new FormatError("ANM502", $"Chunk {id} has a wrong size.");
                int next = r.Pos + content + kids;
                switch (id)
                {
                    case "SIZE":
                    {
                        int x = r.Int(), y = r.Int(), z = r.Int();
                        if (x < 1 || y < 1 || z < 1 || x > MaxModelSize || y > MaxModelSize || z > MaxModelSize) throw new FormatError("ANM503", $"Model size {x} x {y} x {z} is outside 1 to {MaxModelSize}.");
                        if (sizes.Count >= MaxModels) throw new FormatError("ANM506", $"More than {MaxModels} models.");
                        sizes.Add((x, y, z)); break;
                    }
                    case "XYZI":
                    {
                        if (voxels.Count >= sizes.Count) throw new FormatError("ANM502", "XYZI without a SIZE before it.");
                        int n = r.Int(); if (n < 0 || n > (content - 4) / 4) throw new FormatError("ANM502", "XYZI voxel count does not fit its chunk.");
                        var list = new List<(int, int, int, int)>(n); var sz = sizes[voxels.Count];
                        for (int i = 0; i < n; i++)
                        {
                            int x = r.Byte(), y = r.Byte(), z = r.Byte(), c = r.Byte();
                            if (x >= sz.x || y >= sz.y || z >= sz.z) throw new FormatError("ANM504", $"A voxel at {x}, {y}, {z} lies outside its {sz.x} x {sz.y} x {sz.z} model.");
                            if (c == 0) throw new FormatError("ANM505", "A voxel uses colour index 0, which means empty.");
                            list.Add((x, y, z, c));
                        }
                        voxels.Add(list); break;
                    }
                    case "RGBA":
                    {
                        palette = new Color[256];
                        for (int i = 0; i < 256; i++) { int rr = r.Byte(), g = r.Byte(), b = r.Byte(); r.Byte(); palette[i] = new Color(rr, g, b); }
                        break;
                    }
                    case "nTRN": { var n = new Node { Kind = "T", Id = r.Int() }; var d = r.Dict(); n.Name = d.TryGetValue("_name", out var nm) ? nm : null; n.Child = r.Int(); nodes[n.Id] = n; break; }
                    case "nGRP": { var n = new Node { Kind = "G", Id = r.Int() }; var d = r.Dict(); n.Name = d.TryGetValue("_name", out var nm) ? nm : null; int c = r.Int(); if (c < 0 || c > MaxModels) throw new FormatError("ANM502", "A group has an impossible child count."); for (int i = 0; i < c; i++) n.Children.Add(r.Int()); nodes[n.Id] = n; break; }
                    case "nSHP": { var n = new Node { Kind = "S", Id = r.Int() }; r.Dict(); int c = r.Int(); if (c < 0 || c > MaxModels) throw new FormatError("ANM502", "A shape has an impossible model count."); for (int i = 0; i < c; i++) { n.Models.Add(r.Int()); r.Dict(); } nodes[n.Id] = n; break; }
                }
                r.Pos = next;
            }
            if (sizes.Count == 0 || voxels.Count != sizes.Count) throw new FormatError("ANM508", "The file holds no models (or a SIZE has no voxels).");
            if (palette == null)
            {
                diags.Add(new Diagnostic(Severity.Warning, "ANM509", "The file has no RGBA palette; using a grey ramp.", name));
                palette = Enumerable.Range(0, 256).Select(i => new Color(i, i, i)).ToArray();
            }

            // Names: a transform node whose child is a shape (directly) names that shape's models.
            var modelNames = new Dictionary<int, string>();
            foreach (var t in nodes.Values.Where(n => n.Kind == "T" && n.Name != null))
                if (nodes.TryGetValue(t.Child, out var shape) && shape.Kind == "S")
                    foreach (int m in shape.Models) modelNames.TryAdd(m, t.Name);

            var result = new List<VoxModel>();
            for (int m = 0; m < sizes.Count; m++)
            {
                var sz = sizes[m];
                // MagicaVoxel colour index i uses palette entry i - 1.
                var list = voxels[m].Select(v => (v.x, v.z, sz.y - 1 - v.y, palette[v.i - 1])).ToList();
                result.Add(new VoxModel { Name = modelNames.TryGetValue(m, out var nm) ? nm : $"model{m}", SizeX = sz.x, SizeY = sz.z, SizeZ = sz.y, Voxels = list });
            }
            return result;
        }

        /// <summary>
        /// Writes models as a .vox file with a scene graph that carries their names, so MagicaVoxel (and <see cref="Read"/>) keep telling them apart.
        /// Colours are quantised into one shared 255-colour palette (the nearest entry; the first 255 distinct colours are kept, more are an error).
        /// </summary>
        public static byte[] Write(IReadOnlyList<VoxModel> models, out List<Diagnostic> diagnostics)
        {
            diagnostics = new List<Diagnostic>();
            var palette = new List<Color>(); var index = new Dictionary<uint, int>();
            foreach (var m in models) foreach (var v in m.Voxels)
                if (!index.ContainsKey(v.color.PackedValue))
                {
                    if (palette.Count >= 255) { diagnostics.Add(new Diagnostic(Severity.Error, "ANM510", "More than 255 distinct colours: a .vox palette cannot hold them.", "")); return null; }
                    index[v.color.PackedValue] = palette.Count + 1; palette.Add(v.color);
                }
            using var ms = new MemoryStream(); using var w = new BinaryWriter(ms, Encoding.UTF8, true);
            var body = new MemoryStream(); using (var b = new BinaryWriter(body, Encoding.UTF8, true))
            {
                void Chunk(string id, Action<BinaryWriter> fill)
                {
                    var c = new MemoryStream(); using (var cw = new BinaryWriter(c, Encoding.UTF8, true)) fill(cw);
                    b.Write(Encoding.ASCII.GetBytes(id)); b.Write((int)c.Length); b.Write(0); b.Write(c.ToArray());
                }
                void Str(BinaryWriter cw, string s) { var u = Encoding.UTF8.GetBytes(s); cw.Write(u.Length); cw.Write(u); }
                void Dict(BinaryWriter cw, params (string, string)[] kv) { cw.Write(kv.Length); foreach (var (k, v) in kv) { Str(cw, k); Str(cw, v); } }
                foreach (var m in models)
                {
                    Chunk("SIZE", cw => { cw.Write(m.SizeX); cw.Write(m.SizeZ); cw.Write(m.SizeY); });       // engine (x, y up, z fwd) back to vox (x, y, z up)
                    Chunk("XYZI", cw =>
                    {
                        cw.Write(m.Voxels.Count);
                        foreach (var v in m.Voxels) { cw.Write((byte)v.x); cw.Write((byte)(m.SizeZ - 1 - v.z)); cw.Write((byte)v.y); cw.Write((byte)index[v.color.PackedValue]); }
                    });
                }
                // Scene graph: node 0 = root transform, 1 = group, then per model a named transform and its shape.
                Chunk("nTRN", cw => { cw.Write(0); Dict(cw); cw.Write(1); cw.Write(-1); cw.Write(-1); cw.Write(1); Dict(cw); });
                Chunk("nGRP", cw => { cw.Write(1); Dict(cw); cw.Write(models.Count); for (int i = 0; i < models.Count; i++) cw.Write(2 + i * 2); });
                for (int i = 0; i < models.Count; i++)
                {
                    int tid = 2 + i * 2, sid = tid + 1; string nm = models[i].Name ?? $"model{i}"; int mi = i;
                    Chunk("nTRN", cw => { cw.Write(tid); Dict(cw, ("_name", nm)); cw.Write(sid); cw.Write(-1); cw.Write(-1); cw.Write(1); Dict(cw); });
                    Chunk("nSHP", cw => { cw.Write(sid); Dict(cw); cw.Write(1); cw.Write(mi); Dict(cw); });
                }
                Chunk("RGBA", cw => { for (int i = 0; i < 256; i++) { var c = i < palette.Count ? palette[i] : Color.Black; cw.Write(c.R); cw.Write(c.G); cw.Write(c.B); cw.Write((byte)255); } });
            }
            w.Write(Encoding.ASCII.GetBytes("VOX ")); w.Write(150);
            w.Write(Encoding.ASCII.GetBytes("MAIN")); w.Write(0); w.Write((int)body.Length); w.Write(body.ToArray());
            return ms.ToArray();
        }
    }
}
