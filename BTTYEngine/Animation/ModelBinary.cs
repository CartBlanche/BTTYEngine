using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BTTYEngine.Diagnostics;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// The baked model format, version 1 ("BTVM"): one rig with its voxel parts, joints and joint limits in a single compact, checked file that loads
    /// without parsing JSON or reading .vox files. The JSON rig (and the .vox models it points at) stay the human-edited source; this is what ships.
    /// <code>
    /// "BTVM"  u16 version(1)  u16 flags(0)
    /// string rigId                                  (u16 byte length, UTF-8)
    /// u16 partCount, then per part:
    ///   string name, u8 sizeX, u8 sizeY, u8 sizeZ, f32 pivot x3, f32 inset,
    ///   u8 paletteCount (0 to 255), paletteCount x (u8 r, g, b),
    ///   voxels as runs over x, then y, then z: repeated (u8 value, varint runLength), value 0 = empty, n = palette entry n
    /// u16 jointCount, then per joint:
    ///   string name, i16 parent (-1 for the root), f32 offset x3 (in world units), i16 part (-1 for none),
    ///   u8 hasLimits, then if 1: f32 min x3, f32 max x3 (radians, infinities allowed)
    /// u32 checksum (FNV-1a over every byte before it)
    /// </code>
    /// Reading never throws: any damage (a flipped byte, a cut-off file, a number out of range) becomes a coded diagnostic (ANM400 to ANM416) and no
    /// rig. Writing is deterministic: the same rig always gives the same bytes. Not in version 1: clips, modifiers, bindings (still JSON), pre-meshed
    /// parts (meshing at load is cheap) and sockets. Add fields behind a new version number.
    /// </summary>
    public static class ModelBinary
    {
        public const ushort Version = 1;
        const int MaxParts = 256, MaxJoints = 1024, MaxPartSize = 32;

        sealed class Bad : Exception { public readonly string Code; public Bad(string code, string message) : base(message) { Code = code; } }

        public static uint Checksum(byte[] bytes, int length)
        {
            uint h = 2166136261u;
            for (int i = 0; i < length; i++) { h ^= bytes[i]; h *= 16777619u; }
            return h;
        }

        // ---------------------------------------------------------------- write

        /// <summary>Bakes a rig. Returns null (with a diagnostic) if a part has more than 255 distinct colours.</summary>
        public static byte[] Write(Skeleton rig, out List<Diagnostic> diagnostics)
        {
            diagnostics = new List<Diagnostic>();
            using var ms = new MemoryStream(); using var w = new BinaryWriter(ms, Encoding.UTF8, true);
            w.Write(Encoding.ASCII.GetBytes("BTVM")); w.Write(Version); w.Write((ushort)0);
            Str(w, rig.Id);
            w.Write((ushort)rig.Parts.Count);
            foreach (var part in rig.Parts)
            {
                var palette = new List<Color>(); var index = new Dictionary<uint, int>();
                foreach (var v in part.ActiveVoxels())
                    if (!index.ContainsKey(v.color.PackedValue))
                    {
                        if (palette.Count >= 255) { diagnostics.Add(new Diagnostic(Severity.Error, "ANM410", $"Part '{part.Name}' has more than 255 distinct colours.", rig.Id)); return null; }
                        index[v.color.PackedValue] = palette.Count + 1; palette.Add(v.color);
                    }
                Str(w, part.Name); w.Write((byte)part.SizeX); w.Write((byte)part.SizeY); w.Write((byte)part.SizeZ);
                w.Write(part.Pivot.X); w.Write(part.Pivot.Y); w.Write(part.Pivot.Z); w.Write(part.Inset);
                w.Write((byte)palette.Count); foreach (var c in palette) { w.Write(c.R); w.Write(c.G); w.Write(c.B); }
                int run = 0, last = -1;
                void Flush() { if (run > 0) { w.Write((byte)last); Varint(w, run); run = 0; } }
                for (int z = 0; z < part.SizeZ; z++) for (int y = 0; y < part.SizeY; y++) for (int x = 0; x < part.SizeX; x++)
                {
                    var vx = part.Chunk.Voxels[x, y, z];
                    int val = vx.Active ? index[vx.Color.PackedValue] : 0;
                    if (val != last) { Flush(); last = val; }
                    run++;
                }
                Flush();
            }
            w.Write((ushort)rig.Joints.Count);
            foreach (var j in rig.Joints)
            {
                Str(w, j.Name); w.Write((short)j.Parent); w.Write(j.Offset.X); w.Write(j.Offset.Y); w.Write(j.Offset.Z); w.Write((short)j.Part);
                if (j.Limits == null) w.Write((byte)0);
                else { w.Write((byte)1); w.Write(j.Limits.Min.X); w.Write(j.Limits.Min.Y); w.Write(j.Limits.Min.Z); w.Write(j.Limits.Max.X); w.Write(j.Limits.Max.Y); w.Write(j.Limits.Max.Z); }
            }
            w.Flush();
            var body = ms.ToArray();
            var all = new byte[body.Length + 4];
            Array.Copy(body, all, body.Length);
            BitConverter.GetBytes(Checksum(body, body.Length)).CopyTo(all, body.Length);
            return all;
        }

        static void Str(BinaryWriter w, string s) { var u = Encoding.UTF8.GetBytes(s ?? ""); w.Write((ushort)u.Length); w.Write(u); }
        static void Varint(BinaryWriter w, int v) { uint u = (uint)v; while (u >= 0x80) { w.Write((byte)(u | 0x80)); u >>= 7; } w.Write((byte)u); }

        // ---------------------------------------------------------------- read

        sealed class R
        {
            readonly byte[] _b; readonly int _end; public int Pos;
            public R(byte[] b, int end) { _b = b; _end = end; }
            public int Left => _end - Pos;
            void Need(int n) { if (n < 0 || Pos + n > _end) throw new Bad("ANM402", "The file ends early."); }
            public byte U8() { Need(1); return _b[Pos++]; }
            public ushort U16() { Need(2); var v = BitConverter.ToUInt16(_b, Pos); Pos += 2; return v; }
            public short I16() { Need(2); var v = BitConverter.ToInt16(_b, Pos); Pos += 2; return v; }
            public float F32() { Need(4); var v = BitConverter.ToSingle(_b, Pos); Pos += 4; return v; }
            public string Str() { int n = U16(); Need(n); var s = Encoding.UTF8.GetString(_b, Pos, n); Pos += n; return s; }
            public int Varint()
            {
                uint v = 0; int shift = 0;
                for (int i = 0; i < 5; i++)
                {
                    byte b = U8(); v |= (uint)(b & 0x7F) << shift;
                    if ((b & 0x80) == 0) { if (v > int.MaxValue) throw new Bad("ANM407", "A run length is impossibly large."); return (int)v; }
                    shift += 7;
                }
                throw new Bad("ANM407", "A run length is malformed.");
            }
        }

        public static LoadResult<Skeleton> Read(byte[] bytes, string name = "", bool verifyChecksum = true)
        {
            var diags = new List<Diagnostic>();
            try { return new LoadResult<Skeleton>(Parse(bytes ?? Array.Empty<byte>(), verifyChecksum), diags); }
            catch (Bad e) { diags.Add(new Diagnostic(Severity.Error, e.Code, e.Message, name)); }
            return new LoadResult<Skeleton>(null, diags);
        }

        public static LoadResult<Skeleton> ReadFile(string path)
        {
            try { return Read(File.ReadAllBytes(path), path); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            { return new LoadResult<Skeleton>(null, new[] { new Diagnostic(Severity.Error, "ANM400", e.Message, path) }); }
        }

        static void Finite(float v, string what) { if (float.IsNaN(v) || float.IsInfinity(v)) throw new Bad("ANM411", $"{what} is not a finite number."); }

        static Skeleton Parse(byte[] b, bool verify)
        {
            if (b.Length < 4 + 2 + 2 + 2 + 2 + 2 + 4 || Encoding.ASCII.GetString(b, 0, 4) != "BTVM") throw new Bad("ANM400", "Not a baked model (bad magic).");
            int end = b.Length - 4;
            if (verify && BitConverter.ToUInt32(b, end) != Checksum(b, end)) throw new Bad("ANM403", "The checksum does not match: the file is damaged or was edited.");
            var r = new R(b, end) { Pos = 4 };
            int version = r.U16();
            if (version != Version) throw new Bad("ANM401", $"Unsupported model version {version} (this reader understands {Version}).");
            int flags = r.U16(); if (flags != 0) throw new Bad("ANM401", $"Unknown flags {flags}.");
            string id = r.Str(); if (id.Length == 0) throw new Bad("ANM412", "The rig has no id.");

            int partCount = r.U16(); if (partCount > MaxParts) throw new Bad("ANM404", $"More than {MaxParts} parts.");
            var parts = new List<VoxelPart>(); var partNames = new HashSet<string>(StringComparer.Ordinal);
            for (int p = 0; p < partCount; p++)
            {
                string pn = r.Str(); if (pn.Length == 0 || !partNames.Add(pn)) throw new Bad("ANM412", "A part has no name or a repeated one.");
                int sx = r.U8(), sy = r.U8(), sz = r.U8();
                if (sx < 1 || sy < 1 || sz < 1 || sx > MaxPartSize || sy > MaxPartSize || sz > MaxPartSize) throw new Bad("ANM405", $"Part '{pn}' size {sx} x {sy} x {sz} is outside 1 to {MaxPartSize}.");
                float px = r.F32(), py = r.F32(), pz = r.F32(), inset = r.F32();
                Finite(px, "A pivot"); Finite(py, "A pivot"); Finite(pz, "A pivot"); Finite(inset, "An inset");
                if (px < -0.5f || py < -0.5f || pz < -0.5f || px > sx - 0.5f || py > sy - 0.5f || pz > sz - 0.5f) throw new Bad("ANM406", $"The pivot of part '{pn}' lies outside it.");
                if (inset < 0f || inset > 0.2f) throw new Bad("ANM406", $"The inset of part '{pn}' must be between 0 and 0.2.");
                int pal = r.U8(); var palette = new Color[pal];
                for (int i = 0; i < pal; i++) palette[i] = new Color(r.U8(), r.U8(), r.U8());
                long total = (long)sx * sy * sz, got = 0; var voxels = new List<(int, int, int, Color)>();
                while (got < total)
                {
                    int val = r.U8(); int run = r.Varint();
                    if (run < 1 || got + run > total) throw new Bad("ANM407", $"The voxel runs of part '{pn}' do not add up to its size.");
                    if (val > pal) throw new Bad("ANM408", $"Part '{pn}' uses colour {val} but has only {pal}.");
                    if (val != 0) for (long k = got; k < got + run; k++) { int x = (int)(k % sx), y = (int)(k / sx % sy), z = (int)(k / ((long)sx * sy)); voxels.Add((x, y, z, palette[val - 1])); }
                    got += run;
                }
                parts.Add(VoxelPart.FromVoxels(pn, sx, sy, sz, voxels, new Vector3(px, py, pz), inset));
            }

            int jointCount = r.U16();
            if (jointCount < 1 || jointCount > MaxJoints) throw new Bad("ANM409", $"A rig needs 1 to {MaxJoints} joints.");
            var joints = new List<Joint>(); var jointNames = new HashSet<string>(StringComparer.Ordinal); var usedParts = new HashSet<int>();
            for (int j = 0; j < jointCount; j++)
            {
                string jn = r.Str(); if (jn.Length == 0 || !jointNames.Add(jn)) throw new Bad("ANM412", "A joint has no name or a repeated one.");
                int parent = r.I16();
                if (j == 0 ? parent != -1 : (parent < 0 || parent >= j)) throw new Bad("ANM413", $"Joint '{jn}' has a bad parent index (the root is first with -1; every other joint's parent comes before it).");
                float ox = r.F32(), oy = r.F32(), oz = r.F32(); Finite(ox, "A joint offset"); Finite(oy, "A joint offset"); Finite(oz, "A joint offset");
                int part = r.I16();
                if (part < -1 || part >= parts.Count) throw new Bad("ANM414", $"Joint '{jn}' refers to part {part}, which does not exist.");
                if (part >= 0 && !usedParts.Add(part)) throw new Bad("ANM414", $"Part {part} is used by more than one joint.");
                JointLimits limits = null; int has = r.U8();
                if (has > 1) throw new Bad("ANM415", "A joint's limits flag is neither 0 nor 1.");
                if (has == 1)
                {
                    var min = new Vector3(r.F32(), r.F32(), r.F32()); var max = new Vector3(r.F32(), r.F32(), r.F32());
                    if (float.IsNaN(min.X) || float.IsNaN(min.Y) || float.IsNaN(min.Z) || float.IsNaN(max.X) || float.IsNaN(max.Y) || float.IsNaN(max.Z)) throw new Bad("ANM411", $"A limit on joint '{jn}' is not a number.");
                    if (min.X > max.X || min.Y > max.Y || min.Z > max.Z) throw new Bad("ANM415", $"A limit on joint '{jn}' has its minimum above its maximum.");
                    limits = new JointLimits { Min = min, Max = max };
                }
                joints.Add(new Joint { Name = jn, Parent = parent, Offset = new Vector3(ox, oy, oz), Part = part, Limits = limits });
            }
            if (r.Left != 0) throw new Bad("ANM416", $"{r.Left} unexpected bytes follow the model.");
            return new Skeleton(id, joints, parts);
        }
    }
}
