using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Stage S2 of the foot placement plan: stepping. It keeps S1's plant and lock (a planted foot stays where it landed) and adds what a staircase asks of a walk:
    /// <b>landing prediction</b> (for a swinging foot it samples the clip at the moment of the next touchdown, carries the body there at its current velocity and probes
    /// the surface under that spot); <b>the hips lead the step</b> (the hips head for the height the landing will need, over the last 0.3 s, instead of reacting after
    /// the foot has landed); <b>clearance</b> (a swinging foot is lifted over any edge a short way ahead of its toe); and, stepping down, a <b>toes-down pitch</b> in
    /// proportion to the drop, so the foot goes past the edge and points at the step below. The moving contact point (heel strike, toe-first landings and the heel roll)
    /// is the second half of this stage.
    /// </summary>
    /// <summary>Where a person's feet end when they stop on stairs.</summary>
    public enum StopStyle { OneFootPerStep, FeetTogether }

    public sealed class FootStepSolver : IFootSolver
    {
        sealed class FootState
        {
            public float LiftPrev, StopHeel, BaseSurface; public Vector3 LastAnkle; public bool Planted, HasLock, HasLanding, HadLanding, TooBig; public float Raise, HeelPitch, SwingPitch, LandPitch, Since; public float HipToAnkle; public float LockRun, LandRun, PrevLandRun; public Vector2 PrevLandCentre; public Vector2 LockCentre, LandCentre, RawCentre; public float PrevLandSurface; public Vector3 PrevLanding; public Vector3 Lock, Landing; public float HoldW, DesireNow, W, Strain, Vert1, LockSurface, LandSurface, CapLand, Beta, Until = float.PositiveInfinity;
        }

        readonly Skeleton _rig;
        readonly TwoBoneIk[] _leg = new TwoBoneIk[2];
        readonly int[] _hip = new int[2], _knee = new int[2], _ankle = new int[2];
        readonly int _hips;
        readonly float _ankleRestRig, _legLengthRig;
        readonly FootState[] _foot = { new FootState(), new FootState() };
        readonly Pose _tmpPose; readonly Matrix[] _tmpJoints;
        float _hipsY, _hipsV, _tgtY, _tgtV; bool _init;

        // The stop pose: when the walk stops on stairs, a step still in the air is completed, and then (by the stairs' style) the trailing foot may join the lead foot's tread.
        sealed class Settle { public bool Active; public Vector3 Start, Goal; public float GoalSurface, T, Dur; public bool Up; }
        readonly Settle[] _settle = { new Settle(), new Settle() };
        string _dbg = ""; bool _wasWalking, _stopDone, _dirSet, _dirUp;          // _dirUp: the last step that changed height went up

        const float ToeRig = 2.0f, HeelRig = -0.5f;

        /// <summary>The hips start heading for the landing height this long before touchdown.</summary>
        public float LeadSeconds { get; set; } = 0.45f;
        public float SpringHalfLife { get; set; } = 0.03f;
        public float TargetHalfLife { get; set; } = 0.07f;
        public float ReleaseSeconds { get; set; } = 0.10f;
        public float AnticipateSeconds { get; set; } = 0.10f;
        /// <summary>The heel comes off in the last moments of a stance: the ankle rises by this much (world units) and the foot pitches this far (degrees) about the toes, which gives the rear leg the reach to push the body up a step.</summary>
        public float HeelOffRise { get; set; } = 0.15f;
        public float HeelOffPitch { get; set; } = 25f;
        public float HeelOffSeconds { get; set; } = 0.15f;
        /// <summary>After a toes-first landing the heel rolls down to the ground over this long.</summary>
        public float HeelRollSeconds { get; set; } = 0.10f;
        /// <summary>The most toes-down a landing is allowed to start from (degrees).</summary>
        public float MaxLandPitch { get; set; } = 40f;
        /// <summary>The hips never go lower above the supporting ankle than this fraction of the leg's length (a leg folded more than that is a squat, not a step), so the biggest
        /// drop a leg can step down is about <c>(1 - MinHipFraction)</c> of its length. When a landing needs more, <see cref="StepTooLarge"/> is set and the foot reaches as far as it can.</summary>
        public float MinHipFraction { get; set; } = 0.45f;
        /// <summary>True while the next landing is lower (or higher) than the leg can reach with the hips at their lowest: the game can slow down, refuse the stairs or play a climbing-down clip.</summary>
        public bool StepTooLarge { get; private set; }
        /// <summary>How many frames <see cref="StepTooLarge"/> has been true since the last <see cref="Reset"/> (for tests and tuning).</summary>
        public int StepTooLargeFrames { get; private set; }
        /// <summary>The largest rise or drop (world units) one step can make for this rig, at <paramref name="scale"/>: the same reach test the stepping uses.</summary>
        public float MaxStep(float scale) => (1f - MinHipFraction) * _legLengthRig * scale * ReachMargin;
        /// <summary>Move each landing off a nosing (and with <see cref="CentreTreads"/> to the centre of its tread) instead of wherever the stride falls. Experimental and off by default:
        /// it helped the foot that straddled a nosing going up but made the hips bob and the feet drift (see the stairs plan), so it waits for the approach logic. The landing target moves by at most <see cref="MaxSnap"/> along the direction of travel.</summary>
        public bool SnapToTread { get; set; }
        /// <summary>Landings are moved off a nosing (going up) when asked for with <see cref="SnapToTread"/>, and always with the approach adjustment, which is built for it (its landing mark is on the first tread).</summary>
        bool Snapping => SnapToTread || ApproachAdjust;
        /// <summary>Inside this long before touchdown the landing target is frozen, so a prediction that wobbles across a nosing cannot send the foot to another tread.</summary>
        public float FreezeSeconds { get; set; } = 0.25f;
        /// <summary>Snapping is only trusted going up or level for now: going down it makes the next landing too far for the leg and the hips have to jump (see the stairs plan).</summary>
        /// <summary>Also pull each landing to the centre of its tread, one foot per tread (off by default: it made the hips bob and the feet drift, see the stairs plan); without it a landing is only moved off a nosing.</summary>
        public bool CentreTreads { get; set; }
        /// <summary>With <see cref="SnapAscendingOnly"/>: a landing is moved off a nosing only when it is at least this much higher than the supporting foot's surface (going up; a descent and level ground are left alone).</summary>
        public float SnapMinRise { get; set; } = 0.1f;
        public bool SnapAscendingOnly { get; set; } = true;
        public float MaxSnap { get; set; } = 0.35f;
        public float ReachMargin { get; set; } = 0.985f;
        public float SwingFlatten { get; set; } = 0.75f;
        public float StrainTolerance { get; set; } = 0.012f;
        public float StrainSeconds { get; set; } = 0.08f;
        /// <summary>How far ahead of the toe (world units) a swinging foot looks for an edge to clear, and by how much it clears it.</summary>
        /// <summary>Whether stopping on stairs finishes the step in the air and settles the feet (see <see cref="StopUp"/> and <see cref="StopDown"/>). Works with the approach adjustment or tread snapping.</summary>
        public bool StopPose { get; set; } = true;
        /// <summary>Where the feet end when the walk stops partway up and partway down: one foot on each step, or both on the same step.</summary>
        public StopStyle StopUp { get; set; } = StopStyle.OneFootPerStep;
        public StopStyle StopDown { get; set; } = StopStyle.FeetTogether;
        /// <summary>Seconds a settling step takes, and the smallest height difference between two feet that counts as being on different steps.</summary>
        public float SettleSeconds { get; set; } = 0.4f;
        public float StopMinStep { get; set; } = 0.1f;
        /// <summary>The rear foot goes up on its toes when stopped on the way up with the hips this far ahead of it (a fraction of the leg's length).</summary>
        public float StopHeelBehind { get; set; } = 0.35f;
        public float StopBalanceTarget { get; set; } = 0.15f;
        /// <summary>How far ahead of the hips a foot may be placed when stopping, as a fraction of the leg's length.</summary>
        public float StopReach { get; set; } = 0.4f;
        /// <summary>A step in the air is not completed when no hip height lets both legs reach (each leg counted as this fraction of its length).</summary>
        public float StopMaxReach { get; set; } = 1.05f;
        /// <summary>True when the walk has stopped and both feet are down on the same step: standing on stairs like that is standing on the flat, so the body needs no lean.</summary>
        public bool FeetOnOneStep => Stopped && !_settle[0].Active && !_settle[1].Active && _foot[0].Planted && _foot[1].Planted && _foot[0].HasLock && _foot[1].HasLock && MathF.Abs(_foot[0].BaseSurface - _foot[1].BaseSurface) < StopMinStep;
        /// <summary>True from the moment the walk stops until it starts again.</summary>
        public bool Stopped { get; private set; }
        /// <summary>How fast the clearance lift of a swinging foot may fall, in units a second (it rises at once).</summary>
        public float LiftFallSpeed { get; set; } = 2.5f;
        /// <summary>With the approach adjustment or tread snapping: a planted foot is lowered until its lowest point rests on the surface (by at most <see cref="MaxLand"/>).</summary>
        public bool LandOnGround { get; set; } = true;
        public float MaxLand { get; set; } = 0.3f;
        public float LookAhead { get; set; } = 0.60f;
        public float ClearanceSlope { get; set; } = 1.2f;
        public float ClearanceMargin { get; set; } = 0.012f;
        /// <summary>Toes-down pitch for a drop of half a unit (degrees), reached over the last quarter second before landing.</summary>
        public float DescentPitchDegrees { get; set; } = 38f;
        /// <summary>When set, receives a line per frame (debugging and tests).</summary>
        public Action<string> Debug { get; set; }

        /// <summary>Bring the first touchdown near the first riser (or the first drop) onto a mark by nudging the clip's playback rate over the last strides, so the stepping starts in
        /// phase. Off by default; the host multiplies its playback rate by <see cref="RateScale"/> each frame.</summary>
        public bool ApproachAdjust { get; set; }
        /// <summary>Where the ankle should land relative to the first riser (along the direction of travel, world units) when going up and when going down, and the largest nudge to the rate.</summary>
        public float ApproachMarkUp { get; set; } = 0.35f;
        public float ApproachMarkDown { get; set; } = 0.27f;
        public float ApproachMaxScale { get; set; } = 0.25f;
        public float RateScale { get; private set; } = 1f;
        float _rateTarget = 1f;

        public string Name => "foot step (S2)";
        public bool WantsSpeedMatch => true;

        public FootStepSolver(Skeleton rig)
        {
            _rig = rig; _hips = rig.IndexOf("hips");
            for (int f = 0; f < 2; f++)
            {
                string s = f == 0 ? "L" : "R";
                _hip[f] = rig.IndexOf("hip" + s); _knee[f] = rig.IndexOf("knee" + s); _ankle[f] = rig.IndexOf("ankle" + s);
                _leg[f] = new TwoBoneIk(rig, "hip" + s, "knee" + s, "ankle" + s);
            }
            var rest = new Matrix[rig.JointCount]; rig.EvaluateJoints(rig.NewPose(), Matrix.Identity, rest);
            _ankleRestRig = rest[_ankle[0]].Translation.Y;
            _legLengthRig = Vector3.Distance(rest[_hip[0]].Translation, rest[_knee[0]].Translation) + Vector3.Distance(rest[_knee[0]].Translation, rest[_ankle[0]].Translation);
            _tmpPose = rig.NewPose(); _tmpJoints = new Matrix[rig.JointCount];
        }

        public void Reset()
        {
            _init = false; _hipsV = 0f; RateScale = 1f; _rateTarget = 1f; StepTooLargeFrames = 0; StepTooLarge = false;
            _settle[0].Active = false; _settle[1].Active = false; _wasWalking = false; _stopDone = false; _dirSet = false;
            foreach (var f in _foot) { f.Planted = false; f.HasLock = false; f.HasLanding = false; f.W = 0f; f.Strain = 0f; f.Until = float.PositiveInfinity; }
        }

        public float RootHeight(float current, float groundUnderRoot, float dt) => groundUnderRoot;

        static float GroundAt(IGroundProbe g, float x, float z) => g.TryGround(x, z, 1e4f, -1e4f, out var h) ? h.Height : 0f;
        // The approach: before the first riser (or drop) the clip arrives at the stairs in whatever phase it happens to be in, and the sweep shows that decides how clean the whole
        // staircase is. Here the landing that will fall nearest the edge is predicted (the swinging foot's landing, then one stride further on each), and the playback rate is nudged so
        // it falls on the mark.
        void UpdateApproach(in FootFrame frame, IGroundProbe ground, Vector3 fwd, Vector3 vel)
        {
            _rateTarget = 1f;
            float cycle = frame.Contacts.CycleSeconds, speed = new Vector2(vel.X, vel.Z).Length();
            FootState sw = null, sup = null;
            for (int f = 0; f < 2; f++) { var st = _foot[f]; if (!st.Planted && st.HasLanding && (sw == null || st.Until < sw.Until)) { sw = st; sup = _foot[1 - f]; } }
            if (ApproachAdjust && cycle > 0.1f && speed > 0.3f && sw != null && sup.Planted && sup.HasLock)
            {
                float hs = sup.LockSurface; float sx = sup.Lock.X, sz = sup.Lock.Z;
                bool onApproach = true;
                for (float d = 0.05f; d <= 1.6f; d += 0.05f) if (MathF.Abs(GroundAt(ground, sx - fwd.X * d, sz - fwd.Z * d) - hs) > 0.08f) { onApproach = false; break; }       // the flat before the stairs, not the stairs
                float edge = -1f; float edgeH = hs;
                if (onApproach) for (float d = 0.05f; d <= 6f; d += 0.05f) { float h = GroundAt(ground, sx + fwd.X * d, sz + fwd.Z * d); if (MathF.Abs(h - hs) > 0.08f) { edge = d; edgeH = h; break; } }
                if (edge > 0f)
                {
                    float mark = edgeH > hs ? ApproachMarkUp : ApproachMarkDown;
                    float rate = Math.Max(0.1f, frame.TimeScale);
                    float s0 = (sw.Landing.X - sx) * fwd.X + (sw.Landing.Z - sz) * fwd.Z;                // the swinging foot's landing, along the way, from the supporting foot
                    float stepSeconds = cycle * 0.5f / rate, S = speed * stepSeconds;                    // one landing to the next
                    // The landing that will meet the edge: the first one that lands beyond (the mark less half a stride).
                    int kk = 0; while (kk < 8 && s0 + kk * S - edge < mark - S * 0.5f) kk++;
                    float e = s0 + kk * S - edge - mark;                                                  // how far past the mark it would land (negative: short of it)
                    float clipLeft = sw.Until * rate + kk * cycle * 0.5f;                                 // clip seconds until that landing
                    float tNow = clipLeft / rate, tNew = Math.Max(0.05f, tNow - e / speed);
                    if (MathF.Abs(e) > 0.02f) _rateTarget = Math.Clamp(clipLeft / tNew / rate, 1f - ApproachMaxScale, 1f + ApproachMaxScale);
                }
            }
            RateScale += (_rateTarget - RateScale) * Math.Min(1f, frame.Dt / 0.12f);
        }

        static float Mathf(float a, float b, float t) => a + (b - a) * t;
        /// <summary>Finds the flat run of ground (within 2 cm of the height under the point) along <paramref name="fwd"/> that contains the point, and the point at its centre.
        /// False if the run is too short for a foot or has no end within the search (flat ground), in which case nothing is snapped.</summary>
        bool TreadCentre(IGroundProbe g, float x, float z, Vector3 fwd, float footLen, out float cx, out float cz, out float height, out float run)
        {
            cx = x; cz = z; height = GroundAt(g, x, z); run = 0f;
            const float Step = 0.03f, Scan = 0.9f; float back = 0f, front = 0f; bool backEnd = false, frontEnd = false;
            for (float d = Step; d <= Scan; d += Step) { if (MathF.Abs(GroundAt(g, x - fwd.X * d, z - fwd.Z * d) - height) > 0.02f) { backEnd = true; break; } back = d; }
            for (float d = Step; d <= Scan; d += Step) { if (MathF.Abs(GroundAt(g, x + fwd.X * d, z + fwd.Z * d) - height) > 0.02f) { frontEnd = true; break; } front = d; }
            if (!backEnd && !frontEnd) return false;                                   // open ground both ways: nothing to avoid
            float half = footLen * 0.5f + 0.03f;
            float lo = backEnd ? half - back : float.NegativeInfinity, hi = frontEnd ? front - half : float.PositiveInfinity;     // where the foot's centre may be, along fwd, from the point
            if (lo > hi) return false;                                                 // too short for a foot (fine stairs): it will straddle, whatever is done
            float off = backEnd && frontEnd && CentreTreads ? (lo + hi) * 0.5f : Math.Clamp(0f, lo, hi);        // CentreTreads: a closed run's centre; otherwise only move off the edge
            off = Math.Clamp(off, -MaxSnap, MaxSnap);
            if (backEnd && frontEnd) run = back + front;
            if (MathF.Abs(off) < 0.005f && run == 0f) return false;
            cx = x + fwd.X * off; cz = z + fwd.Z * off; return true;
        }
        static float Smooth(float t) { t = Math.Clamp(t, 0f, 1f); return t * t * (3f - 2f * t); }

        static Quaternion RotationOf(Matrix m)
        {
            var x = new Vector3(m.M11, m.M12, m.M13); var y = new Vector3(m.M21, m.M22, m.M23); var z = new Vector3(m.M31, m.M32, m.M33);
            x.Normalize(); y.Normalize(); z.Normalize();
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
        }

        static void Spring(ref float x, ref float v, float target, float halfLife, float dt)
        {
            float y = 4f * 0.693147f / (halfLife + 1e-5f) * 0.5f, j0 = x - target, j1 = v + j0 * y, e = MathF.Exp(-y * dt);
            x = e * (j0 + j1 * dt) + target; v = e * (v - j1 * y * dt);
        }

        /// <summary>A one-line description of each foot (for traces): planted, the surface it stands on, its lock, and whether it is settling.</summary>
        public string Describe() => $"L[{(_foot[0].Planted ? "P" : "-")}{(_settle[0].Active ? "S" : "-")} surf {_foot[0].LockSurface:0.00} x {_foot[0].Lock.X:0.00}] R[{(_foot[1].Planted ? "P" : "-")}{(_settle[1].Active ? "S" : "-")} surf {_foot[1].LockSurface:0.00} x {_foot[1].Lock.X:0.00}] {_dbg} stopped {Stopped} done {_stopDone} dirSet {_dirSet} up {_dirUp}";

        void StartSettle(int f, Vector3 goalAnkle, float goalSurface, bool up)
        {
            var sl = _settle[f]; sl.Active = true; sl.Start = _foot[f].LastAnkle; sl.Goal = goalAnkle; sl.GoalSurface = goalSurface; sl.T = 0f; sl.Dur = SettleSeconds; sl.Up = up;
            _foot[f].Planted = false;
        }

        void UpdateStop(in FootFrame frame, Vector3 fwd, Vector3[] hipPos, float restW, Func<float, float, float> surface)
        {
            bool walking = frame.Contacts.CycleSeconds > 0.1f;
            Stopped = !walking;
            if (walking) { _settle[0].Active = false; _settle[1].Active = false; _wasWalking = true; _stopDone = false; return; }
            for (int f = 0; f < 2; f++) if (_foot[f].HasLock) _foot[f].BaseSurface = GroundAt(frame.Ground, _foot[f].Lock.X, _foot[f].Lock.Z);       // what each foot's ankle stands over
            if (!StopPose || !(SnapToTread || ApproachAdjust)) { _wasWalking = false; return; }
            for (int f = 0; f < 2; f++)
            {
                var sl = _settle[f]; if (!sl.Active) continue;
                sl.T += frame.Dt;
                if (sl.T >= sl.Dur)
                {
                    var st = _foot[f]; sl.Active = false; st.Lock = new Vector3(sl.Goal.X, sl.GoalSurface + restW, sl.Goal.Z); st.LockSurface = sl.GoalSurface; st.HasLock = true; st.Planted = true;
                    st.Raise = 0f; st.HeelPitch = 0f; st.LandPitch = 0f; st.Strain = 0f; st.HasLanding = false; st.Since = 1f;
                }
            }
            if (_settle[0].Active || _settle[1].Active) return;
            if (_wasWalking)
            {
                // The stop frame. A step in the air is finished where it was going, if that is a different step from the one the other foot stands on.
                _wasWalking = false;
                for (int f = 0; f < 2; f++)
                {
                    var st = _foot[f]; var sup = _foot[1 - f];
                    if (st.Planted || !st.HasLanding || !sup.Planted || !sup.HasLock) continue;
                    if (MathF.Abs(st.LandSurface - sup.LockSurface) < StopMinStep) continue;
                    // The step was predicted for a body still moving; the body has stopped, so bring the foot back along the tread until it is no further ahead of the hips than a person
                    // stands (it stays on the same step).
                    var goal = st.Landing; var hipMid = hipPos[f]; float maxAhead = StopReach * _legLengthRig * frame.Scale;
                    float Dist(Vector3 q) => new Vector2(q.X - hipMid.X, q.Z - hipMid.Z).Length();
                    float ahead = Dist(goal);
                    for (float back = 0.04f; ahead > maxAhead && back < 1.2f; back += 0.04f)
                    {
                        float gx = st.Landing.X - fwd.X * back, gz = st.Landing.Z - fwd.Z * back;
                        float toe = ToeRig * frame.Scale, heel = HeelRig * frame.Scale;
                        if (MathF.Abs(GroundAt(frame.Ground, gx, gz) - st.LandSurface) > 0.03f || MathF.Abs(GroundAt(frame.Ground, gx + fwd.X * toe, gz + fwd.Z * toe) - st.LandSurface) > 0.03f
                            || MathF.Abs(GroundAt(frame.Ground, gx + fwd.X * heel, gz + fwd.Z * heel) - st.LandSurface) > 0.03f) break;
                        goal = new Vector3(gx, st.Landing.Y, gz); ahead = Dist(goal);
                    }
                    // Can a standing body hold both feet? The hips would have to be at a height both legs reach from where they are (a leg bent at the knee is shorter).
                    {
                        float reachLen = StopMaxReach * _legLengthRig * frame.Scale, dxs = new Vector2(sup.Lock.X - hipMid.X, sup.Lock.Z - hipMid.Z).Length(), dxg = Dist(goal);
                        float a1 = MathF.Sqrt(Math.Max(0f, reachLen * reachLen - dxs * dxs)), a2 = MathF.Sqrt(Math.Max(0f, reachLen * reachLen - dxg * dxg));
                        float lo = Math.Max(sup.Lock.Y - a1, goal.Y - a2), hi = Math.Min(sup.Lock.Y + a1, goal.Y + a2), minH = Math.Max(sup.Lock.Y, goal.Y) + MinHipFraction * _legLengthRig * frame.Scale;
                        if (dxs > reachLen || dxg > reachLen || lo > hi || hi < minH) continue;
                    }
                    StartSettle(f, goal, st.LandSurface, st.LandSurface > sup.LockSurface);
                    return;
                }
            }
            if (_stopDone) return;
            if (!_foot[0].Planted || !_foot[1].Planted || !_foot[0].HasLock || !_foot[1].HasLock) return;
            // A foot locked while walking may straddle a nosing (toe over the riser, the lock at the higher surface): standing, it is moved onto one step before anything else.
            for (int f = 0; f < 2; f++)
            {
                var st = _foot[f]; float toe = ToeRig * frame.Scale, heel = HeelRig * frame.Scale, x = st.Lock.X, z = st.Lock.Z;
                float s0 = GroundAt(frame.Ground, x, z), s1 = GroundAt(frame.Ground, x + fwd.X * toe, z + fwd.Z * toe), s2 = GroundAt(frame.Ground, x + fwd.X * heel, z + fwd.Z * heel);
                if (MathF.Abs(s0 - s1) < 0.03f && MathF.Abs(s0 - s2) < 0.03f) continue;
                for (float d = 0.04f; d <= 0.7f; d += 0.04f)
                    foreach (float sign in new[] { -1f, 1f })
                    {
                        float gx = x + fwd.X * d * sign, gz = z + fwd.Z * d * sign;
                        float g0 = GroundAt(frame.Ground, gx, gz);
                        if (MathF.Abs(g0 - GroundAt(frame.Ground, gx + fwd.X * toe, gz + fwd.Z * toe)) > 0.03f || MathF.Abs(g0 - GroundAt(frame.Ground, gx + fwd.X * heel, gz + fwd.Z * heel)) > 0.03f) continue;
                        _foot[f].LastAnkle = new Vector3(x, st.Lock.Y, z); StartSettle(f, new Vector3(gx, g0 + restW, gz), g0, g0 > st.LockSurface); return;
                    }
            }
            _stopDone = true;
            // Both feet down: by the stairs' style the trailing foot joins the lead foot's step (feet together) or stays on its own.
            int lead = Vector3.Dot(_foot[0].Lock, fwd) >= Vector3.Dot(_foot[1].Lock, fwd) ? 0 : 1, trail = 1 - lead;
            float diff = _foot[lead].LockSurface - _foot[trail].LockSurface;
            if (MathF.Abs(diff) < StopMinStep) return;
            bool up = _dirSet ? _dirUp : diff > 0f;
            bool together = (up ? StopUp : StopDown) == StopStyle.FeetTogether;
            if (!together)
            {
                // One foot per step: but never more than one step apart. Two steps apart (a long stride, stopped in the middle of it) leaves the legs folded and the hips sunk, so the far
                // foot is brought to the step behind the other.
                lead = (_foot[0].LockSurface > _foot[1].LockSurface) == up ? 0 : 1; trail = 1 - lead;
                var L = _foot[lead]; var gd = frame.Ground; float edge = -1f, hb = L.LockSurface;
                for (float d = 0.04f; d <= 1.6f; d += 0.04f) { float h = GroundAt(gd, L.Lock.X - fwd.X * d, L.Lock.Z - fwd.Z * d); if (MathF.Abs(h - L.LockSurface) > 0.03f) { edge = d; hb = h; break; } }
                if (edge < 0f || MathF.Abs(L.LockSurface - hb) < StopMinStep || MathF.Abs(_foot[trail].LockSurface - L.LockSurface) < MathF.Abs(L.LockSurface - hb) * 1.5f) return;
                var perp1 = new Vector3(fwd.Z, 0f, -fwd.X); float hw1 = new Vector2(hipPos[0].X - hipPos[1].X, hipPos[0].Z - hipPos[1].Z).Length();
                float lat1 = Vector3.Dot(_foot[trail].Lock - L.Lock, perp1); lat1 = (lat1 == 0f ? (trail == 0 ? 1f : -1f) : MathF.Sign(lat1)) * Math.Max(hw1, 0.01f);
                float toe1 = ToeRig * frame.Scale, heel1 = HeelRig * frame.Scale;
                for (float d = edge + 0.1f; d <= edge + 0.9f; d += 0.04f)
                {
                    float gx = L.Lock.X - fwd.X * d + perp1.X * lat1, gz = L.Lock.Z - fwd.Z * d + perp1.Z * lat1;
                    if (MathF.Abs(GroundAt(gd, gx, gz) - hb) > 0.03f || MathF.Abs(GroundAt(gd, gx + fwd.X * toe1, gz + fwd.Z * toe1) - hb) > 0.03f || MathF.Abs(GroundAt(gd, gx + fwd.X * heel1, gz + fwd.Z * heel1) - hb) > 0.03f) continue;
                    StartSettle(trail, new Vector3(gx, hb + restW, gz), hb, up); return;
                }
                return;
            }
            // Feet together means the one on the near side of the travel joins the other: going down the upper foot steps down to the lower; going up the lower steps up to the upper.
            lead = (_foot[0].LockSurface > _foot[1].LockSurface) == up ? 0 : 1; trail = 1 - lead;
            var perp = new Vector3(fwd.Z, 0f, -fwd.X); float hipWidth = new Vector2(hipPos[0].X - hipPos[1].X, hipPos[0].Z - hipPos[1].Z).Length();
            float lat = Vector3.Dot(_foot[trail].Lock - _foot[lead].Lock, perp); lat = (lat == 0f ? (trail == 0 ? 1f : -1f) : MathF.Sign(lat)) * Math.Max(hipWidth, 0.01f);
            var g = _foot[lead].Lock + perp * lat; float gs = _foot[lead].LockSurface;
            // Beside the lead foot, but wholly on the same step: at an angle the sideways offset can cross a riser, so slide along the way until the foot is on the tread.
            var gnd = frame.Ground; float toeW = ToeRig * frame.Scale, heelW = HeelRig * frame.Scale;
            bool OnTread(float x, float z) { float toe = toeW, heel = heelW; return MathF.Abs(GroundAt(gnd, x, z) - gs) < 0.03f && MathF.Abs(GroundAt(gnd, x + fwd.X * toe, z + fwd.Z * toe) - gs) < 0.03f && MathF.Abs(GroundAt(gnd, x + fwd.X * heel, z + fwd.Z * heel) - gs) < 0.03f; }
            if (!OnTread(g.X, g.Z))
                for (float d = 0.04f; d <= 0.5f; d += 0.04f)
                {
                    if (OnTread(g.X - fwd.X * d, g.Z - fwd.Z * d)) { g -= new Vector3(fwd.X * d, 0f, fwd.Z * d); break; }
                    if (OnTread(g.X + fwd.X * d, g.Z + fwd.Z * d)) { g += new Vector3(fwd.X * d, 0f, fwd.Z * d); break; }
                }
            StartSettle(trail, new Vector3(g.X, gs + restW, g.Z), gs, up);
        }

        public void Apply(Pose pose, in FootFrame frame, Matrix[] scratch)
        {
            var root = frame.Root; var ground = frame.Ground; float scale = frame.Scale, dt = frame.Dt;
            float footCentre = (ToeRig + HeelRig) * 0.5f * scale, footLenW = (ToeRig - HeelRig) * scale;
            float restW = _ankleRestRig * scale, toeW = ToeRig * scale, heelW = HeelRig * scale, legLen = _legLengthRig * scale * ReachMargin;
            _rig.EvaluateJoints(pose, root, scratch);
            float hips0 = scratch[_hips].Translation.Y; var hipsPos0 = scratch[_hips].Translation;
            var fwd = Vector3.TransformNormal(Vector3.UnitZ, root); fwd.Y = 0f; fwd.Normalize();
            var vel = frame.RootVelocity; vel.Y = 0f;

            // How high the clip carries the hips above the ground its root stands on (it bobs a little as it walks): what a foot on any surface asks the hips to keep to. Taken from
            // the clip as it plays, not from a foot's touchdown (the lowest moment of the bob), so a walk on the flat is the clip's own, not a crouch.
            float clipHipsRel = hips0 - GroundAt(ground, root.Translation.X, root.Translation.Z);
            var a0 = new Vector3[2]; var target = new Vector3[2]; var hipPos = new Vector3[2];
            for (int f = 0; f < 2; f++) { a0[f] = scratch[_ankle[f]].Translation; hipPos[f] = scratch[_hip[f]].Translation; }

            float Surface(float x, float z) => Math.Max(GroundAt(ground, x, z), Math.Max(GroundAt(ground, x + fwd.X * toeW, z + fwd.Z * toeW), GroundAt(ground, x + fwd.X * heelW, z + fwd.Z * heelW)));

            UpdateStop(frame, fwd, hipPos, restW, Surface);
            // 1. Contacts, locks and predictions.
            float num = 0f, den = 0f;
            for (int f = 0; f < 2; f++)
            {
                bool left = f == 0; var st = _foot[f];
                bool planted = frame.Contacts.Planted(left, frame.ClipTime); var sl = _settle[f]; if (sl.Active) planted = false;
                float untilClip = frame.Contacts.SecondsToPlanted(left, frame.ClipTime), until = untilClip / frame.TimeScale, since = frame.Contacts.SecondsSincePlanted(left, frame.ClipTime) / frame.TimeScale;
                st.Until = planted ? 0f : until;
                if (planted && (!st.Planted || !st.HasLock))
                {
                    // Touchdown: pin the ankle where it landed, on the highest surface under the foot.
                    float surf = Surface(a0[f].X, a0[f].Z);
                    // If the foot lands where it was predicted to, keep the height that was predicted: re-probing a foot that straddles an edge could move the lock by a whole
                    // step at the instant of touchdown, and the hips, which have been heading for the predicted height, would be thrown.
                    float lockX = a0[f].X, lockZ = a0[f].Z;
                    if (!Stopped && st.HadLanding && new Vector2(a0[f].X - st.PrevLanding.X, a0[f].Z - st.PrevLanding.Z).Length() < 0.5f) { surf = st.PrevLandSurface; if (Snapping) { lockX = st.PrevLanding.X; lockZ = st.PrevLanding.Z; } }
                    if (Stopped && Snapping && StopPose)
                    {
                        // A foot put down where the stopped pose has it may straddle a nosing: slide it along its way (the nearer way first) until it is wholly on one step.
                        float surfAt = GroundAt(ground, a0[f].X, a0[f].Z);
                        bool Wholly(float x, float z) => MathF.Abs(GroundAt(ground, x, z) - surfAt) < 0.03f && MathF.Abs(GroundAt(ground, x + fwd.X * toeW, z + fwd.Z * toeW) - surfAt) < 0.03f && MathF.Abs(GroundAt(ground, x + fwd.X * heelW, z + fwd.Z * heelW) - surfAt) < 0.03f;
                        if (!Wholly(lockX, lockZ))
                            for (float d = 0.04f; d <= 0.7f; d += 0.04f)
                            {
                                if (Wholly(lockX - fwd.X * d, lockZ - fwd.Z * d)) { lockX -= fwd.X * d; lockZ -= fwd.Z * d; surf = surfAt; break; }
                                if (Wholly(lockX + fwd.X * d, lockZ + fwd.Z * d)) { lockX += fwd.X * d; lockZ += fwd.Z * d; surf = surfAt; break; }
                            }
                    }
                    st.LandPitch = st.SwingPitch;
                    if (st.HadLanding && Snapping && new Vector2(a0[f].X - st.PrevLanding.X, a0[f].Z - st.PrevLanding.Z).Length() < 0.5f) { st.LockRun = st.PrevLandRun; st.LockCentre = st.PrevLandCentre; } else { st.LockRun = 0f; st.LockCentre = new Vector2(lockX + fwd.X * footCentre, lockZ + fwd.Z * footCentre); }
                    st.RawCentre = new Vector2(a0[f].X + fwd.X * footCentre, a0[f].Z + fwd.Z * footCentre);
                    if (frame.Contacts.CycleSeconds > 0.1f && _foot[1 - f].HasLock && MathF.Abs(surf - _foot[1 - f].LockSurface) >= StopMinStep) { _dirSet = true; _dirUp = surf > _foot[1 - f].LockSurface; }
                    st.Lock = new Vector3(lockX, surf + restW, lockZ); st.HasLock = true; st.Strain = 0f; st.LockSurface = surf; st.HipToAnkle = hips0 - a0[f].Y;
                }
                st.Planted = planted; st.Since = since;
                st.HadLanding = st.HasLanding; if (st.HasLanding) { st.PrevLanding = st.Landing; st.PrevLandSurface = st.LandSurface; st.PrevLandRun = st.LandRun; st.PrevLandCentre = st.LandCentre; }
                st.HasLanding = false;
                if (!planted && !sl.Active && frame.Clip != null && !float.IsInfinity(untilClip) && until < LeadSeconds + 0.1f)
                {
                    // Where will this foot land? Sample the clip at the touchdown, take the ankle relative to the hips, and carry the body there at its velocity.
                    frame.Clip.Sample(frame.ClipTime + untilClip, _tmpPose);
                    _rig.EvaluateJoints(_tmpPose, Matrix.Identity, _tmpJoints);
                    var pRig = _tmpJoints[_ankle[f]].Translation - _tmpJoints[_hips].Translation;
                    var pW = Vector3.TransformNormal(pRig, root);
                    float lx = hipsPos0.X + vel.X * until + pW.X, lz = hipsPos0.Z + vel.Z * until + pW.Z;
                    float surf = Surface(lx, lz);
                    st.LandRun = 0f; st.LandCentre = new Vector2(lx + fwd.X * footCentre, lz + fwd.Z * footCentre);
                    if (st.HadLanding && until < FreezeSeconds) { lx = st.PrevLanding.X; lz = st.PrevLanding.Z; surf = st.PrevLandSurface; st.LandRun = st.PrevLandRun; st.LandCentre = st.PrevLandCentre; }       // committed: the foot is on its way, the target stops moving
                    else if (Snapping && (!SnapAscendingOnly || !_foot[1 - f].HasLock || surf >= _foot[1 - f].LockSurface + SnapMinRise))
                    {
                        float px = lx + fwd.X * footCentre, pz = lz + fwd.Z * footCentre;
                        var sup = _foot[1 - f];
                        if (CentreTreads && sup.Planted && sup.HasLock && sup.LockRun > 0.3f)
                        {
                            // One foot per tread, n treads a stride: the target is the supporting foot's tread plus a whole number of treads, the number the clip's stride is nearest to.
                            float stride = (px - sup.RawCentre.X) * fwd.X + (pz - sup.RawCentre.Y) * fwd.Z;                   // the clip's own stride, measured from where the clip had the supporting foot
                            float n = Math.Max(1f, MathF.Round(stride / sup.LockRun));
                            float shift = (sup.LockCentre.X - px) * fwd.X + (sup.LockCentre.Y - pz) * fwd.Z + n * sup.LockRun; px += fwd.X * shift; pz += fwd.Z * shift;                // along the direction of travel only: the feet stay a hip's width apart
                        }
                        if (TreadCentre(ground, px, pz, fwd, footLenW, out float sx, out float sz, out float sh, out float run)) { lx = sx - fwd.X * footCentre; lz = sz - fwd.Z * footCentre; surf = sh; st.LandRun = run; st.LandCentre = new Vector2(sx, sz); }
                    }
                    st.Landing = new Vector3(lx, surf + restW, lz); st.LandSurface = surf; st.Vert1 = -pW.Y; st.HasLanding = true;
                    // A step the leg cannot make is reached for without the toe-down pitch and heel play (a leg folded to the limit with the foot also being turned a long way
                    // twists); the foot goes where it can, and the flag tells the game.
                    st.TooBig = _foot[1 - f].HasLock && _foot[1 - f].Planted && MathF.Abs(_foot[1 - f].LockSurface - surf) > MaxStep(scale) * 1.1f;
                    st.Beta = Smooth(1f - until / LeadSeconds);
                    // The tallest the hips may be when this foot lands, for its leg to reach: a ceiling that tightens as the touchdown nears, so the body is already coming
                    // down (or has already come up) when the foot arrives, instead of being snapped there.
                    float capLen2 = legLen * 0.99f;
                    float dl = Math.Min(new Vector2(lx - (hipPos[f].X + vel.X * until), lz - (hipPos[f].Z + vel.Z * until)).Length(), capLen2 * 0.9f);
                    st.CapLand = st.Landing.Y + MathF.Sqrt(capLen2 * capLen2 - dl * dl) + (hips0 - hipPos[f].Y);
                }
                if (sl.Active)
                {
                    // A settling step: the foot follows its own arc to the goal (hips glide to the goal's height as it nears), the other foot holds.
                    float u = Math.Clamp(sl.T / sl.Dur, 0f, 1f), e = Smooth(u), ev = Smooth(Math.Clamp(sl.Up ? u * 1.6f : u * 1.6f - 0.6f, 0f, 1f));
                    var pos = new Vector3(Mathf(sl.Start.X, sl.Goal.X, e), Mathf(sl.Start.Y, sl.Goal.Y, ev) + 0.12f * MathF.Sin(MathF.PI * u) * scale / 0.22f, Mathf(sl.Start.Z, sl.Goal.Z, e));
                    st.Landing = sl.Goal; st.LandSurface = sl.GoalSurface; st.HasLanding = true; st.Beta = e; st.CapLand = 1e9f; st.Until = Math.Max(0f, sl.Dur - sl.T); st.TooBig = false; st.Planted = false; st.Since = 0f;
                    st.HoldW = 0f; st.W = 1f; st.DesireNow = st.LockSurface + clipHipsRel; target[f] = pos; continue;
                }
                float release = st.HasLock ? Math.Clamp(1f - since / ReleaseSeconds, 0f, 1f) : 0f, anticipate = Math.Clamp(1f - until / AnticipateSeconds, 0f, 1f);
                bool anticipating = !planted && anticipate > release && st.HasLanding;
                float hold = (planted ? 1f : release) * (1f - st.Strain);
                st.W = Math.Max(hold, anticipating ? anticipate : 0f);
                target[f] = anticipating ? st.Landing : (st.HasLock ? st.Lock : new Vector3(a0[f].X, Surface(a0[f].X, a0[f].Z) + restW, a0[f].Z));

                // The height the hips want from this foot: a held foot asks for its lock height plus the clip's own hip-to-ankle height; a foot about to land
                // asks, increasingly as it nears, for the height its landing will need.
                st.HoldW = hold; st.DesireNow = st.LockSurface + clipHipsRel;
                if (!st.HasLanding) st.Beta = 0f;
            }
            UpdateApproach(frame, ground, fwd, vel);
            bool walking = frame.Contacts.CycleSeconds > 0.1f;
            for (int f = 0; f < 2; f++)
            {
                var st = _foot[f]; var other = _foot[1 - f];
                float k = st.Planted && st.HasLock && walking && !float.IsInfinity(other.Until) ? Smooth(1f - other.Until / HeelOffSeconds) : 0f;       // the heel comes off only in a walk (a source with a cycle); standing, with both feet planted, is not a stance ending
                // Stopped on the way up with the body well forward of this (lower) foot: the heel comes up, as a person's does, which gives the leg the reach the hips need.
                float heelWant = 0f;
                if (Stopped && st.Planted && st.HasLock && other.Planted && other.HasLock && _dirSet && _dirUp && other.LockSurface - st.LockSurface >= StopMinStep && Vector3.Dot(hipPos[f] - st.Lock, fwd) > StopHeelBehind * _legLengthRig * scale) heelWant = 1f;
                st.StopHeel += (heelWant - st.StopHeel) * Math.Min(1f, dt / 0.15f);
                k = Math.Max(k, Smooth(st.StopHeel));
                bool simple = other.TooBig || st.TooBig;
                st.Raise = simple ? 0f : HeelOffRise * k; st.HeelPitch = simple ? 0f : HeelOffPitch * k;
                if (st.Planted && st.LandPitch > 3f && !simple)
                {
                    // Landed toes first: the toes carry the weight while the heel rolls down, so the ankle starts higher and settles to its rest height.
                    float cur = st.LandPitch * (1f - Smooth(st.Since / HeelRollSeconds)), rad = MathHelper.ToRadians(cur);
                    st.HeelPitch = Math.Min(st.HeelPitch + cur, 50f); st.Raise += restW * (MathF.Cos(rad) - 1f) + toeW * MathF.Sin(rad);
                }
                if (st.Planted && st.HasLock) target[f] = new Vector3(target[f].X, st.Lock.Y + st.Raise, target[f].Z);
            }
            // What the foot(s) holding the body up ask for, and what the foot about to land asks for, blended by how near the landing is: the hips glide from one to the
            // other across the whole swing instead of waiting for the touchdown.
            float holdNum = 0f, holdDen = 0f, leadDesire = 0f, leadBeta = 0f; bool lead = false;
            for (int f = 0; f < 2; f++)
            {
                var st = _foot[f];
                float hw = st.HoldW * st.HoldW;
                if (hw > 0.001f) { holdNum += hw * st.DesireNow; holdDen += hw; }
                if (!st.Planted && st.HasLanding && st.Beta > leadBeta) { lead = true; leadBeta = st.Beta; leadDesire = st.LandSurface + clipHipsRel; }
            }
            if (holdDen > 0.001f && lead) { num = Mathf(holdNum / holdDen, leadDesire, leadBeta); den = 1f; }
            else if (holdDen > 0.001f) { num = holdNum / holdDen; den = 1f; }
            else if (lead) { num = leadDesire; den = 1f; }

            // 2. The hips: toward that height, never so high that a held leg would have to stretch.
            float cap = float.MaxValue;
            for (int f = 0; f < 2; f++)
            {
                var st = _foot[f];
                if (!st.Planted || !st.HasLock) continue;
                float capLen = _legLengthRig * scale * 0.999f;
                float dxz = Math.Min(new Vector2(st.Lock.X - hipPos[f].X, st.Lock.Z - hipPos[f].Z).Length(), capLen * 0.9f);
                cap = Math.Min(cap, st.Lock.Y + st.Raise + MathF.Sqrt(capLen * capLen - dxz * dxz) + (hips0 - hipPos[f].Y));
            }
            float landCap = float.MaxValue;
            for (int f = 0; f < 2; f++)
            {
                var st = _foot[f]; if (st.Planted || !st.HasLanding) continue;
                landCap = Math.Min(landCap, st.CapLand + (1f - st.Beta) * 1.2f);       // loose far from the touchdown, tight at it
            }
            float hipsTarget = den > 0.001f ? Math.Min(Math.Min(num / den, cap), landCap) : (_init ? _hipsY : hips0);
            // The floor: a leg is never folded more than MinHipFraction allows, whatever the next landing asks.
            float floor = float.MinValue;
            for (int f = 0; f < 2; f++) { var st = _foot[f]; if (st.Planted && st.HasLock) floor = Math.Max(floor, st.Lock.Y + MinHipFraction * legLen + (hips0 - hipPos[f].Y)); }
            StepTooLarge = false;
            for (int f = 0; f < 2; f++)
            {
                var st = _foot[f]; var sup = _foot[1 - f];
                if (!st.Planted && st.HasLanding && sup.Planted && sup.HasLock && MathF.Abs(sup.LockSurface - st.LandSurface) > MaxStep(scale)) StepTooLarge = true;
            }
            if (StepTooLarge) StepTooLargeFrames++;
            if (floor > float.MinValue && hipsTarget < floor) hipsTarget = floor;
            _dbg = $"hipsY {_hipsY:0.00} target {hipsTarget:0.00} num {(den > 0.001f ? num / den : 0f):0.00} cap {cap:0.00} landCap {landCap:0.00} floor {floor:0.00} hips0 {hips0:0.00}";
            if (!_init) { _hipsY = hipsTarget; _hipsV = 0f; _tgtY = hipsTarget; _tgtV = 0f; _init = true; }
            else
            {
                // The target itself is smoothed first, so the step it makes when the supporting foot changes becomes a glide instead of a kick.
                if (hipsTarget < _tgtY) { _tgtY = hipsTarget; _tgtV = 0f; }          // only a rise is eased: a fall follows the legs, which cap how high the hips may be
                Spring(ref _tgtY, ref _tgtV, hipsTarget, TargetHalfLife, dt);
                Spring(ref _hipsY, ref _hipsV, _tgtY, SpringHalfLife, dt);
            }
            if (cap < float.MaxValue && _hipsY > cap) { _hipsY = cap; _hipsV = Math.Min(_hipsV, 0f); }
            pose.RootTranslation += new Vector3(0f, (_hipsY - hips0) / scale, 0f);

            // 3. The legs: reach each held or landing foot, then give each foot its pitch: flat when it carries weight, toes-down when it is reaching for a lower step.
            _rig.EvaluateJoints(pose, root, scratch);
            var rootRot = RotationOf(root);
            for (int f = 0; f < 2; f++)
            {
                var st = _foot[f];
                if (st.W > 0.001f)
                {
                    var hp = scratch[_hip[f]].Translation;
                    var to3 = target[f] - hp; float reach = legLen;
                    if (to3.Length() > reach) { target[f] = hp + Vector3.Normalize(to3) * reach; if (st.Planted && st.Raise < 0.001f && !Stopped) st.Lock = target[f]; }       // standing still the lock is not dragged along with the hips (it crept up the leg)
                    var pole = hp + fwd * (3f * scale) + new Vector3(0f, -0.3f * scale, 0f);
                    _leg[f].Solve(pose, root, target[f], pole, st.W, scratch);
                    _rig.EvaluateJoints(pose, root, scratch);
                    if (st.Planted && st.W > 0.5f)
                    {
                        float miss = Vector3.Distance(scratch[_ankle[f]].Translation, target[f]);
                        st.Strain = miss > StrainTolerance ? Math.Min(1f, st.Strain + dt / StrainSeconds) : Math.Max(0f, st.Strain - dt / 0.2f);
                    }
                }
                float pitch = st.Planted ? st.HeelPitch : 0f, weight = Math.Max(st.W, SwingFlatten);
                if (!st.Planted && st.HasLanding)
                {
                    // Stepping down: point the toes at the step below as the foot comes to it.
                    float drop = _foot[1 - f].HasLock ? _foot[1 - f].LockSurface - st.LandSurface : 0f;
                    if (drop > 0.02f && !st.TooBig) { pitch = Math.Min(drop / 0.5f * DescentPitchDegrees, 45f) * Smooth(1f - st.Until / 0.25f); weight = 1f; }
                }
                SetFootPitch(pose, root, scratch, f, rootRot, MathHelper.ToRadians(pitch), weight);
            }

            // 4. A foot must not go into the ground, nor catch an edge just ahead of it: lift it (and lay it back to its pitch) until it clears.
            for (int f = 0; f < 2; f++)
            {
                var st = _foot[f]; Vector3 unlifted = Vector3.Zero; bool haveUnlifted = false;
                for (int pass = 0; pass < 10; pass++)
                {
                    _rig.EvaluateJoints(pose, root, scratch);
                    var j = scratch[_ankle[f]]; float need = 0f;
                    if (!haveUnlifted) { unlifted = j.Translation; haveUnlifted = true; }
                    foreach (var p in new[] { new Vector3(0f, -_ankleRestRig, 0f), new Vector3(0f, -_ankleRestRig, ToeRig), new Vector3(0f, -_ankleRestRig, HeelRig) })
                    {
                        var w = Vector3.Transform(p, j); need = Math.Max(need, GroundAt(ground, w.X, w.Z) - w.Y);
                    }
                    if (!st.Planted)
                    {
                        // A swinging foot also looks a little way ahead of the toe, so it clears a riser before it reaches it.
                        var toe = Vector3.Transform(new Vector3(0f, -_ankleRestRig, ToeRig), j);
                        for (int k = 0; k <= 6; k++)
                        {
                            // An edge d ahead needs the toe lifted by its height less what a climb of ClearanceSlope over that distance gives, so the foot rises
                            // steadily as it nears the edge instead of jumping when the edge comes into range.
                            float d = LookAhead * k / 6f;
                            need = Math.Max(need, GroundAt(ground, toe.X + fwd.X * d, toe.Z + fwd.Z * d) + ClearanceMargin - d * ClearanceSlope - toe.Y);
                        }
                    }
                    if (!st.Planted && st.LiftPrev > 0f) need = Math.Max(need, unlifted.Y + st.LiftPrev - LiftFallSpeed * dt - j.Translation.Y);       // the lift may fall only so fast
                    if (need <= 0.0005f) break;
                    var pole = scratch[_hip[f]].Translation + fwd * (3f * scale) + new Vector3(0f, -0.3f * scale, 0f);
                    _leg[f].Solve(pose, root, j.Translation + new Vector3(0f, need + 0.002f, 0f), pole, 1f, scratch);
                    float pitch = st.Planted ? st.HeelPitch : 0f;
                    if (!st.Planted && st.HasLanding) { float drop = _foot[1 - f].HasLock ? _foot[1 - f].LockSurface - st.LandSurface : 0f; if (drop > 0.02f && !st.TooBig) pitch = Math.Min(drop / 0.5f * DescentPitchDegrees, 45f) * Smooth(1f - st.Until / 0.25f); }
                    SetFootPitch(pose, root, scratch, f, rootRot, MathHelper.ToRadians(pitch), Math.Max(st.W, SwingFlatten));
                }
                // The clearance lift may rise at once (a foot must never go into an edge) but falls only at LiftFallSpeed: when the heel or toe clears the nosing the required lift
                // drops by a quarter of a unit in one frame, and the foot used to pop down with it.
                // The clearance lift may rise at once (a foot must never go into an edge) but falls only at LiftFallSpeed: when the heel or toe clears the nosing the required lift
                // drops by a quarter of a unit in one frame, and the foot used to pop down with it.
                // A foot that is down touches the ground: when the raise and pitch asked for do not match what the ankle can actually do (a toes-first landing the ankle cannot
                // pitch far enough, a heel that has risen), the foot hangs above the surface. Lower it until its lowest point rests on it.
                if (st.Planted && st.HasLock && st.W > 0.5f && LandOnGround && Snapping)
                {
                    for (int pass = 0; pass < 10; pass++)
                    {
                        _rig.EvaluateJoints(pose, root, scratch);
                        var ja = scratch[_ankle[f]]; float low = float.MaxValue;
                        foreach (var p in new[] { new Vector3(0f, -_ankleRestRig, 0f), new Vector3(0f, -_ankleRestRig, ToeRig), new Vector3(0f, -_ankleRestRig, HeelRig) })
                        { var w = Vector3.Transform(p, ja); low = Math.Min(low, w.Y - GroundAt(ground, w.X, w.Z)); }
                        if (low < 0.004f && low > -0.002f) break;                                  // resting on it (the re-pitch after each solve can move the toe, so check again)
                        var pole = scratch[_hip[f]].Translation + fwd * (3f * scale) + new Vector3(0f, -0.3f * scale, 0f);
                        float dy = Math.Clamp(low, -MaxLand, MaxLand);
                        if (dy > 0f)
                        {
                            // Lowering needs reach: a leg already straight cannot go lower, and asking it to swings the ankle along its arc (the foot would creep over an edge).
                            var hp = scratch[_hip[f]].Translation; float reachMax = _legLengthRig * scale * 0.999f;
                            for (int k = 0; k < 8 && Vector3.Distance(hp, ja.Translation - new Vector3(0f, dy, 0f)) > reachMax; k++) dy *= 0.5f;
                            if (Vector3.Distance(hp, ja.Translation - new Vector3(0f, dy, 0f)) > reachMax) break;
                        }
                        _leg[f].Solve(pose, root, ja.Translation - new Vector3(0f, dy, 0f), pole, 1f, scratch);
                        SetFootPitch(pose, root, scratch, f, rootRot, MathHelper.ToRadians(st.HeelPitch), Math.Max(st.W, SwingFlatten));
                    }
                }
                // The clearance lift may rise at once (a foot must never go into an edge) but falls only at LiftFallSpeed: when the heel or toe clears the nosing the required lift
                // drops by a quarter of a unit in one frame, and the foot used to pop down with it.
                // A foot that is down touches the ground: when the raise and pitch asked for do not match what the ankle can actually do (a toes-first landing the ankle cannot
                // pitch far enough, a heel that has risen), the foot hangs above the surface. Lower it until its lowest point rests on it.
                if (st.Planted && st.HasLock && st.W > 0.5f && LandOnGround && Snapping)
                {
                    _rig.EvaluateJoints(pose, root, scratch);
                    var ja = scratch[_ankle[f]]; float low = float.MaxValue;
                    foreach (var p in new[] { new Vector3(0f, -_ankleRestRig, 0f), new Vector3(0f, -_ankleRestRig, ToeRig), new Vector3(0f, -_ankleRestRig, HeelRig) })
                    { var w = Vector3.Transform(p, ja); low = Math.Min(low, w.Y - GroundAt(ground, w.X, w.Z)); }
                    if (low > 0.004f)
                    {
                        var pole = scratch[_hip[f]].Translation + fwd * (3f * scale) + new Vector3(0f, -0.3f * scale, 0f);
                        _leg[f].Solve(pose, root, ja.Translation - new Vector3(0f, Math.Min(low, MaxLand), 0f), pole, 1f, scratch);
                        SetFootPitch(pose, root, scratch, f, rootRot, MathHelper.ToRadians(st.HeelPitch), Math.Max(st.W, SwingFlatten));
                    }
                }
                if (st.Planted || !haveUnlifted) st.LiftPrev = 0f;
                else
                {
                    _rig.EvaluateJoints(pose, root, scratch);
                    float lift = Math.Max(0f, scratch[_ankle[f]].Translation.Y - unlifted.Y);
                    st.LiftPrev = lift;
                }
            }

            _rig.EvaluateJoints(pose, root, scratch);
            for (int f = 0; f < 2; f++) _foot[f].LastAnkle = scratch[_ankle[f]].Translation;
            for (int f = 0; f < 2; f++)
            {
                // What the swinging foot actually reaches (the ankle has limits): a landing rolls from this pitch, not from the one that was asked for.
                var z = new Vector3(scratch[_ankle[f]].M31, scratch[_ankle[f]].M32, scratch[_ankle[f]].M33); z.Normalize();
                if (!_foot[f].Planted) _foot[f].SwingPitch = Math.Clamp(MathHelper.ToDegrees(MathF.Asin(Math.Clamp(-z.Y, -1f, 1f))), 0f, MaxLandPitch);
            }
            if (Debug != null)
            {
                _rig.EvaluateJoints(pose, root, scratch);
                Debug($"L raise {_foot[0].Raise:0.000} hp {_foot[0].HeelPitch:0.0} lp {_foot[0].LandPitch:0.0} sp {_foot[0].SwingPitch:0.0} since {_foot[0].Since:0.00} W {_foot[0].W:0.00} str {_foot[0].Strain:0.00} lockY {_foot[0].Lock.Y:0.00} ankleY {scratch[_ankle[0]].Translation.Y:0.00} | hold {(holdDen > 0.001f ? holdNum / holdDen : -9):0.00} lead {(lead ? leadDesire : -9):0.00} b {leadBeta:0.00} cap {(cap == float.MaxValue ? 9f : cap):0.00} lcap {(landCap == float.MaxValue ? 9f : landCap):0.00} | hips0 {hips0:0.000} target {hipsTarget:0.000} now {_hipsY:0.000} L pl {(_foot[0].Planted ? 1 : 0)} w {_foot[0].W:0.00} land {(_foot[0].HasLanding ? _foot[0].Landing.Y : -1):0.00} until {_foot[0].Until:0.00} | R pl {(_foot[1].Planted ? 1 : 0)} w {_foot[1].W:0.00} land {(_foot[1].HasLanding ? _foot[1].Landing.Y : -1):0.00} until {_foot[1].Until:0.00}");
            }
        }

        // Lays the ankle so the foot's pitch in the world (toes down positive) is the one asked for, inside the ankle's limits, blended in by weight.
        void SetFootPitch(Pose pose, in Matrix root, Matrix[] scratch, int f, Quaternion rootRot, float pitch, float weight)
        {
            _rig.EvaluateJoints(pose, root, scratch);
            var parentWorld = RotationOf(scratch[_knee[f]]);
            var desired = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch), rootRot);
            var local = Quaternion.Normalize(Quaternion.Concatenate(desired, Quaternion.Inverse(parentWorld)));
            var lim = _rig.Joints[_ankle[f]].Limits; if (lim != null) local = lim.Clamp(local);
            pose.Rotations[_ankle[f]] = Quaternion.Normalize(Quaternion.Slerp(pose.Rotations[_ankle[f]], local, weight));
        }
    }
}
