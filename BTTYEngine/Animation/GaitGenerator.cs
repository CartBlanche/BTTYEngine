using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BTTYEngine.Diagnostics;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>What to build: the speed the walk should stand its planted foot still at, the world scale of the rig, and how much of the cycle each foot is down.</summary>
    public sealed class GaitOptions
    {
        public string Id = "walk";
        /// <summary>The ground speed (world units per second) at which the planted foot should be still: the clip's natural speed.</summary>
        public float Speed = 2.4f;
        /// <summary>Rig units to world units (the Hero World draws the rigs at 0.22).</summary>
        public float Scale = 0.22f;
        /// <summary>Fraction of the cycle each foot carries weight; above one half gives a double support at each end of the stance.</summary>
        public float Duty = 0.62f;
        /// <summary>Step length as a fraction of the leg's length from hip to sole (people take about three quarters).</summary>
        public float StepPerLeg = 0.75f;
        public int Keys = 24;
    }

    /// <summary>
    /// Builds a walk cycle from the rig's own proportions, with foot contact data, instead of keyframing it by hand: a thigh swing, a knee that flexes in
    /// loading response and in the swing, a foot that is dorsiflexed at heel strike and pushes off at toe-off, arms swinging against the legs and a little twist of the
    /// spine. The cadence follows from the speed and the leg length, and the stride is tuned (by bisection) until the clip's natural speed, as measured by
    /// <see cref="ClipContacts"/>, equals the speed asked for. The result is a normal <see cref="ClipEntry"/> that can be written out as JSON and hand-tuned.
    /// Conventions of the rig: +Z is forward, a negative pitch about X swings a leg forward, a positive knee pitch flexes it, a positive ankle pitch points the toes down.
    /// </summary>
    public static class GaitGenerator
    {
        // Knee flexion (degrees) at points of the cycle, for the leg whose heel strikes at 0: loading response, mid-stance, pre-swing, swing, extension.
        static readonly (float u, float v)[] Knee = { (0f, 5f), (0.10f, 17f), (0.27f, 9f), (0.42f, 11f), (0.53f, 30f), (0.63f, 52f), (0.73f, 63f), (0.83f, 42f), (0.93f, 14f) };
        // The foot's own pitch in the world (degrees, toes down positive): toes up a little at heel strike, flat in stance, heel rise and push-off, then hanging toes-down
        // early in the swing (with the knee bent 60 degrees a flat foot would need more dorsiflexion than the ankle has) and coming up to level by the next heel strike.
        static readonly (float u, float v)[] FootPitch = { (0f, -6f), (0.07f, 0f), (0.30f, 0f), (0.45f, 6f), (0.55f, 18f), (0.63f, 28f), (0.73f, 24f), (0.82f, 12f), (0.92f, -2f) };

        // A smooth periodic curve through control points (cubic Hermite with finite-difference tangents), value at u in [0, 1).
        static float Curve((float u, float v)[] p, float u)
        {
            u -= MathF.Floor(u); int n = p.Length, i = 0;
            for (int k = 0; k < n; k++) if (u >= p[k].u) i = k;
            int j = (i + 1) % n, h = (i + n - 1) % n, k2 = (j + 1) % n;
            float u0 = p[i].u, u1 = p[j].u + (j == 0 ? 1f : 0f), dU = u1 - u0, t = (u - u0) / dU;
            float uh = p[h].u - (i == 0 ? 1f : 0f), uk = p[k2].u + ((j == 0 || k2 == 0) ? 1f : 0f);
            float m0 = (p[j].v - p[h].v) / (u1 - uh), m1 = (p[k2].v - p[i].v) / (uk - u0);
            float t2 = t * t, t3 = t2 * t;
            return (2f * t3 - 3f * t2 + 1f) * p[i].v + (t3 - 2f * t2 + t) * dU * m0 + (-2f * t3 + 3f * t2) * p[j].v + (t3 - t2) * dU * m1;
        }

        sealed class Lengths { public float Thigh, Shin, AnkleRest, FullRig; }

        static Lengths Measure(Skeleton rig)
        {
            var joints = new Matrix[rig.JointCount]; rig.EvaluateJoints(rig.NewPose(), Matrix.Identity, joints);
            int hip = rig.IndexOf("hipL"), knee = rig.IndexOf("kneeL"), ankle = rig.IndexOf("ankleL");
            var l = new Lengths { Thigh = Vector3.Distance(joints[hip].Translation, joints[knee].Translation), Shin = Vector3.Distance(joints[knee].Translation, joints[ankle].Translation), AnkleRest = joints[ankle].Translation.Y };
            l.FullRig = l.Thigh + l.Shin + 0f;                                         // hip to ankle; the ankle's height above the sole is added where the leg to the sole is needed
            return l;
        }

        /// <summary>Builds the walk and returns it with the stride amplitude (degrees of thigh swing) and the natural speed the tuning reached.</summary>
        public static ClipEntry Generate(Skeleton rig, GaitOptions o, out float amplitudeDegrees, out float naturalSpeed)
        {
            var len = Measure(rig);
            float legToSole = (len.FullRig + len.AnkleRest) * o.Scale;
            float duration = Math.Clamp(2f * o.StepPerLeg * legToSole / o.Speed, 0.6f, 1.6f);
            float lo = 8f, hi = 48f, best = 24f; naturalSpeed = 0f;
            for (int it = 0; it < 24; it++)
            {
                best = 0.5f * (lo + hi);
                float speed = NaturalSpeedOf(rig, Build(rig, o, best, duration), o);
                naturalSpeed = speed;
                if (MathF.Abs(speed - o.Speed) < 0.005f) break;
                if (speed < o.Speed) lo = best; else hi = best;
            }
            amplitudeDegrees = best;
            return Build(rig, o, best, duration);
        }

        static float NaturalSpeedOf(Skeleton rig, ClipEntry entry, GaitOptions o)
        {
            var json = ToJson(entry, wrapFile: true);
            var r = ClipDb.Load(rig, ("gait", new MemoryStream(Encoding.UTF8.GetBytes(json))));
            if (!r.Ok || !r.Value.TryClip(entry.Id, out var clip)) throw new InvalidDataException("The generated gait did not load: " + string.Join("; ", r.Diagnostics));
            return ClipContacts.Analyse(rig, clip, o.Scale).NaturalSpeed;
        }

        static ClipEntry Build(Skeleton rig, GaitOptions o, float amplitude, float duration)
        {
            float mean = 0.15f * amplitude, kneeScale = amplitude / 24f;
            var tracks = new Dictionary<string, List<RotationKey>>();
            List<RotationKey> T(string joint) { if (!tracks.TryGetValue(joint, out var l)) tracks[joint] = l = new List<RotationKey>(); return l; }
            // Keep every angle a degree inside the rig's own joint limits, so a generated clip is never shaved by the animator.
            float Lim(string joint, int axis, float deg)
            {
                int j = rig.IndexOf(joint); var lim = j >= 0 ? rig.Joints[j].Limits : null; if (lim == null) return deg;
                float lo = MathHelper.ToDegrees(axis == 0 ? lim.Min.X : axis == 1 ? lim.Min.Y : lim.Min.Z) + 1f, hi = MathHelper.ToDegrees(axis == 0 ? lim.Max.X : axis == 1 ? lim.Max.Y : lim.Max.Z) - 1f;
                return Math.Clamp(deg, lo, hi);
            }
            for (int k = 0; k <= o.Keys; k++)
            {
                float u = (k % o.Keys) / (float)o.Keys, t = k == o.Keys ? duration : u * duration;       // the last key repeats the first so the loop is seamless
                foreach (var side in new[] { "L", "R" })
                {
                    float us = side == "L" ? u : u + 0.5f, other = side == "L" ? u + 0.5f : u;
                    float thigh = mean + amplitude * MathF.Cos(MathF.PI * 2f * us);              // forward angle of the thigh from vertical
                    float flex = Curve(Knee, us) * kneeScale;                                    // knee flexion
                    float shin = thigh - flex;                                                   // forward angle of the shin
                    float ankle = shin + Curve(FootPitch, us);                                   // pitch that gives the foot the pitch it should have in the world
                    float otherThigh = mean + amplitude * MathF.Cos(MathF.PI * 2f * other);
                    float arm = 0.8f * (thigh - mean);                                           // the arm swings against its own leg: back when the leg is forward
                    float elbow = -(16f + 0.5f * Math.Max(0f, -arm));
                    T("hip" + side).Add(new RotationKey { T = t, Euler = new[] { R(Lim("hip" + side, 0, -thigh)), 0f, 0f } });
                    T("knee" + side).Add(new RotationKey { T = t, Euler = new[] { R(Lim("knee" + side, 0, flex)), 0f, 0f } });
                    T("ankle" + side).Add(new RotationKey { T = t, Euler = new[] { R(Lim("ankle" + side, 0, ankle)), 0f, 0f } });
                    T("shoulder" + side).Add(new RotationKey { T = t, Euler = new[] { R(Lim("shoulder" + side, 0, arm)), 0f, 0f } });
                    T("elbow" + side).Add(new RotationKey { T = t, Euler = new[] { R(Lim("elbow" + side, 0, elbow)), 0f, 0f } });
                }
                T("spine").Add(new RotationKey { T = t, Euler = new[] { 3f, R(-4f * MathF.Sin(MathF.PI * 2f * u)), 0f } });
                T("neck").Add(new RotationKey { T = t, Euler = new[] { -3f, R(-4f * MathF.Sin(MathF.PI * 2f * u)), 0f } });
            }
            return new ClipEntry
            {
                Id = o.Id, Duration = duration, Loop = true, Additive = false, Tracks = tracks,
                Contacts = new Dictionary<string, List<float[]>>
                {
                    ["ankleL"] = new List<float[]> { new[] { 0f, o.Duty } },
                    ["ankleR"] = new List<float[]> { new[] { 0.5f, 0.5f + o.Duty } },
                },
            };
        }

        static float R(float v) => MathF.Round(v * 100f) / 100f;

        static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>Writes a clip entry as JSON in the layout the shipped clip file uses (one line per joint track). With <paramref name="wrapFile"/> it is a whole file.</summary>
        public static string ToJson(ClipEntry e, bool wrapFile = false)
        {
            var sb = new StringBuilder();
            string pad = wrapFile ? "" : "  ";
            if (wrapFile) sb.Append("{\"clips\":[");
            sb.AppendLine($"{pad}{{");
            sb.AppendLine($"{pad} \"id\": \"{e.Id}\",");
            sb.AppendLine($"{pad} \"duration\": {F(e.Duration)},");
            sb.AppendLine($"{pad} \"loop\": {(e.Loop ? "true" : "false")},");
            sb.AppendLine($"{pad} \"additive\": {(e.Additive ? "true" : "false")},");
            if (e.Contacts != null && e.Contacts.Count > 0)
            {
                var parts = new List<string>();
                foreach (var kv in e.Contacts) { var spans = new List<string>(); foreach (var s in kv.Value) spans.Add($"[{F(s[0])}, {F(s[1])}]"); parts.Add($"\"{kv.Key}\": [{string.Join(", ", spans)}]"); }
                sb.AppendLine($"{pad} \"contacts\": {{ {string.Join(", ", parts)} }},");
            }
            sb.AppendLine($"{pad} \"tracks\": {{");
            int n = 0, count = e.Tracks.Count;
            foreach (var kv in e.Tracks)
            {
                var keys = new List<string>();
                foreach (var k in kv.Value) keys.Add($"{{ \"t\": {F(k.T)}, \"euler\": [{F(k.Euler[0])}, {F(k.Euler[1])}, {F(k.Euler[2])}] }}");
                sb.AppendLine($"{pad}  \"{kv.Key}\": [ {string.Join(", ", keys)} ]{(++n < count ? "," : "")}");
            }
            sb.AppendLine($"{pad} }}");
            sb.Append($"{pad}}}");
            if (wrapFile) sb.Append("]}");
            return sb.ToString();
        }
    }
}
