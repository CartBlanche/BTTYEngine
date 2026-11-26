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
    /// Loads animation clips from JSON and binds them to a <see cref="Skeleton"/> (joint names become indices). Bad data becomes coded
    /// diagnostics (ANM100 and up), never an exception and never a half-built clip.
    /// </summary>
    public sealed class ClipDb
    {
        readonly Dictionary<string, AnimationClip> _clips;
        public IReadOnlyCollection<AnimationClip> Clips => _clips.Values;
        ClipDb(Dictionary<string, AnimationClip> clips) { _clips = clips; }
        public bool TryClip(string id, out AnimationClip clip) => _clips.TryGetValue(id ?? "", out clip);

        public static LoadResult<ClipDb> Load(Skeleton skeleton, params (string name, Stream stream)[] sources)
        {
            var diags = new List<Diagnostic>();
            var clips = new Dictionary<string, AnimationClip>(StringComparer.Ordinal);
            foreach (var (name, stream) in sources)
            {
                ClipFile file;
                try { file = JsonSerializer.Deserialize(stream, ClipJsonContext.Default.ClipFile); }
                catch (JsonException ex) { diags.Add(new Diagnostic(Severity.Error, "ANM100", "Invalid JSON: " + ex.Message, $"{name} line {ex.LineNumber + 1}")); continue; }
                if (file?.Clips == null) { diags.Add(new Diagnostic(Severity.Error, "ANM100", "File has no clips.", name)); continue; }
                foreach (var c in file.Clips)
                {
                    var clip = Build(skeleton, c, name, diags);
                    if (clip != null && !clips.TryAdd(clip.Id, clip)) diags.Add(new Diagnostic(Severity.Error, "ANM102", $"Duplicate clip id '{clip.Id}'.", name));
                }
            }
            return new LoadResult<ClipDb>(diags.Any(d => d.Severity == Severity.Error) ? null : new ClipDb(clips), diags);
        }

        public static LoadResult<ClipDb> LoadFromFiles(Skeleton skeleton, params string[] paths)
        {
            var streams = new List<(string, Stream)>(); var diags = new List<Diagnostic>();
            try
            {
                foreach (var p in paths)
                    try { streams.Add((p, File.OpenRead(p))); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { diags.Add(new Diagnostic(Severity.Error, "ANM099", ex.Message, p)); }
                var r = Load(skeleton, streams.ToArray());
                diags.AddRange(r.Diagnostics);
                return new LoadResult<ClipDb>(diags.Any(d => d.Severity == Severity.Error) ? null : r.Value, diags);
            }
            finally { foreach (var (_, s) in streams) s.Dispose(); }
        }

        static AnimationClip Build(Skeleton skeleton, ClipEntry c, string src, List<Diagnostic> diags)
        {
            if (c == null || string.IsNullOrWhiteSpace(c.Id)) { diags.Add(new Diagnostic(Severity.Error, "ANM101", "A clip has no id.", src)); return null; }
            string where = $"{src}: clip '{c.Id}'";
            int errors0 = diags.Count(d => d.Severity == Severity.Error);
            if (!(c.Duration > 0f) || float.IsInfinity(c.Duration)) diags.Add(new Diagnostic(Severity.Error, "ANM103", "duration must be greater than 0.", where));

            var tracks = new List<RotationTrack>();
            foreach (var kv in (c.Tracks ?? new Dictionary<string, List<RotationKey>>()).OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                string tw = $"{where}, track '{kv.Key}'";
                int joint = skeleton.IndexOf(kv.Key);
                if (joint < 0) { diags.Add(new Diagnostic(Severity.Error, "ANM104", $"The skeleton '{skeleton.Id}' has no joint '{kv.Key}'.", tw)); continue; }
                var keys = kv.Value ?? new List<RotationKey>();
                if (keys.Count == 0) { diags.Add(new Diagnostic(Severity.Error, "ANM105", "A track needs at least one key.", tw)); continue; }
                var times = new float[keys.Count]; var rots = new Quaternion[keys.Count];
                bool ok = true;
                for (int i = 0; i < keys.Count; i++)
                {
                    var k = keys[i];
                    if (k?.Euler == null || k.Euler.Length != 3) { diags.Add(new Diagnostic(Severity.Error, "ANM106", "Each key needs euler [x, y, z] in degrees.", tw)); ok = false; break; }
                    if (k.T < 0f || k.T > c.Duration || float.IsNaN(k.T)) { diags.Add(new Diagnostic(Severity.Error, "ANM107", $"key time {k.T} is outside 0 to {c.Duration}.", tw)); ok = false; break; }
                    if (i > 0 && k.T <= times[i - 1]) { diags.Add(new Diagnostic(Severity.Error, "ANM108", "key times must increase.", tw)); ok = false; break; }
                    times[i] = k.T;
                    rots[i] = Quaternion.CreateFromYawPitchRoll(MathHelper.ToRadians(k.Euler[1]), MathHelper.ToRadians(k.Euler[0]), MathHelper.ToRadians(k.Euler[2]));
                }
                if (!ok) continue;
                if (c.Loop && keys.Count > 1 && Quaternion.Dot(rots[0], rots[^1]) < 0.9999f && Math.Abs(times[^1] - c.Duration) < 1e-4f)
                    diags.Add(new Diagnostic(Severity.Warning, "ANM110", "A looping clip's last key (at the end) differs from its first, so it will jump when it repeats.", tw));
                tracks.Add(new RotationTrack { Joint = joint, Times = times, Rotations = rots });
            }

            float[] rootTimes = Array.Empty<float>(); Vector3[] rootPos = Array.Empty<Vector3>();
            if (c.Root != null && c.Root.Count > 0)
            {
                rootTimes = new float[c.Root.Count]; rootPos = new Vector3[c.Root.Count];
                for (int i = 0; i < c.Root.Count; i++)
                {
                    var k = c.Root[i];
                    if (k?.Pos == null || k.Pos.Length != 3) { diags.Add(new Diagnostic(Severity.Error, "ANM109", "Each root key needs pos [x, y, z] in voxel cells.", where)); break; }
                    if (k.T < 0f || k.T > c.Duration || (i > 0 && k.T <= rootTimes[i - 1])) { diags.Add(new Diagnostic(Severity.Error, "ANM108", "root key times must increase and stay within the clip.", where)); break; }
                    rootTimes[i] = k.T; rootPos[i] = new Vector3(k.Pos[0], k.Pos[1], k.Pos[2]) * Voxel.SIZE;
                }
            }
            if (tracks.Count == 0 && rootTimes.Length == 0) diags.Add(new Diagnostic(Severity.Warning, "ANM111", "The clip animates nothing.", where));

            var contacts = new List<ContactSpan>();
            if (c.Contacts != null)
                foreach (var kv in c.Contacts)
                {
                    string cw = $"{where}, contacts '{kv.Key}'";
                    int joint = skeleton.IndexOf(kv.Key);
                    if (joint < 0) { diags.Add(new Diagnostic(Severity.Error, "ANM600", $"The skeleton '{skeleton.Id}' has no joint '{kv.Key}'.", cw)); continue; }
                    if (kv.Value == null || kv.Value.Count == 0) { diags.Add(new Diagnostic(Severity.Error, "ANM601", "A contacts entry needs at least one [start, end] span.", cw)); continue; }
                    foreach (var span in kv.Value)
                    {
                        if (span == null || span.Length != 2) { diags.Add(new Diagnostic(Severity.Error, "ANM601", "Each contact span is [start, end] as fractions of the clip.", cw)); continue; }
                        float a = span[0], b = span[1];
                        if (float.IsNaN(a) || float.IsNaN(b) || a < 0f || a >= 1f || b <= a || b - a > 1f)
                        { diags.Add(new Diagnostic(Severity.Error, "ANM602", $"Contact span [{a}, {b}] must have 0 <= start < 1, end > start and a length of at most 1 (an end past 1 wraps round).", cw)); continue; }
                        contacts.Add(new ContactSpan { Joint = joint, Start = a, End = b });
                    }
                }
            if (contacts.Count > 0 && c.Loop)
            {
                // A walk always has a foot down. Run it through the spans: a stretch with no joint planted is a flight phase, fine for a run, a mistake for a walk.
                var probe = new AnimationClip { Id = c.Id, Duration = c.Duration, Loop = true, Contacts = contacts.ToArray() };
                int flight = 0; const int N = 100;
                for (int i = 0; i < N; i++) { bool any = false; foreach (var cs in contacts) if (probe.IsPlanted(cs.Joint, i / (float)N * c.Duration)) { any = true; break; } if (!any) flight++; }
                if (flight > 0) diags.Add(new Diagnostic(Severity.Warning, "ANM603", $"No foot is planted for {flight} percent of the cycle (a flight phase). Fine for a run; a walk always has a foot down.", where));
            }

            if (diags.Count(d => d.Severity == Severity.Error) > errors0) return null;
            return new AnimationClip { Id = c.Id, Duration = c.Duration, Loop = c.Loop, Additive = c.Additive, Tracks = tracks.ToArray(), RootTimes = rootTimes, RootPositions = rootPos, Contacts = contacts.ToArray() };
        }
    }
}
