using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BTTYEngine.Diagnostics;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Loads rig definitions from JSON and builds <see cref="Skeleton"/>s. Same contract as the other loaders: bad data becomes coded diagnostics
    /// (ANM001 to ANM030), never an exception and never a half-built rig.
    /// </summary>
    public sealed class RigDb
    {
        readonly Dictionary<string, Skeleton> _rigs;
        public IReadOnlyCollection<Skeleton> Rigs => _rigs.Values;
        RigDb(Dictionary<string, Skeleton> rigs) { _rigs = rigs; }

        public bool TryRig(string id, out Skeleton skeleton) => _rigs.TryGetValue(id ?? "", out skeleton);

        public static LoadResult<RigDb> Load(params (string name, Stream stream)[] sources) => Load(null, sources);

        /// <param name="openRelative">Opens a file a rig refers to (a .vox model) given the rig file's name and the relative path, or returns null when it cannot.
        /// Without it, a part that names a .vox file is an error (ANM033).</param>
        public static LoadResult<RigDb> Load(Func<string, string, Stream> openRelative, params (string name, Stream stream)[] sources)
        {
            var diags = new List<Diagnostic>();
            var rigs = new Dictionary<string, Skeleton>(StringComparer.Ordinal);
            foreach (var (name, stream) in sources)
            {
                RigFile file;
                try { file = JsonSerializer.Deserialize(stream, RigJsonContext.Default.RigFile); }
                catch (JsonException ex) { diags.Add(new Diagnostic(Severity.Error, "ANM001", "Invalid JSON: " + ex.Message, $"{name} line {ex.LineNumber + 1}")); continue; }
                if (file?.Rigs == null) { diags.Add(new Diagnostic(Severity.Error, "ANM001", "File has no rigs.", name)); continue; }
                foreach (var r in file.Rigs)
                {
                    var s = Build(r, name, diags, openRelative);
                    if (s != null && !rigs.TryAdd(s.Id, s)) diags.Add(new Diagnostic(Severity.Error, "ANM003", $"Duplicate rig id '{s.Id}'.", name));
                }
            }
            bool failed = diags.Any(d => d.Severity == Severity.Error);
            return new LoadResult<RigDb>(failed ? null : new RigDb(rigs), diags);
        }

        public static LoadResult<RigDb> LoadFromFiles(params string[] paths)
        {
            var streams = new List<(string, Stream)>(); var diags = new List<Diagnostic>();
            try
            {
                foreach (var p in paths)
                    try { streams.Add((p, File.OpenRead(p))); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { diags.Add(new Diagnostic(Severity.Error, "ANM000", ex.Message, p)); }
                var r = Load((rigFile, rel) =>
                {
                    try { return File.OpenRead(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rigFile)) ?? "", rel)); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) { return null; }
                }, streams.ToArray());
                diags.AddRange(r.Diagnostics);
                return new LoadResult<RigDb>(diags.Any(d => d.Severity == Severity.Error) ? null : r.Value, diags);
            }
            finally { foreach (var (_, s) in streams) s.Dispose(); }
        }

        static bool ParseColor(string text, out Color color)
        {
            color = Color.White;
            if (text == null || text.Length != 7 || text[0] != '#' ||
                !uint.TryParse(text.AsSpan(1), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint rgb)) return false;
            color = new Color((int)(rgb >> 16 & 0xFF), (int)(rgb >> 8 & 0xFF), (int)(rgb & 0xFF));
            return true;
        }

        static Skeleton Build(RigEntry r, string src, List<Diagnostic> diags, Func<string, string, Stream> openRelative)
        {
            var voxCache = new Dictionary<string, IReadOnlyList<VoxModel>>(StringComparer.Ordinal);
            if (r == null || string.IsNullOrWhiteSpace(r.Id)) { diags.Add(new Diagnostic(Severity.Error, "ANM002", "A rig has no id.", src)); return null; }
            string where = $"{src}: rig '{r.Id}'";
            int errors0 = diags.Count(d => d.Severity == Severity.Error);

            var parts = new List<VoxelPart>(); var partIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var p in r.Parts ?? new List<PartEntry>())
            {
                if (p == null || string.IsNullOrWhiteSpace(p.Name)) { diags.Add(new Diagnostic(Severity.Error, "ANM010", "A part has no name.", where)); continue; }
                string pw = $"{where}, part '{p.Name}'";
                if (partIndex.ContainsKey(p.Name)) { diags.Add(new Diagnostic(Severity.Error, "ANM011", "Duplicate part name.", pw)); continue; }
                VoxModel voxModel = null;
                if (p.Vox != null)
                {
                    if (p.Size != null || p.Color != null || (p.Marks != null && p.Marks.Count > 0)) { diags.Add(new Diagnostic(Severity.Error, "ANM035", "A part takes either a 'vox' model or size, color and marks, not both.", pw)); continue; }
                    voxModel = LoadVoxModel(p.Vox, src, pw, diags, openRelative, voxCache);
                    if (voxModel == null) continue;
                }
                else
                {
                    if (p.Size == null || p.Size.Length != 3 || p.Size.Any(v => v < 1 || v > 32)) { diags.Add(new Diagnostic(Severity.Error, "ANM012", "size must be [x, y, z], each 1 to 32 voxels.", pw)); continue; }
                    if (!ParseColor(p.Color, out _)) { diags.Add(new Diagnostic(Severity.Error, "ANM013", $"color '{p.Color}' must look like #RRGGBB.", pw)); continue; }
                }
                int[] size = voxModel != null ? new[] { voxModel.SizeX, voxModel.SizeY, voxModel.SizeZ } : p.Size;
                var pivot = new Vector3(size[0] - 1, 0, size[2] - 1) / 2f;   // default: centre of the bottom face
                if (p.Pivot != null)
                {
                    if (p.Pivot.Length != 3) { diags.Add(new Diagnostic(Severity.Error, "ANM014", "pivot must be [x, y, z].", pw)); continue; }
                    pivot = new Vector3(p.Pivot[0], p.Pivot[1], p.Pivot[2]);
                    if (pivot.X < -0.5f || pivot.Y < -0.5f || pivot.Z < -0.5f || pivot.X > size[0] - 0.5f || pivot.Y > size[1] - 0.5f || pivot.Z > size[2] - 0.5f)
                    { diags.Add(new Diagnostic(Severity.Error, "ANM015", "pivot lies outside the part.", pw)); continue; }
                }
                var marks = new List<(int, int, int, Color)>();
                bool marksOk = true;
                foreach (var m in p.Marks ?? new List<MarkEntry>())
                {
                    if (m?.At == null || m.At.Length != 3 || m.At[0] < 0 || m.At[1] < 0 || m.At[2] < 0 || m.At[0] >= size[0] || m.At[1] >= size[1] || m.At[2] >= size[2] || !ParseColor(m.Color, out var mc))
                    { diags.Add(new Diagnostic(Severity.Error, "ANM016", "A mark needs 'at' inside the part and a #RRGGBB color.", pw)); marksOk = false; continue; }
                    marks.Add((m.At[0], m.At[1], m.At[2], mc));
                }
                if (!marksOk) continue;
                if (p.Inset < 0f || p.Inset > 0.2f || float.IsNaN(p.Inset)) { diags.Add(new Diagnostic(Severity.Error, "ANM017", "inset must be between 0 and 0.2.", pw)); continue; }
                partIndex[p.Name] = parts.Count;
                if (voxModel != null) parts.Add(VoxelPart.FromVoxels(p.Name, voxModel.SizeX, voxModel.SizeY, voxModel.SizeZ, voxModel.Voxels, pivot, p.Inset));
                else { ParseColor(p.Color, out var color); parts.Add(VoxelPart.Box(p.Name, p.Size[0], p.Size[1], p.Size[2], color, pivot, marks, p.Inset)); }
            }

            var joints = new List<Joint>(); var jointIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var j in r.Joints ?? new List<JointEntry>())
            {
                if (j == null || string.IsNullOrWhiteSpace(j.Name)) { diags.Add(new Diagnostic(Severity.Error, "ANM020", "A joint has no name.", where)); continue; }
                string jw = $"{where}, joint '{j.Name}'";
                if (jointIndex.ContainsKey(j.Name)) { diags.Add(new Diagnostic(Severity.Error, "ANM021", "Duplicate joint name.", jw)); continue; }
                int parent = -1;
                if (!string.IsNullOrEmpty(j.Parent))
                {
                    if (!jointIndex.TryGetValue(j.Parent, out parent)) { diags.Add(new Diagnostic(Severity.Error, "ANM022", $"parent '{j.Parent}' is not defined before this joint (parents must come first, which also rules out cycles).", jw)); continue; }
                }
                else if (joints.Count > 0) { diags.Add(new Diagnostic(Severity.Error, "ANM023", "Only the first joint may be the root; every other joint needs a parent.", jw)); continue; }
                if (j.Offset == null || j.Offset.Length != 3) { diags.Add(new Diagnostic(Severity.Error, "ANM024", "offset must be [x, y, z].", jw)); continue; }
                int part = -1;
                if (!string.IsNullOrEmpty(j.Part))
                {
                    if (!partIndex.TryGetValue(j.Part, out part)) { diags.Add(new Diagnostic(Severity.Error, "ANM025", $"part '{j.Part}' is not defined.", jw)); continue; }
                    if (!used.Add(j.Part)) { diags.Add(new Diagnostic(Severity.Error, "ANM026", $"part '{j.Part}' is already used by another joint.", jw)); continue; }
                }
                JointLimits limits = null;
                if (j.Limits != null)
                {
                    var min = new Vector3(float.NegativeInfinity); var max = new Vector3(float.PositiveInfinity); bool bad = false;
                    void Axis(float[] a, string axis, int idx)
                    {
                        if (a == null) return;
                        if (a.Length != 2 || a[0] > a[1] || a[0] < -180f || a[1] > 180f) { diags.Add(new Diagnostic(Severity.Error, "ANM031", $"limit {axis} must be [min, max] in degrees within -180 to 180, min not above max.", jw)); bad = true; return; }
                        float lo = MathHelper.ToRadians(a[0]), hi = MathHelper.ToRadians(a[1]);
                        if (idx == 0) { min.X = lo; max.X = hi; } else if (idx == 1) { min.Y = lo; max.Y = hi; } else { min.Z = lo; max.Z = hi; }
                    }
                    Axis(j.Limits.X, "x", 0); Axis(j.Limits.Y, "y", 1); Axis(j.Limits.Z, "z", 2);
                    if (bad) continue;
                    // The middle axis (Y, twist) is held to -90 to 90 degrees by the angle form itself; asking for more cannot be honoured.
                    if (min.Y < -MathHelper.PiOver2 - 1e-4f && !float.IsInfinity(min.Y) || max.Y > MathHelper.PiOver2 + 1e-4f && !float.IsInfinity(max.Y))
                    { diags.Add(new Diagnostic(Severity.Error, "ANM032", "limit y (twist) cannot go beyond -90 to 90 degrees: past that the angles fold over. Limit it more tightly or leave it free.", jw)); continue; }
                    limits = new JointLimits { Min = min, Max = max };
                }
                jointIndex[j.Name] = joints.Count;
                joints.Add(new Joint { Name = j.Name, Parent = parent, Offset = new Vector3(j.Offset[0], j.Offset[1], j.Offset[2]) * Voxel.SIZE, Part = part, Limits = limits });
            }
            if (joints.Count == 0) diags.Add(new Diagnostic(Severity.Error, "ANM027", "A rig needs at least one joint.", where));
            foreach (var p in parts) if (!used.Contains(p.Name)) diags.Add(new Diagnostic(Severity.Warning, "ANM030", $"part '{p.Name}' is not used by any joint.", where));

            if (diags.Count(d => d.Severity == Severity.Error) > errors0) return null;
            return new Skeleton(r.Id, joints, parts);
        }

        // Finds the named model in a .vox file the rig points at (each file is read once per rig).
        static VoxModel LoadVoxModel(VoxRefEntry v, string src, string pw, List<Diagnostic> diags, Func<string, string, Stream> openRelative, Dictionary<string, IReadOnlyList<VoxModel>> cache)
        {
            if (v.File == null || v.Model == null || v.File.Length == 0 || v.Model.Length == 0) { diags.Add(new Diagnostic(Severity.Error, "ANM033", "'vox' needs a file and a model name.", pw)); return null; }
            if (!cache.TryGetValue(v.File, out var models))
            {
                Stream stream = openRelative?.Invoke(src, v.File);
                if (stream == null) { diags.Add(new Diagnostic(Severity.Error, "ANM033", $"Cannot open the .vox file '{v.File}'.", pw)); return null; }
                using (stream)
                {
                    var read = VoxFile.Read(stream, v.File);
                    foreach (var d in read.Diagnostics) diags.Add(new Diagnostic(d.Severity, d.Severity == Severity.Error ? "ANM033" : d.Code, d.Message, pw));
                    if (!read.Ok) return null;
                    models = read.Value;
                }
                cache[v.File] = models;
            }
            var found = models.FirstOrDefault(m => string.Equals(m.Name, v.Model, StringComparison.Ordinal));
            if (found == null) { diags.Add(new Diagnostic(Severity.Error, "ANM034", $"No model named '{v.Model}' in '{v.File}' (it has: {string.Join(", ", models.Select(m => m.Name))}).", pw)); return null; }
            if (found.SizeX > 32 || found.SizeY > 32 || found.SizeZ > 32) { diags.Add(new Diagnostic(Severity.Error, "ANM036", $"Model '{v.Model}' is {found.SizeX} x {found.SizeY} x {found.SizeZ}; a part is at most 32 per side.", pw)); return null; }
            return found;
        }
    }
}
