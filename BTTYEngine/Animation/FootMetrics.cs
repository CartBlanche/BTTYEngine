using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// When each foot carries weight in a looping locomotion clip, and how fast the planted foot moves back relative to the body. Worked out from the clip itself:
    /// a foot is planted while it is moving backward relative to the body (stance: the body travels over it), and swinging while it moves forward. The natural speed is the ground speed at which the planted foot stays
    /// still in the world; a body moving faster or slower than that makes the planted foot slide.
    /// </summary>
    /// <summary>When each foot carries weight, as a solver needs to know it: now, how long until the next touchdown, how long since the last toe-off (clip seconds).</summary>
    /// <summary>Standing still: both feet are planted all the time.</summary>
    public sealed class BothFeetPlanted : IContactSource
    {
        public bool Planted(bool left, float clipTime) => true;
        public float SecondsToPlanted(bool left, float clipTime) => 0f;
        public float SecondsSincePlanted(bool left, float clipTime) => float.PositiveInfinity;
    }

    public interface IContactSource
    {
        bool Planted(bool left, float clipTime);
        float SecondsToPlanted(bool left, float clipTime);
        float SecondsSincePlanted(bool left, float clipTime);
        /// <summary>The length of the clip's cycle in seconds, or 0 when not known (a source that is not a clip).</summary>
        float CycleSeconds => 0f;
    }

    public sealed class ClipContacts : IContactSource
    {
        /// <summary>True when the contacts came from the clip file's own <c>contacts</c> data, false when they were worked out from the foot's motion.</summary>
        public bool Authored { get; private set; }
        public const int Samples = 240;
        public float Cycle { get; private set; }
        public float CycleSeconds => Cycle;
        public bool[] Left { get; private set; }
        public bool[] Right { get; private set; }
        /// <summary>Planted foot's backward speed relative to the root, world units per second at the scale given to <see cref="Analyse"/>.</summary>
        public float NaturalSpeed { get; private set; }
        public float PlantedFractionLeft { get; private set; }
        public float PlantedFractionRight { get; private set; }

        public bool Planted(bool left, float clipTime)
        {
            float u = Cycle <= 0f ? 0f : (clipTime % Cycle) / Cycle; if (u < 0f) u += 1f;
            int i = Math.Min(Samples - 1, (int)(u * Samples));
            return (left ? Left : Right)[i];
        }

        public float SecondsToPlanted(bool left, float clipTime)
        {
            var a = left ? Left : Right; int i = Index(clipTime);
            for (int k = 0; k < Samples; k++) if (a[(i + k) % Samples]) return k * Cycle / Samples;
            return float.PositiveInfinity;
        }

        public float SecondsSincePlanted(bool left, float clipTime)
        {
            var a = left ? Left : Right; int i = Index(clipTime);
            for (int k = 0; k < Samples; k++) if (a[(i - k + Samples * 2) % Samples]) return k * Cycle / Samples;
            return float.PositiveInfinity;
        }

        int Index(float clipTime) { float u = Cycle <= 0f ? 0f : (clipTime % Cycle) / Cycle; if (u < 0f) u += 1f; return Math.Min(Samples - 1, (int)(u * Samples)); }

        /// <summary>The planted spans of one foot as text, as fractions of the cycle: "0.22-0.62" (a span past 1 wraps). For checking a clip and for authoring its contacts.</summary>
        public string Describe(bool left)
        {
            var a = left ? Left : Right; var sb = new System.Text.StringBuilder();
            int start = -1;
            for (int i = 0; i <= Samples; i++)
            {
                bool on = i < Samples && a[i];
                if (on && start < 0) start = i;
                if (!on && start >= 0) { if (sb.Length > 0) sb.Append(' '); sb.Append($"[{start / (float)Samples:0.00}-{i / (float)Samples:0.00}]"); start = -1; }
            }
            return sb.ToString();
        }

        public static ClipContacts Analyse(Skeleton rig, AnimationClip clip, float scale, string ankleLeft = "ankleL", string ankleRight = "ankleR", bool preferAuthored = true)
        {
            var c = new ClipContacts { Cycle = clip.Duration, Left = new bool[Samples], Right = new bool[Samples] };
            var pose = rig.NewPose(); var joints = new Matrix[rig.JointCount];
            int al = rig.IndexOf(ankleLeft), ar = rig.IndexOf(ankleRight);
            var yl = new float[Samples]; var yr = new float[Samples]; var zl = new float[Samples]; var zr = new float[Samples];
            for (int i = 0; i < Samples; i++)
            {
                pose.Reset(); clip.Sample(i / (float)Samples * clip.Duration, pose);
                rig.EvaluateJoints(pose, Matrix.Identity, joints);
                var l = joints[al].Translation; var r = joints[ar].Translation;
                yl[i] = l.Y; zl[i] = l.Z; yr[i] = r.Y; zr[i] = r.Z;
            }
            if (preferAuthored && clip.HasContacts)
            {
                c.Authored = true;
                for (int i = 0; i < Samples; i++) { float t = i / (float)Samples * clip.Duration; c.Left[i] = clip.IsPlanted(al, t); c.Right[i] = clip.IsPlanted(ar, t); }
            }
            else { Mark(zl, c.Left); Mark(zr, c.Right); }
            float sum = 0f; int n = 0; float dt = clip.Duration / Samples;
            for (int i = 0; i < Samples; i++)
            {
                int p = (i + Samples - 1) % Samples, q = (i + 1) % Samples;
                if (c.Left[i] && c.Left[p] && c.Left[q]) { sum += -(zl[q] - zl[p]) / (2f * dt); n++; }
                if (c.Right[i] && c.Right[p] && c.Right[q]) { sum += -(zr[q] - zr[p]) / (2f * dt); n++; }
            }
            c.NaturalSpeed = n == 0 ? 0f : sum / n * scale;
            c.PlantedFractionLeft = Fraction(c.Left); c.PlantedFractionRight = Fraction(c.Right);
            return c;
        }

        // Stance is the half of the cycle in which the foot moves backward relative to the root: compare the position a few samples ahead with a few behind.
        static void Mark(float[] z, bool[] planted)
        {
            int n = z.Length;
            for (int i = 0; i < n; i++) planted[i] = z[(i + 3) % n] < z[(i + n - 3) % n];
        }

        static float Fraction(bool[] a) { int n = 0; foreach (var b in a) if (b) n++; return n / (float)a.Length; }
    }

    /// <summary>Everything a foot solver is given each frame, after the animation has been evaluated.</summary>
    public readonly struct FootFrame
    {
        public readonly Matrix Root; public readonly IGroundProbe Ground; public readonly float Scale, Dt, ClipTime, TimeScale; public readonly IContactSource Contacts;
        /// <summary>The clip being played (so a solver can look ahead in it) and the root's velocity in the world (so it can predict where the body will be). Optional.</summary>
        public readonly AnimationClip Clip; public readonly Vector3 RootVelocity;
        public FootFrame(Matrix root, IGroundProbe ground, float scale, float dt, float clipTime, float timeScale, IContactSource contacts, AnimationClip clip = null, Vector3 rootVelocity = default)
        { Root = root; Ground = ground; Scale = scale; Dt = dt; ClipTime = clipTime; TimeScale = timeScale; Contacts = contacts; Clip = clip; RootVelocity = rootVelocity; }
    }

    /// <summary>Something that corrects the feet (and says how high the body stands) after the animation has been evaluated. The harness measures one.</summary>
    public interface IFootSolver
    {
        string Name { get; }
        /// <summary>True when the solver wants the walk played at the rate that makes its planted foot stand still at the ground speed (ground speed over the clip's natural speed).</summary>
        bool WantsSpeedMatch { get; }
        void Reset();
        /// <summary>The body's height for the next frame, given its current height and the ground under it.</summary>
        float RootHeight(float current, float groundUnderRoot, float dt);
        void Apply(Pose pose, in FootFrame frame, Matrix[] scratch);
        /// <summary>A factor the solver would like the clip's playback rate multiplied by next frame (to bring a touchdown onto a mark); 1 when it has no wish.</summary>
        float RateScale => 1f;
    }

    /// <summary>
    /// The foot system the Hero World demo had before the stairs work: the body eases to the ground under its centre, and a foot is corrected only when it would
    /// sink (leg IK onto the surface, dropping the body first if the leg cannot reach). Nothing is locked, predicted or lowered. Kept as the baseline every later
    /// solver has to beat.
    /// </summary>
    public sealed class SinkOnlyFootPlanter : IFootSolver
    {
        readonly Skeleton _rig; readonly TwoBoneIk _legL, _legR; readonly int _ankleL, _ankleR, _hipL, _hipR; readonly float _ankleRest;
        public string Name => "sink-only (today)";
        public bool WantsSpeedMatch => false;
        public void Reset() { }
        public float EaseRate { get; set; } = 14f;

        public SinkOnlyFootPlanter(Skeleton rig)
        {
            _rig = rig;
            _legL = new TwoBoneIk(rig, "hipL", "kneeL", "ankleL"); _legR = new TwoBoneIk(rig, "hipR", "kneeR", "ankleR");
            _ankleL = rig.IndexOf("ankleL"); _ankleR = rig.IndexOf("ankleR"); _hipL = rig.IndexOf("hipL"); _hipR = rig.IndexOf("hipR");
            var scratch = new Matrix[rig.JointCount]; rig.EvaluateJoints(rig.NewPose(), Matrix.Identity, scratch);
            _ankleRest = scratch[_ankleL].Translation.Y;          // rig units; scaled when used
        }

        public float RootHeight(float current, float groundUnderRoot, float dt) => current + (groundUnderRoot - current) * Math.Min(1f, EaseRate * dt);

        static float GroundAt(IGroundProbe g, float x, float z) => g.TryGround(x, z, 1e4f, -1e4f, out var h) ? h.Height : 0f;

        public void Apply(Pose pose, in FootFrame frame, Matrix[] scratch)
        {
            var root = frame.Root; var ground = frame.Ground; float scale = frame.Scale;
            var inv = Matrix.Invert(root);
            var legs = new[] { (ik: _legL, ankle: _ankleL, hip: _hipL), (ik: _legR, ankle: _ankleR, hip: _hipR) };
            var targets = new Vector3?[2]; float drop = 0f;
            for (int l = 0; l < 2; l++)
            {
                _rig.EvaluateJoints(pose, root, scratch);
                var a = scratch[legs[l].ankle].Translation;
                float g = GroundAt(ground, a.X, a.Z) + _ankleRest * scale;
                if (a.Y >= g) continue;
                targets[l] = new Vector3(a.X, g, a.Z);
                drop = Math.Max(drop, legs[l].ik.DropNeeded(pose, root, targets[l].Value, scratch));
            }
            if (drop > 0f) pose.RootTranslation += new Vector3(0, -drop / scale, 0);
            for (int l = 0; l < 2; l++)
            {
                if (targets[l] == null) continue;
                _rig.EvaluateJoints(pose, root, scratch);
                var hipLocal = Vector3.Transform(scratch[legs[l].hip].Translation, inv);
                var pole = Vector3.Transform(hipLocal + new Vector3(0, -0.3f, 3f), root);
                legs[l].ik.Solve(pose, root, targets[l].Value, pole, 1f, scratch);
            }
        }
    }

    /// <summary>What one run of the harness measured. Heights and distances are world units; <see cref="FootReport.Cm"/> turns them into centimetres at human scale.</summary>
    public sealed class FootReport
    {
        /// <summary>For a scenario that stops (<see cref="FootScenario.StopAt"/>): the height of the surface under each foot at the end, and how far the lowest point of a foot is above (positive) or inside (negative) the surface.</summary>
        public float StopSurfaceLeft, StopSurfaceRight, StopFloatMax, StopPenMax;
        public string Scenario, Solver;
        public int Frames, Touchdowns;
        public float GroundSpeed, NaturalSpeed;
        public float TouchdownErrorMean, TouchdownErrorMax;       // distance of the sole from the surface at touchdown
        public float StanceDriftMean, StanceDriftMax;             // how far a planted foot's ankle moves in the world
        public float PenetrationMax;                              // deepest any foot point goes below the surface
        public float FloatPlantedMax;                             // highest the whole foot hangs above the surface while it should be planted
        public float PelvisAccelMax;                              // world units per second squared
        public float PelvisBob;                                   // on flat ground: how far the hips rise and fall within the run (peak to peak)
        public float TouchdownPitchMean;                          // degrees, toes down positive, of the foot at touchdown
        public float TrailHeelLiftMean;                           // human-scale cm: height of the trailing foot's heel when the other foot lands
        public float TrailKneeFlexMean;                           // degrees: how bent the trailing knee is when the other foot lands
        public float BoneStretchMax;                              // largest change of a leg bone's length, as a fraction
        public int FramesPenetrating;                             // frames with any foot point more than 2 mm (human scale) below the surface

        /// <summary>World units to centimetres at human scale (the adult is about 2.9 units tall, so about 60 cm to the unit).</summary>
        public static float Cm(float units) => units * 60f;

        public static string Header() =>
            $"{"scenario",-26} {"solver",-18} {"td",3} {"td err cm",9} {"max",6} {"drift cm",8} {"max",6} {"pen cm",6} {"float cm",8} {"accel",7} {"bob cm",6} {"stretch",7} {"pitch",5} {"heel",5} {"knee",5} {"speed",11}";

        public override string ToString() =>
            $"{Scenario,-26} {Solver,-18} {Touchdowns,3} {Cm(TouchdownErrorMean),9:0.0} {Cm(TouchdownErrorMax),6:0.0} {Cm(StanceDriftMean),8:0.0} {Cm(StanceDriftMax),6:0.0} " +
            $"{Cm(PenetrationMax),6:0.0} {Cm(FloatPlantedMax),8:0.0} {PelvisAccelMax,7:0} {Cm(PelvisBob),6:0.0} {BoneStretchMax * 100f,6:0.0}% {TouchdownPitchMean,5:0} {TrailHeelLiftMean,5:0.0} {TrailKneeFlexMean,5:0} {GroundSpeed,5:0.0}/{NaturalSpeed,4:0.0}";
    }

    /// <summary>One scripted walk for the harness: where, how fast and over what.</summary>
    public sealed class FootScenario
    {
        public string Name; public IGroundProbe Ground; public float StartX, Z, Speed, TimeScale = 1f, Seconds;
        /// <summary>The direction of travel in the ground plane, in radians: 0 is along +X (square on to <see cref="StairProfile"/>, whose risers run across X), positive turns towards +Z. Speed is along this heading.</summary>
        public float Heading;
        /// <summary>Seconds into the run at which the body stops and the animation drops to the rest pose with both feet planted (negative: never). Used to test the stop pose.</summary>
        public float StopAt = -1f;
        public float XAt(float t) => StartX + Speed * t * MathF.Cos(Heading);
        public float ZAt(float t) => Z + Speed * t * MathF.Sin(Heading);
    }

    /// <summary>
    /// Drives a rig and a walk clip along a path over a ground profile, 60 frames a second, with no graphics and no game, and measures the feet: how close each
    /// foot is to the surface at touchdown, how far a planted foot drifts, how deep a foot goes into a step, how long it floats, how smoothly the hips move,
    /// and whether any leg bone changes length. Deterministic, so the numbers can be compared run to run and solver to solver.
    /// </summary>
    public sealed class LocomotionHarness
    {
        public Skeleton Rig { get; }
        public AnimationClip Walk { get; }
        public float Scale { get; }
        public float Dt { get; set; } = 1f / 60f;
        /// <summary>Seconds at the start of a run that are not measured: the clip begins mid-stride and a solver needs a moment to settle from arbitrary start conditions.</summary>
        public float WarmupSeconds { get; set; } = 0.25f;
        public ClipContacts Contacts { get; }
        /// <summary>When set, receives one line per foot per frame: the planted flag and the height of the sole, toe and heel above the surface.</summary>
        public Action<string> Trace { get; set; }

        public LocomotionHarness(Skeleton rig, AnimationClip walk, float scale = 0.22f)
        {
            Rig = rig; Walk = walk; Scale = scale; Contacts = ClipContacts.Analyse(rig, walk, scale);
        }

        /// <summary>The standard set: flat walking, a coarse flight and a fine flight in both directions, and a run (the walk clip at double time) up the coarse flight.</summary>
        public static List<FootScenario> StandardScenarios(float walkSpeed = 2.4f)
        {
            var list = new List<FootScenario>();
            FootScenario S(string name, IGroundProbe g, float x0, float len, float speed, float timeScale = 1f) =>
                new FootScenario { Name = name, Ground = g, StartX = x0, Z = 0f, Speed = speed, TimeScale = timeScale, Seconds = len / speed };
            list.Add(S("flat walk", new FlatGround(0f), 0f, 12f, walkSpeed));
            list.Add(S("stairs up (0.5 x 1.0)", StairProfile.Up(3f, 0.5f, 1.0f, 6), 0f, 12f, walkSpeed));
            list.Add(S("stairs down (0.5 x 1.0)", StairProfile.Down(3f, 0.5f, 1.0f, 6), 0f, 12f, walkSpeed));
            list.Add(S("fine up (0.22 x 0.44)", StairProfile.Up(3f, 0.22f, 0.44f, 10), 0f, 10.4f, walkSpeed));
            list.Add(S("fine down (0.22 x 0.44)", StairProfile.Down(3f, 0.22f, 0.44f, 10), 0f, 10.4f, walkSpeed));
            list.Add(S("run up (0.5 x 1.0)", StairProfile.Up(5f, 0.5f, 1.0f, 6), 0f, 17f, walkSpeed * 2f, 2f));
            return list;
        }

        static float KneeFlex(Matrix[] j, int hip, int knee, int ankle) => MathHelper.ToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(j[knee].Translation - j[hip].Translation), Vector3.Normalize(j[ankle].Translation - j[knee].Translation)), -1f, 1f)));

        static float GroundAt(IGroundProbe g, float x, float z) => g.TryGround(x, z, 1e4f, -1e4f, out var h) ? h.Height : 0f;

        public FootReport Run(FootScenario sc, IFootSolver solver)
        {
            var rig = Rig; float scale = Scale, dt = Dt;
            var anim = new Animator(rig);
            float rate = solver.WantsSpeedMatch && Contacts.NaturalSpeed > 0.01f ? sc.Speed / Contacts.NaturalSpeed : sc.TimeScale;      // matched: the planted foot stands still at the ground speed
            var layer = anim.Add(new AnimLayer("walk", new ClipSource(Walk), LayerMode.Override, null, true) { BlendSeconds = 0f, TimeScale = rate });
            solver.Reset();
            var pose = rig.NewPose(); var joints = new Matrix[rig.JointCount]; var scratch = new Matrix[rig.JointCount];
            int hips = rig.IndexOf("hips"), ankleL = rig.IndexOf("ankleL"), ankleR = rig.IndexOf("ankleR");
            int hipL = rig.IndexOf("hipL"), kneeL = rig.IndexOf("kneeL"), hipR = rig.IndexOf("hipR"), kneeR = rig.IndexOf("kneeR");
            rig.EvaluateJoints(rig.NewPose(), Matrix.Identity, scratch);
            float ankleRestRig = scratch[ankleL].Translation.Y;
            float restThigh = Vector3.Distance(scratch[hipL].Translation, scratch[kneeL].Translation), restShin = Vector3.Distance(scratch[kneeL].Translation, scratch[ankleL].Translation);

            // Points on the foot, in the ankle joint's own space (rig units; +Z is forward): under the ankle, at the toe tip and at the heel, all on the sole.
            var footPoints = new[] { new Vector3(0f, -ankleRestRig, 0f), new Vector3(0f, -ankleRestRig, 2.0f), new Vector3(0f, -ankleRestRig, -0.5f) };

            int frames = (int)MathF.Ceiling(sc.Seconds / dt); var standing = new BothFeetPlanted();
            float rootY = GroundAt(sc.Ground, sc.StartX, sc.Z);
            var hipsY = new float[frames];
            var r = new FootReport { Scenario = sc.Name, Solver = solver.Name, Frames = frames, GroundSpeed = sc.Speed, NaturalSpeed = Contacts.NaturalSpeed * rate };

            bool[] prevPlanted = new bool[2]; var touchPos = new Vector3[2]; var drift = new float[2]; var inStance = new bool[2]; var stanceFrames = new int[2];
            float tdSum = 0f, driftSum = 0f, pitchSum = 0f, heelSum = 0f, kneeSum = 0f; int driftCount = 0, metricCount = 0;
            float maxStretch = 0f;

            for (int f = 0; f < frames; f++)
            {
                float t = f * dt;
                bool stopped = sc.StopAt >= 0f && t >= sc.StopAt; float tm = stopped ? sc.StopAt : t;
                float rootX = sc.XAt(tm), rootZ = sc.ZAt(tm);
                rootY = solver.RootHeight(rootY, GroundAt(sc.Ground, rootX, rootZ), dt);
                var root = Matrix.CreateScale(scale) * Matrix.CreateRotationY(MathF.PI / 2f - sc.Heading) * Matrix.CreateTranslation(rootX, rootY, rootZ);   // faces the heading (+X at 0)
                layer.TimeScale = rate * solver.RateScale;
                if (stopped) pose.Reset(); else { anim.Update(dt); pose.Reset(); anim.Evaluate(pose); }
                solver.Apply(pose, new FootFrame(root, sc.Ground, scale, dt, layer.Time, layer.TimeScale, stopped ? standing : Contacts, Walk, stopped ? Vector3.Zero : new Vector3(sc.Speed * MathF.Cos(sc.Heading), 0f, sc.Speed * MathF.Sin(sc.Heading))), scratch);
                rig.EvaluateJoints(pose, root, joints);
                hipsY[f] = joints[hips].Translation.Y;

                // Leg bones must never change length (the solver may not stretch a leg to reach).
                foreach (var (h, k, a) in new[] { (hipL, kneeL, ankleL), (hipR, kneeR, ankleR) })
                {
                    float thigh = Vector3.Distance(joints[h].Translation, joints[k].Translation) / scale, shin = Vector3.Distance(joints[k].Translation, joints[a].Translation) / scale;
                    maxStretch = Math.Max(maxStretch, Math.Max(MathF.Abs(thigh - restThigh) / restThigh, MathF.Abs(shin - restShin) / restShin));
                }

                bool measuring = t >= WarmupSeconds;
                for (int foot = 0; foot < 2; foot++)
                {
                    var j = joints[foot == 0 ? ankleL : ankleR];
                    float minAbove = float.MaxValue; Vector3 sole = Vector3.Zero;
                    for (int p = 0; p < footPoints.Length; p++)
                    {
                        var w = Vector3.Transform(footPoints[p], j);
                        float above = w.Y - GroundAt(sc.Ground, w.X, w.Z);
                        if (p == 0) sole = w;
                        minAbove = Math.Min(minAbove, above);
                        if (above < 0f && measuring) { if (-above > r.PenetrationMax && Trace != null) Trace($"worst pen so far at frame {f} foot {(foot == 0 ? 'L' : 'R')} point {p} {FootReport.Cm(-above):0.0} cm planted {(Contacts.Planted(foot == 0, layer.Time) ? 1 : 0)}"); r.PenetrationMax = Math.Max(r.PenetrationMax, -above); }
                    }
                    if (measuring && minAbove < -0.002f / 0.6f) r.FramesPenetrating++;
                    if (Trace != null) { var pts = new float[3]; for (int p2 = 0; p2 < 3; p2++) { var w2 = Vector3.Transform(footPoints[p2], j); pts[p2] = FootReport.Cm(w2.Y - GroundAt(sc.Ground, w2.X, w2.Z)); } Trace($"f{f} {(foot == 0 ? 'L' : 'R')} planted {(Contacts.Planted(foot == 0, layer.Time) ? 1 : 0)} sole/toe/heel cm above {pts[0]:0.0} {pts[1]:0.0} {pts[2]:0.0} ankle {j.Translation.X:0.00},{j.Translation.Y:0.00} g {GroundAt(sc.Ground, j.Translation.X, j.Translation.Z):0.00} fwd {j.Forward.X:0.00},{j.Forward.Z:0.00} hipxy {joints[foot == 0 ? hipL : hipR].Translation.X:0.000},{joints[foot == 0 ? hipL : hipR].Translation.Y:0.000} knee {KneeFlex(joints, foot == 0 ? hipL : hipR, foot == 0 ? kneeL : kneeR, foot == 0 ? ankleL : ankleR):0.0}"); }
                    float soleAbove = sole.Y - GroundAt(sc.Ground, sole.X, sole.Z);

                    bool planted = stopped || Contacts.Planted(foot == 0, layer.Time);
                    if (f == frames - 1) { if (foot == 0) r.StopSurfaceLeft = GroundAt(sc.Ground, sole.X, sole.Z); else r.StopSurfaceRight = GroundAt(sc.Ground, sole.X, sole.Z); r.StopFloatMax = Math.Max(r.StopFloatMax, minAbove); r.StopPenMax = Math.Max(r.StopPenMax, -minAbove); }
                    if (!measuring) { prevPlanted[foot] = planted; inStance[foot] = false; continue; }
                    if (planted && !prevPlanted[foot])                                  // touchdown
                    {
                        r.Touchdowns++; float err = MathF.Abs(minAbove); tdSum += err; r.TouchdownErrorMax = Math.Max(r.TouchdownErrorMax, err);
                        touchPos[foot] = j.Translation; drift[foot] = 0f; inStance[foot] = true; stanceFrames[foot] = 0;
                        // How the foot meets the ground and what the other leg is doing at that moment.
                        var fa = Vector3.TransformNormal(Vector3.UnitZ, j); fa.Normalize(); pitchSum += MathHelper.ToDegrees(MathF.Asin(Math.Clamp(-fa.Y, -1f, 1f)));
                        var oj = joints[foot == 0 ? ankleR : ankleL]; var heel = Vector3.Transform(footPoints[2], oj);
                        heelSum += FootReport.Cm(heel.Y - GroundAt(sc.Ground, heel.X, heel.Z));
                        int hk = foot == 0 ? hipR : hipL, kk = foot == 0 ? kneeR : kneeL, ak = foot == 0 ? ankleR : ankleL;
                        var thighDir = Vector3.Normalize(joints[kk].Translation - joints[hk].Translation); var shinDir = Vector3.Normalize(joints[ak].Translation - joints[kk].Translation);
                        kneeSum += MathHelper.ToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(thighDir, shinDir), -1f, 1f))); metricCount++;
                    }
                    if (planted && inStance[foot])
                    {
                        stanceFrames[foot]++;
                        var d = new Vector2(j.Translation.X - touchPos[foot].X, j.Translation.Z - touchPos[foot].Z).Length();       // the ankle is what is locked; a foot rolling onto its toe at toe-off is not sliding
                        drift[foot] = Math.Max(drift[foot], d);
                        if (stanceFrames[foot] > 3) r.FloatPlantedMax = Math.Max(r.FloatPlantedMax, Math.Max(0f, minAbove));
                    }
                    if (!planted && prevPlanted[foot] && inStance[foot])                // toe-off: the stance is over
                    {
                        driftSum += drift[foot]; driftCount++; r.StanceDriftMax = Math.Max(r.StanceDriftMax, drift[foot]); inStance[foot] = false;
                    }
                    prevPlanted[foot] = planted;
                }
            }
            { float lo = float.MaxValue, hi = float.MinValue; for (int f = Math.Max(10, (int)(WarmupSeconds / dt)); f < frames; f++) { lo = Math.Min(lo, hipsY[f] - GroundAt(sc.Ground, sc.XAt(f * dt), sc.ZAt(f * dt))); hi = Math.Max(hi, hipsY[f] - GroundAt(sc.Ground, sc.XAt(f * dt), sc.ZAt(f * dt))); } r.PelvisBob = hi - lo; }
            if (metricCount > 0) { r.TouchdownPitchMean = pitchSum / metricCount; r.TrailHeelLiftMean = heelSum / metricCount; r.TrailKneeFlexMean = kneeSum / metricCount; }
            r.TouchdownErrorMean = r.Touchdowns > 0 ? tdSum / r.Touchdowns : 0f;
            r.StanceDriftMean = driftCount > 0 ? driftSum / driftCount : 0f;
            r.BoneStretchMax = maxStretch;
            for (int f = Math.Max(10, (int)(WarmupSeconds / dt)); f < frames - 1; f++)
                r.PelvisAccelMax = Math.Max(r.PelvisAccelMax, MathF.Abs(hipsY[f + 1] - 2f * hipsY[f] + hipsY[f - 1]) / (dt * dt));
            return r;
        }

        /// <summary>Runs every scenario against one solver and returns the reports.</summary>
        public List<FootReport> RunAll(IFootSolver solver, float walkSpeed = 2.4f)
        {
            var list = new List<FootReport>();
            foreach (var sc in StandardScenarios(walkSpeed)) list.Add(Run(sc, solver));
            return list;
        }

        public static string Table(IEnumerable<FootReport> reports)
        {
            var sb = new StringBuilder(); sb.AppendLine(FootReport.Header());
            foreach (var r in reports) sb.AppendLine(r.ToString());
            return sb.ToString();
        }
    }
}
