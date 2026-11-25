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
    /// Loads modifier presets (shiver, drunk, zombie, palsy and any you add) from JSON and binds them to a <see cref="Skeleton"/>. Bad data becomes
    /// coded diagnostics (ANM200 and up), never an exception or a half-built preset.
    /// </summary>
    public sealed class ModifierDb
    {
        readonly Dictionary<string, TremorProfile> _profiles;
        readonly List<TremorProfile> _ordered;
        /// <summary>Every preset, in the order the files define them.</summary>
        public IReadOnlyList<TremorProfile> Profiles => _ordered;
        ModifierDb(Dictionary<string, TremorProfile> p, List<TremorProfile> ordered) { _profiles = p; _ordered = ordered; }
        public bool TryProfile(string id, out TremorProfile profile) => _profiles.TryGetValue(id ?? "", out profile);

        /// <summary>Makes a running modifier from a preset, ready to drop into an additive <see cref="AnimLayer"/>.</summary>
        public TremorModifier Create(Skeleton rig, string id) =>
            TryProfile(id, out var p) ? new TremorModifier(rig, p) : throw new ArgumentException($"No modifier preset '{id}'");

        public static LoadResult<ModifierDb> Load(Skeleton rig, params (string name, Stream stream)[] sources)
        {
            var diags = new List<Diagnostic>(); var profiles = new Dictionary<string, TremorProfile>(StringComparer.Ordinal); var ordered = new List<TremorProfile>();
            foreach (var (name, stream) in sources)
            {
                ModifierFile file;
                try { file = JsonSerializer.Deserialize(stream, ModifierJsonContext.Default.ModifierFile); }
                catch (JsonException ex) { diags.Add(new Diagnostic(Severity.Error, "ANM200", "Invalid JSON: " + ex.Message, $"{name} line {ex.LineNumber + 1}")); continue; }
                if (file?.Modifiers == null) { diags.Add(new Diagnostic(Severity.Error, "ANM200", "File has no modifiers.", name)); continue; }
                foreach (var m in file.Modifiers)
                {
                    var p = Build(rig, m, name, diags);
                    if (p == null) continue;
                    if (profiles.TryAdd(p.Id, p)) ordered.Add(p); else diags.Add(new Diagnostic(Severity.Error, "ANM202", $"Duplicate modifier id '{p.Id}'.", name));
                }
            }
            return new LoadResult<ModifierDb>(diags.Any(d => d.Severity == Severity.Error) ? null : new ModifierDb(profiles, ordered), diags);
        }

        public static LoadResult<ModifierDb> LoadFromFiles(Skeleton rig, params string[] paths)
        {
            var streams = new List<(string, Stream)>(); var diags = new List<Diagnostic>();
            try
            {
                foreach (var p in paths)
                    try { streams.Add((p, File.OpenRead(p))); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { diags.Add(new Diagnostic(Severity.Error, "ANM199", ex.Message, p)); }
                var r = Load(rig, streams.ToArray());
                diags.AddRange(r.Diagnostics);
                return new LoadResult<ModifierDb>(diags.Any(d => d.Severity == Severity.Error) ? null : r.Value, diags);
            }
            finally { foreach (var (_, s) in streams) s.Dispose(); }
        }

        static TremorProfile Build(Skeleton rig, ModifierEntry m, string src, List<Diagnostic> diags)
        {
            if (m == null || string.IsNullOrWhiteSpace(m.Id)) { diags.Add(new Diagnostic(Severity.Error, "ANM201", "A modifier has no id.", src)); return null; }
            string where = $"{src}: modifier '{m.Id}'";
            int errors0 = diags.Count(d => d.Severity == Severity.Error);
            if (!(m.Hertz >= 0.05f && m.Hertz <= 30f)) diags.Add(new Diagnostic(Severity.Error, "ANM203", "hertz must be within 0.05 to 30.", where));
            if (!(m.Amplitude >= 0f && m.Amplitude <= 1f)) diags.Add(new Diagnostic(Severity.Error, "ANM204", "amplitude must be within 0 to 1 radians.", where));
            if (!(m.Irregularity >= 0f && m.Irregularity <= 1f)) diags.Add(new Diagnostic(Severity.Error, "ANM205", "irregularity must be within 0 to 1.", where));

            var joints = new List<int>(); var weights = new List<float>(); var axes = new List<Vector3>();
            foreach (var kv in (m.Joints ?? new Dictionary<string, JointMotionEntry>()).OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                int j = rig.IndexOf(kv.Key);
                if (j < 0) { diags.Add(new Diagnostic(Severity.Error, "ANM206", $"The skeleton '{rig.Id}' has no joint '{kv.Key}'.", where)); continue; }
                var e = kv.Value ?? new JointMotionEntry();
                if (!(e.Weight >= 0f && e.Weight <= 2f)) { diags.Add(new Diagnostic(Severity.Error, "ANM207", $"joint '{kv.Key}': weight must be within 0 to 2.", where)); continue; }
                var a = e.Axes ?? new[] { 1f, 1f, 1f };
                if (a.Length != 3 || a.Any(v => !(v >= 0f && v <= 2f))) { diags.Add(new Diagnostic(Severity.Error, "ANM208", $"joint '{kv.Key}': axes must be [x, y, z], each 0 to 2.", where)); continue; }
                joints.Add(j); weights.Add(e.Weight); axes.Add(new Vector3(a[0], a[1], a[2]));
            }
            var biasJoints = new List<int>(); var bias = new List<Quaternion>();
            foreach (var kv in (m.Bias ?? new Dictionary<string, float[]>()).OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                int j = rig.IndexOf(kv.Key);
                if (j < 0) { diags.Add(new Diagnostic(Severity.Error, "ANM206", $"The skeleton '{rig.Id}' has no joint '{kv.Key}' (bias).", where)); continue; }
                if (kv.Value == null || kv.Value.Length != 3) { diags.Add(new Diagnostic(Severity.Error, "ANM209", $"bias '{kv.Key}' must be euler [x, y, z] degrees.", where)); continue; }
                biasJoints.Add(j);
                bias.Add(Quaternion.CreateFromYawPitchRoll(MathHelper.ToRadians(kv.Value[1]), MathHelper.ToRadians(kv.Value[0]), MathHelper.ToRadians(kv.Value[2])));
            }
            if (joints.Count == 0 && biasJoints.Count == 0 && m.RootBob == 0f && m.RootSway == 0f) diags.Add(new Diagnostic(Severity.Warning, "ANM210", "The modifier moves nothing.", where));
            if (diags.Count(d => d.Severity == Severity.Error) > errors0) return null;
            return new TremorProfile
            {
                Id = m.Id, Hertz = m.Hertz, Amplitude = m.Amplitude, Irregularity = m.Irregularity,
                Joints = joints.ToArray(), Weights = weights.ToArray(), Axes = axes.ToArray(),
                BiasJoints = biasJoints.ToArray(), Bias = bias.ToArray(), RootBob = m.RootBob, RootSway = m.RootSway,
            };
        }
    }
}
