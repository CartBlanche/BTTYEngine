using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Stage S1 of the foot placement plan: plant and lock. While a foot carries weight (the clip's contact data) it is pinned where it landed, on the surface under
    /// it, with leg IK, so it does not slide while the body moves over it; the foot is held flat; the hips go to the height the planted feet and the clip's own leg
    /// bend ask for (a short critically damped spring, never beyond what the legs can reach, so no bone is ever stretched); the lock fades out just after toe-off and
    /// in just before touchdown so nothing pops; a swinging foot that would go into the ground is lifted. Landing prediction, reaching down a step and step snapping
    /// are S2 and S3. Needs the walk played at the clip's natural speed (<see cref="WantsSpeedMatch"/>) so the lock has little to correct.
    /// </summary>
    public sealed class FootLockSolver : IFootSolver
    {
        sealed class FootState { public bool Planted, HasLock; public Vector3 Lock; public float W, Strain; }

        readonly Skeleton _rig;
        readonly TwoBoneIk[] _leg = new TwoBoneIk[2];
        readonly int[] _hip = new int[2], _knee = new int[2], _ankle = new int[2];
        readonly int _hips;
        readonly float _ankleRestRig, _legLengthRig;
        readonly FootState[] _foot = { new FootState(), new FootState() };
        float _hipsY, _hipsV; bool _init;

        // Where on the foot the sole is tested, in the ankle's space in rig units (+Z forward): the toe tip and the heel.
        const float ToeRig = 2.0f, HeelRig = -0.5f;

        /// <summary>How fast the hips settle onto the height the feet ask for (seconds for half the distance).</summary>
        public float SpringHalfLife { get; set; } = 0.06f;
        /// <summary>The lock fades out over this long after toe-off, and in over this long before touchdown.</summary>
        public float ReleaseSeconds { get; set; } = 0.10f;
        public float AnticipateSeconds { get; set; } = 0.08f;
        /// <summary>How much of the leg's full length the solver will ask for (so the knee never locks straight).</summary>
        public float ReachMargin { get; set; } = 0.985f;
        /// <summary>How flat a swinging foot is held (1 is fully flat); a planted foot is always fully flat.</summary>
        public float SwingFlatten { get; set; } = 0.75f;
        /// <summary>A planted foot the leg cannot reach (within this distance, world units) is eased off the ground over StrainSeconds, as a real heel lifts, instead of being dragged.</summary>
        public float StrainTolerance { get; set; } = 0.012f;
        public float StrainSeconds { get; set; } = 0.08f;

        /// <summary>When set, receives one line per frame describing what the solver decided (for debugging and for the harness tests).</summary>
        public Action<string> Debug { get; set; }

        public string Name => "foot lock (S1)";
        public bool WantsSpeedMatch => true;

        public FootLockSolver(Skeleton rig)
        {
            _rig = rig;
            _hips = rig.IndexOf("hips");
            for (int f = 0; f < 2; f++)
            {
                string s = f == 0 ? "L" : "R";
                _hip[f] = rig.IndexOf("hip" + s); _knee[f] = rig.IndexOf("knee" + s); _ankle[f] = rig.IndexOf("ankle" + s);
                _leg[f] = new TwoBoneIk(rig, "hip" + s, "knee" + s, "ankle" + s);
            }
            var rest = new Matrix[rig.JointCount]; rig.EvaluateJoints(rig.NewPose(), Matrix.Identity, rest);
            _ankleRestRig = rest[_ankle[0]].Translation.Y;
            _legLengthRig = Vector3.Distance(rest[_hip[0]].Translation, rest[_knee[0]].Translation) + Vector3.Distance(rest[_knee[0]].Translation, rest[_ankle[0]].Translation);
        }

        public void Reset()
        {
            _init = false; _hipsV = 0f;
            foreach (var f in _foot) { f.Planted = false; f.HasLock = false; f.W = 0f; f.Strain = 0f; }
        }

        public float RootHeight(float current, float groundUnderRoot, float dt) => groundUnderRoot;

        static float GroundAt(IGroundProbe g, float x, float z) => g.TryGround(x, z, 1e4f, -1e4f, out var h) ? h.Height : 0f;

        static Quaternion RotationOf(Matrix m)
        {
            var x = new Vector3(m.M11, m.M12, m.M13); var y = new Vector3(m.M21, m.M22, m.M23); var z = new Vector3(m.M31, m.M32, m.M33);
            x.Normalize(); y.Normalize(); z.Normalize();
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
        }

        // A critically damped spring (the usual closed form): x eases to target without overshoot.
        static void Spring(ref float x, ref float v, float target, float halfLife, float dt)
        {
            float y = 4f * 0.693147f / (halfLife + 1e-5f) * 0.5f, j0 = x - target, j1 = v + j0 * y, e = MathF.Exp(-y * dt);
            x = e * (j0 + j1 * dt) + target; v = e * (v - j1 * y * dt);
        }

        public void Apply(Pose pose, in FootFrame frame, Matrix[] scratch)
        {
            var root = frame.Root; var ground = frame.Ground; float scale = frame.Scale, dt = frame.Dt;
            float restW = _ankleRestRig * scale, toeW = ToeRig * scale, heelW = HeelRig * scale, legLen = _legLengthRig * scale * ReachMargin;
            _rig.EvaluateJoints(pose, root, scratch);
            float hips0 = scratch[_hips].Translation.Y;
            var fwd = Vector3.TransformNormal(Vector3.UnitZ, root); fwd.Y = 0f; fwd.Normalize();

            var a0 = new Vector3[2]; var target = new Vector3[2]; var hipPos = new Vector3[2];
            for (int f = 0; f < 2; f++) { a0[f] = scratch[_ankle[f]].Translation; hipPos[f] = scratch[_hip[f]].Translation; }

            float Surface(Vector3 ankle) => Math.Max(GroundAt(ground, ankle.X, ankle.Z), Math.Max(GroundAt(ground, ankle.X + fwd.X * toeW, ankle.Z + fwd.Z * toeW), GroundAt(ground, ankle.X + fwd.X * heelW, ankle.Z + fwd.Z * heelW)));

            // 1. Which feet are planted, where they are locked, and how strongly the lock holds.
            for (int f = 0; f < 2; f++)
            {
                bool left = f == 0; var st = _foot[f];
                bool planted = frame.Contacts.Planted(left, frame.ClipTime);
                float until = frame.Contacts.SecondsToPlanted(left, frame.ClipTime) / frame.TimeScale, since = frame.Contacts.SecondsSincePlanted(left, frame.ClipTime) / frame.TimeScale;
                if (planted && (!st.Planted || !st.HasLock)) { st.Lock = new Vector3(a0[f].X, Surface(a0[f]) + restW, a0[f].Z); st.HasLock = true; st.Strain = 0f; }      // touchdown: pin it where it landed, on the highest surface under the foot
                st.Planted = planted;
                float release = st.HasLock ? Math.Clamp(1f - since / ReleaseSeconds, 0f, 1f) : 0f, anticipate = Math.Clamp(1f - until / AnticipateSeconds, 0f, 1f);
                st.W = (planted ? 1f : Math.Max(release, anticipate)) * (1f - st.Strain);
                bool anticipating = !planted && anticipate > release;
                target[f] = anticipating || !st.HasLock ? new Vector3(a0[f].X, Surface(a0[f]) + restW, a0[f].Z) : st.Lock;
            }

            // 2. The hips: the height at which the planted legs keep the bend the clip gave them, never so high that a planted leg would have to stretch. A foot whose
            // lock is fading (just left the ground, or about to land) counts for less, and its reach limit is relaxed, so it cannot drag the body about.
            float num = 0f, den = 0f, cap = float.MaxValue;
            for (int f = 0; f < 2; f++)
            {
                var st = _foot[f]; if (st.W <= 0.001f) continue;
                float wt = st.W * st.W;
                num += wt * (target[f].Y + (hips0 - a0[f].Y)); den += wt;
                float capLen = legLen * 0.99f;                                  // a hair shorter than the slide limit below, so the cap never makes the lock slide
                float dxz = Math.Min(new Vector2(target[f].X - hipPos[f].X, target[f].Z - hipPos[f].Z).Length(), capLen * 0.9f);
                float capF = target[f].Y + MathF.Sqrt(capLen * capLen - dxz * dxz) + (hips0 - hipPos[f].Y);
                cap = Math.Min(cap, capF + (1f - st.W) * 0.6f);
            }
            float hipsTarget = den > 0.001f ? Math.Min(num / den, cap) : (_init ? _hipsY : hips0);
            if (!_init) { _hipsY = hipsTarget; _hipsV = 0f; _init = true; }
            else Spring(ref _hipsY, ref _hipsV, hipsTarget, SpringHalfLife, dt);
            if (den > 0.001f && _hipsY > cap) { _hipsY = cap; _hipsV = Math.Min(_hipsV, 0f); }
            pose.RootTranslation += new Vector3(0f, (_hipsY - hips0) / scale, 0f);

            // 3. The legs: reach each locked foot (blended in by the lock's strength), then lay the foot flat. A swinging foot is laid mostly flat too: the clip never
            // turns the ankle, so left alone the foot would pitch toe-down with the leg and dig into the ground.
            _rig.EvaluateJoints(pose, root, scratch);
            var rootRot = RotationOf(root);
            for (int f = 0; f < 2; f++)
            {
                var st = _foot[f];
                if (st.W > 0.001f)
                {
                    var hp = scratch[_hip[f]].Translation;
                    var to3 = target[f] - hp; float reach = legLen;      // a lock out of reach (the body has outrun it, or the stairs are too steep for it) slides back to what the leg can do; the leg is never stretched
                    if (to3.Length() > reach) { target[f] = hp + Vector3.Normalize(to3) * reach; if (st.Planted) st.Lock = target[f]; }
                    var pole = hp + fwd * (3f * scale) + new Vector3(0f, -0.3f * scale, 0f);
                    _leg[f].Solve(pose, root, target[f], pole, st.W, scratch);
                    _rig.EvaluateJoints(pose, root, scratch);
                    if (st.Planted && st.W > 0.5f)
                    {
                        // Could the leg get there? If the joint limits stop it, ease the lock off (it takes effect from the next frame).
                        float miss = Vector3.Distance(scratch[_ankle[f]].Translation, target[f]);
                        st.Strain = miss > StrainTolerance ? Math.Min(1f, st.Strain + dt / StrainSeconds) : Math.Max(0f, st.Strain - dt / 0.2f);
                    }
                }
                var parentWorld = RotationOf(scratch[_knee[f]]);
                var flat = Quaternion.Normalize(Quaternion.Concatenate(rootRot, Quaternion.Inverse(parentWorld)));
                var lim = _rig.Joints[_ankle[f]].Limits; if (lim != null) flat = lim.Clamp(flat);
                pose.Rotations[_ankle[f]] = Quaternion.Normalize(Quaternion.Slerp(pose.Rotations[_ankle[f]], flat, Math.Max(st.W, SwingFlatten)));
            }

            // 4. A foot must not go into the ground: if any point of a sole is below the surface, lift the ankle by that much and lay the foot flat again (lifting changes the
            // leg's angle and so the foot's pitch), and look again. The swing's proper clearance, which avoids needing this, is S2.
            for (int f = 0; f < 2; f++)
                for (int pass = 0; pass < 4; pass++)
                {
                    _rig.EvaluateJoints(pose, root, scratch);
                    var j = scratch[_ankle[f]]; float need = 0f;
                    foreach (var p in new[] { new Vector3(0f, -_ankleRestRig, 0f), new Vector3(0f, -_ankleRestRig, ToeRig), new Vector3(0f, -_ankleRestRig, HeelRig) })
                    {
                        var w = Vector3.Transform(p, j); need = Math.Max(need, GroundAt(ground, w.X, w.Z) - w.Y);
                    }
                    if (need <= 0.0005f) break;
                    var pole = scratch[_hip[f]].Translation + fwd * (3f * scale) + new Vector3(0f, -0.3f * scale, 0f);
                    _leg[f].Solve(pose, root, j.Translation + new Vector3(0f, need + 0.002f, 0f), pole, 1f, scratch);
                    _rig.EvaluateJoints(pose, root, scratch);
                    var parentWorld = RotationOf(scratch[_knee[f]]);
                    var flat = Quaternion.Normalize(Quaternion.Concatenate(rootRot, Quaternion.Inverse(parentWorld)));
                    var lim = _rig.Joints[_ankle[f]].Limits; if (lim != null) flat = lim.Clamp(flat);
                    pose.Rotations[_ankle[f]] = Quaternion.Normalize(Quaternion.Slerp(pose.Rotations[_ankle[f]], flat, Math.Max(_foot[f].W, SwingFlatten)));
                }

            if (Debug != null)
            {
                _rig.EvaluateJoints(pose, root, scratch);
                var parts = new System.Text.StringBuilder($"hips0 {hips0:0.000} target {hipsTarget:0.000} now {_hipsY:0.000}");
                for (int f = 0; f < 2; f++)
                {
                    var a = scratch[_ankle[f]]; var rot = RotationOf(a); var rr = RotationOf(root);
                    float tilt = MathHelper.ToDegrees(2f * MathF.Acos(Math.Min(1f, MathF.Abs(Quaternion.Dot(rot, rr)))));
                    parts.Append($" | {(f == 0 ? 'L' : 'R')} pl {(_foot[f].Planted ? 1 : 0)} w {_foot[f].W:0.00} err {Vector3.Distance(a.Translation, target[f]) * 60f:0.0}cm tilt {tilt:0.0}deg");
                }
                Debug(parts.ToString());
            }
        }
    }
}
