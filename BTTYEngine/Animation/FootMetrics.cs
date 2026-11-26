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
    public sealed class ClipContacts
    {
        public const int Samples = 240;
        public float Cycle { get; private set; }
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

        public static ClipContacts Analyse(Skeleton rig, AnimationClip clip, float scale, string ankleLeft = "ankleL", string ankleRight = "ankleR")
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
            Mark(zl, c.Left); Mark(zr, c.Right);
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

    /// <summary>Something that corrects the feet (and says how high the body stands) after the animation has been evaluated. The harness measures one.</summary>
    public interface IFootSolver
    {
        string Name { get; }
        /// <summary>The body's height for the next frame, given its current height and the ground under it.</summary>
        float RootHeight(float current, float groundUnderRoot, float dt);
        void Apply(Pose pose, in Matrix root, IGroundProbe ground, float scale, Matrix[] scratch);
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

        public void Apply(Pose pose, in Matrix root, IGroundProbe ground, float scale, Matrix[] scratch)
        {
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
        public string Scenario, Solver;
        public int Frames, Touchdowns;
        public float GroundSpeed, NaturalSpeed;
        public float TouchdownErrorMean, TouchdownErrorMax;       // distance of the sole from the surface at touchdown
        public float StanceDriftMean, StanceDriftMax;             // how far a planted foot moves in the world
        public float PenetrationMax;                              // deepest any foot point goes below the surface
        public float FloatPlantedMax;                             // highest the whole foot hangs above the surface while it should be planted
        public float PelvisAccelMax;                              // world units per second squared
        public float BoneStretchMax;                              // largest change of a leg bone's length, as a fraction
        public int FramesPenetrating;                             // frames with any foot point more than 2 mm (human scale) below the surface

        /// <summary>World units to centimetres at human scale (the adult is about 2.9 units tall, so about 60 cm to the unit).</summary>
        public static float Cm(float units) => units * 60f;

        public static string Header() =>
            $"{"scenario",-26} {"solver",-18} {"td",3} {"td err cm",9} {"max",6} {"drift cm",8} {"max",6} {"pen cm",6} {"float cm",8} {"accel",7} {"stretch",7} {"speed",11}";

        public override string ToString() =>
            $"{Scenario,-26} {Solver,-18} {Touchdowns,3} {Cm(TouchdownErrorMean),9:0.0} {Cm(TouchdownErrorMax),6:0.0} {Cm(StanceDriftMean),8:0.0} {Cm(StanceDriftMax),6:0.0} " +
            $"{Cm(PenetrationMax),6:0.0} {Cm(FloatPlantedMax),8:0.0} {PelvisAccelMax,7:0} {BoneStretchMax * 100f,6:0.0}% {GroundSpeed,5:0.0}/{NaturalSpeed,4:0.0}";
    }

    /// <summary>One scripted walk for the harness: where, how fast and over what.</summary>
    public sealed class FootScenario
    {
        public string Name; public IGroundProbe Ground; public float StartX, Z, Speed, TimeScale = 1f, Seconds;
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
        public ClipContacts Contacts { get; }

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

        static float GroundAt(IGroundProbe g, float x, float z) => g.TryGround(x, z, 1e4f, -1e4f, out var h) ? h.Height : 0f;

        public FootReport Run(FootScenario sc, IFootSolver solver)
        {
            var rig = Rig; float scale = Scale, dt = Dt;
            var anim = new Animator(rig);
            var layer = anim.Add(new AnimLayer("walk", new ClipSource(Walk), LayerMode.Override, null, true) { BlendSeconds = 0f, TimeScale = sc.TimeScale });
            var pose = rig.NewPose(); var joints = new Matrix[rig.JointCount]; var scratch = new Matrix[rig.JointCount];
            int hips = rig.IndexOf("hips"), ankleL = rig.IndexOf("ankleL"), ankleR = rig.IndexOf("ankleR");
            int hipL = rig.IndexOf("hipL"), kneeL = rig.IndexOf("kneeL"), hipR = rig.IndexOf("hipR"), kneeR = rig.IndexOf("kneeR");
            rig.EvaluateJoints(rig.NewPose(), Matrix.Identity, scratch);
            float ankleRestRig = scratch[ankleL].Translation.Y;
            float restThigh = Vector3.Distance(scratch[hipL].Translation, scratch[kneeL].Translation), restShin = Vector3.Distance(scratch[kneeL].Translation, scratch[ankleL].Translation);

            // Points on the foot, in the ankle joint's own space (rig units; +Z is forward): under the ankle, at the toe tip and at the heel, all on the sole.
            var footPoints = new[] { new Vector3(0f, -ankleRestRig, 0f), new Vector3(0f, -ankleRestRig, 2.0f), new Vector3(0f, -ankleRestRig, -0.5f) };

            int frames = (int)MathF.Ceiling(sc.Seconds / dt);
            float rootY = GroundAt(sc.Ground, sc.StartX, sc.Z);
            var hipsY = new float[frames];
            var r = new FootReport { Scenario = sc.Name, Solver = solver.Name, Frames = frames, GroundSpeed = sc.Speed, NaturalSpeed = Contacts.NaturalSpeed * sc.TimeScale };

            bool[] prevPlanted = new bool[2]; var touchPos = new Vector3[2]; var drift = new float[2]; var inStance = new bool[2]; var stanceFrames = new int[2];
            float tdSum = 0f, driftSum = 0f; int driftCount = 0;
            float maxStretch = 0f;

            for (int f = 0; f < frames; f++)
            {
                float t = f * dt;
                float rootX = sc.StartX + sc.Speed * t;
                rootY = solver.RootHeight(rootY, GroundAt(sc.Ground, rootX, sc.Z), dt);
                var root = Matrix.CreateScale(scale) * Matrix.CreateRotationY(MathF.PI / 2f) * Matrix.CreateTranslation(rootX, rootY, sc.Z);   // faces +X
                anim.Update(dt); pose.Reset(); anim.Evaluate(pose);
                solver.Apply(pose, root, sc.Ground, scale, scratch);
                rig.EvaluateJoints(pose, root, joints);
                hipsY[f] = joints[hips].Translation.Y;

                // Leg bones must never change length (the solver may not stretch a leg to reach).
                foreach (var (h, k, a) in new[] { (hipL, kneeL, ankleL), (hipR, kneeR, ankleR) })
                {
                    float thigh = Vector3.Distance(joints[h].Translation, joints[k].Translation) / scale, shin = Vector3.Distance(joints[k].Translation, joints[a].Translation) / scale;
                    maxStretch = Math.Max(maxStretch, Math.Max(MathF.Abs(thigh - restThigh) / restThigh, MathF.Abs(shin - restShin) / restShin));
                }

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
                        if (above < 0f) r.PenetrationMax = Math.Max(r.PenetrationMax, -above);
                    }
                    if (minAbove < -0.002f / 0.6f) r.FramesPenetrating++;
                    float soleAbove = sole.Y - GroundAt(sc.Ground, sole.X, sole.Z);

                    bool planted = Contacts.Planted(foot == 0, layer.Time);
                    if (planted && !prevPlanted[foot])                                  // touchdown
                    {
                        r.Touchdowns++; float err = MathF.Abs(soleAbove); tdSum += err; r.TouchdownErrorMax = Math.Max(r.TouchdownErrorMax, err);
                        touchPos[foot] = sole; drift[foot] = 0f; inStance[foot] = true; stanceFrames[foot] = 0;
                    }
                    if (planted && inStance[foot])
                    {
                        stanceFrames[foot]++;
                        var d = new Vector2(sole.X - touchPos[foot].X, sole.Z - touchPos[foot].Z).Length();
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
            r.TouchdownErrorMean = r.Touchdowns > 0 ? tdSum / r.Touchdowns : 0f;
            r.StanceDriftMean = driftCount > 0 ? driftSum / driftCount : 0f;
            r.BoneStretchMax = maxStretch;
            for (int f = 10; f < frames - 1; f++)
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
