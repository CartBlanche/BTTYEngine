using System;
using System.IO;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace BTTYEngine.Tests
{
    /// <summary>The first two pieces of the approach pacer (see Design_ApproachPacer.md): the edge finder and the landing predictor. Neither changes any behaviour.</summary>
    public class ApproachTests
    {
        readonly ITestOutputHelper _out;
        public ApproachTests(ITestOutputHelper output) { _out = output; }

        sealed class Ramp : IGroundProbe
        {
            readonly float _slope; public Ramp(float slope) { _slope = slope; }
            public bool TryGround(float x, float z, float topY, float bottomY, out GroundHit hit) { hit = new GroundHit(x * _slope, Vector3.UnitY); return true; }
        }

        static Vector3 Heading(float degrees) { float a = degrees * MathF.PI / 180f; return new Vector3(MathF.Cos(a), 0f, MathF.Sin(a)); }

        [Fact]
        public void LevelGroundAndRampsHaveNoEdge()
        {
            Assert.False(StairsAhead.Find(new FlatGround(), Vector3.Zero, Heading(0)).Found);
            Assert.False(StairsAhead.Find(new Ramp(0.5f), Vector3.Zero, Heading(0)).Found);
            Assert.False(StairsAhead.Find(new Ramp(-0.5f), Vector3.Zero, Heading(30)).Found);
            Assert.False(StairsAhead.Find(StairProfile.Up(3f, 0.5f, 1f, 6), Vector3.Zero, Heading(0), 2f).Found);        // beyond the range
            Assert.False(StairsAhead.Find(StairProfile.Up(3f, 0.5f, 1f, 6), Vector3.Zero, Heading(180)).Found);          // walking away
        }

        [Fact]
        public void TheEdgeOfStairsGoingUpAndDownIsFoundWithItsDistanceRiseAndTreadDepth()
        {
            var up = StairsAhead.Find(StairProfile.Up(3f, 0.5f, 1f, 6), Vector3.Zero, Heading(0));
            Assert.True(up.Found && up.AngleKnown);
            Assert.InRange(up.Distance, 2.95f, 3.05f); Assert.InRange(up.Rise, 0.45f, 0.55f); Assert.InRange(up.TreadDepth, 0.94f, 1.06f); Assert.InRange(MathF.Abs(up.Angle), 0f, 0.03f);
            var dn = StairsAhead.Find(StairProfile.Down(3f, 0.5f, 1f, 6), Vector3.Zero, Heading(0));
            Assert.True(dn.Found); Assert.InRange(dn.Distance, 2.95f, 3.05f); Assert.InRange(dn.Rise, -0.55f, -0.45f); Assert.InRange(dn.TreadDepth, 0.94f, 1.06f);
        }

        [Theory]
        [InlineData(20f)] [InlineData(45f)] [InlineData(-30f)] [InlineData(60f)]
        public void AnAngledApproachFindsTheSameStairsAndHowFarOffSquareItIs(float degrees)
        {
            float a = degrees * MathF.PI / 180f;
            foreach (var g in new[] { StairProfile.Up(3f, 0.5f, 1f, 6), StairProfile.Down(3f, 0.5f, 1f, 6) })
            {
                var e = StairsAhead.Find(g, Vector3.Zero, Heading(degrees), 8f);
                Assert.True(e.Found && e.AngleKnown, $"{degrees}");
                Assert.InRange(e.Distance, 3f / MathF.Cos(a) - 0.06f, 3f / MathF.Cos(a) + 0.06f);
                Assert.InRange(MathF.Abs(e.Angle), MathF.Abs(a) - 0.05f, MathF.Abs(a) + 0.05f);
                Assert.InRange(e.TreadDepth, 0.9f, 1.1f);                                       // square to the edge, not along the heading
            }
            // The sign says which side the edge is nearer on, so opposite headings differ.
            Assert.True(MathF.Sign(StairsAhead.Find(StairProfile.Up(3f, 0.5f, 1f, 6), Vector3.Zero, Heading(30)).Angle) != MathF.Sign(StairsAhead.Find(StairProfile.Up(3f, 0.5f, 1f, 6), Vector3.Zero, Heading(-30)).Angle));
        }

        // --- the landing predictor ---------------------------------------------------------------------------------------------------------------------

        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir); return Path.Combine(dir, "Demos", "Defs", rel);
        }

        [Fact]
        public void ThePredictedLandingIsWhereAndWhenTheFootActuallyLands()
        {
            var rigs = RigDb.LoadFromFiles(Find("rigs/humanoid.json"), Find("rigs/child.json")); Assert.True(rigs.Ok); rigs.Value.TryRig("humanoid", out var rig);
            var clips = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json")); Assert.True(clips.Ok); clips.Value.TryClip("walk", out var walk);
            const float Scale = 0.22f, Speed = 2.4f, Dt = 1f / 240f;
            var contacts = ClipContacts.Analyse(rig, walk, Scale); var predictor = new LandingPredictor(rig, walk, contacts);
            float rate = Speed / contacts.NaturalSpeed; var pose = rig.NewPose(); var joints = new Matrix[rig.JointCount];
            Matrix RootAt(float t) => Matrix.CreateScale(Scale) * Matrix.CreateRotationY(MathF.PI / 2f) * Matrix.CreateTranslation(1f + Speed * t, 0f, 0f);
            float worstPos = 0f, worstTime = 0f; int checkedCount = 0;
            for (int foot = 0; foot < 2; foot++)
                for (float t0 = 0.05f; t0 < 1.8f; t0 += 0.11f)
                {
                    bool left = foot == 0; float clip0 = t0 * rate;
                    var p = predictor.Predict(left, RootAt(t0), clip0, rate, new Vector3(Speed, 0f, 0f));
                    Assert.True(p.Valid);
                    // Run on to the actual touchdown (the first moment the foot is planted that was not planted at the start of the search).
                    bool wasPlanted = contacts.Planted(left, clip0); float t = t0; float landedAt = -1f;
                    for (int i = 0; i < 4000; i++)
                    {
                        t += Dt; bool now = contacts.Planted(left, t * rate);
                        if (now && !wasPlanted) { landedAt = t; break; }
                        wasPlanted = now;
                        if (p.PlantedNow && !now) wasPlanted = false;        // a stance ends, then the next touchdown is the one predicted
                    }
                    Assert.True(landedAt > 0f, "no landing found");
                    walk.Sample(landedAt * rate, pose); rig.EvaluateJoints(pose, RootAt(landedAt), joints);
                    var actual = joints[rig.IndexOf(left ? "ankleL" : "ankleR")].Translation;
                    worstPos = Math.Max(worstPos, new Vector2(actual.X - p.Ankle.X, actual.Z - p.Ankle.Z).Length()); worstTime = Math.Max(worstTime, MathF.Abs(landedAt - t0 - p.Seconds)); checkedCount++;
                }
            _out.WriteLine($"{checkedCount} predictions: worst position error {worstPos * 60f:0.0} cm, worst time error {worstTime * 1000f:0} ms");
            Assert.True(worstPos < 0.02f, $"position error {worstPos:0.000}");
            Assert.True(worstTime < 0.02f, $"time error {worstTime:0.000}");
        }

        [Fact]
        public void WithNoCycleThereIsNoPrediction()
        {
            var rigs = RigDb.LoadFromFiles(Find("rigs/humanoid.json"), Find("rigs/child.json")); rigs.Value.TryRig("humanoid", out var rig);
            var clips = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json")); clips.Value.TryClip("walk", out var walk);
            Assert.False(new LandingPredictor(rig, walk, new BothFeetPlanted()).Predict(true, Matrix.Identity, 0f, 1f, Vector3.Zero).Valid);
        }

        // --- the pacer against the old (sink-only) feet ----------------------------------------------------------------------------------------------

        /// <summary>The old feet with the pacer in front of them, recording where the first foot that lands on the stairs lands.</summary>
        sealed class PacedSinkOnly : IFootSolver
        {
            readonly SinkOnlyFootPlanter _inner; readonly ApproachPacer _pacer; readonly LandingPredictor _predictor; readonly Skeleton _rig; readonly float _edgeX, _farX; readonly bool _useIt; readonly bool[] _was = new bool[2];
            public float FirstMargin = float.NaN;                        // down: how far short of the far edge the toe tip landed; up: the smaller of heel past the edge and toe short of the far edge
            public float FirstError = float.NaN, MaxScaleSeen = 1f, MinScaleSeen = 1f; public int Landings;
            readonly bool _down; readonly float _flat; bool _done;
            public PacedSinkOnly(Skeleton rig, AnimationClip clip, ClipContacts contacts, bool usePacer, float edgeX, float farX, bool down, float flat, ApproachPacer pacer = null)
            { _rig = rig; _inner = new SinkOnlyFootPlanter(rig); _pacer = pacer ?? new ApproachPacer(); _predictor = new LandingPredictor(rig, clip, contacts); _useIt = usePacer; _edgeX = edgeX; _farX = farX; _down = down; _flat = flat; }
            public string Name => "sink-only + pacer"; public bool WantsSpeedMatch => false; public void Reset() { _pacer.Reset(); _done = false; FirstMargin = float.NaN; }
            public float RootHeight(float current, float groundUnderRoot, float dt) => _inner.RootHeight(current, groundUnderRoot, dt);
            public float RateScale => _useIt ? _pacer.RateScale : 1f;
            public void Apply(Pose pose, in FootFrame frame, Matrix[] scratch)
            {
                if (_useIt) _pacer.Update(frame.Dt, frame.Ground, _predictor, frame.Contacts, frame.Root, frame.ClipTime, frame.TimeScale, frame.RootVelocity, frame.Scale, true);
                MaxScaleSeen = Math.Max(MaxScaleSeen, RateScale); MinScaleSeen = Math.Min(MinScaleSeen, RateScale);
                _inner.Apply(pose, frame, scratch);
                _rig.EvaluateJoints(pose, frame.Root, scratch);
                for (int f = 0; f < 2; f++)
                {
                    bool now = frame.Contacts.Planted(f == 0, frame.ClipTime);
                    if (now && !_was[f] && !_done)
                    {
                        var j = scratch[_rig.IndexOf(f == 0 ? "ankleL" : "ankleR")]; float rest = 1f;
                        var toe = Vector3.Transform(new Vector3(0f, -rest * 0f, FootPitch.ToeRig) + new Vector3(0f, 0f, 0f), j); var heel = Vector3.Transform(new Vector3(0f, 0f, FootPitch.HeelRig), j);
                        float under = frame.Ground.TryGround(j.Translation.X, j.Translation.Z, 1e4f, -1e4f, out var h) ? h.Height : 0f;
                        if (MathF.Abs(under - _flat) > 0.15f && (_down ? under < _flat : under > _flat))
                        {
                            _done = true; FirstError = _pacer.Error;
                            FirstMargin = _down ? _farX - toe.X : Math.Min(heel.X - _edgeX, _farX - toe.X);
                        }
                    }
                    _was[f] = now; if (_done) continue;
                }
                if (frame.Contacts.CycleSeconds > 0.1f) Landings++;
            }
        }

        [Fact]
        public void ThePacerPutsTheFirstLandingWhereItShouldGoSquareOnAtEveryStartingOffset()
        {
            var rigs = RigDb.LoadFromFiles(Find("rigs/humanoid.json"), Find("rigs/child.json")); rigs.Value.TryRig("humanoid", out var rig);
            var clips = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json")); clips.Value.TryClip("walk", out var walk);
            var harness = new LocomotionHarness(rig, walk); var contacts = ClipContacts.Analyse(rig, walk, 0.22f);
            foreach (bool down in new[] { true, false })
            {
                _out.WriteLine(down ? "DOWN: toe tip short of the far edge (cm, human scale); the aim is 5 cm" : "UP: smaller of heel past the edge and toe short of the far edge (cm); the aim is a foot wholly on the tread");
                _out.WriteLine("  offset | without pacer | with pacer (max rate change)");
                for (float off = 0f; off <= 1.101f; off += 0.1f)
                {
                    var g = down ? StairProfile.Down(3f + off, 0.5f, 1f, 6) : StairProfile.Up(3f + off, 0.5f, 1f, 6);
                    var res = new float[2]; var scale = new float[2];
                    for (int k = 0; k < 2; k++)
                    {
                        var solver = new PacedSinkOnly(rig, walk, contacts, k == 1, 3f + off, 4f + off, down, down ? 3f : 0f);
                        harness.Run(new FootScenario { Name = "x", Ground = g, StartX = 0f, Speed = 2.4f, Seconds = 4.5f }, solver);
                        res[k] = solver.FirstMargin * 60f; scale[k] = Math.Max(solver.MaxScaleSeen - 1f, 1f - solver.MinScaleSeen);
                    }
                    _out.WriteLine($"  {off,5:0.0}  | {res[0],8:0.0}      | {res[1],8:0.0}  ({scale[1] * 100f:0}%)");
                    if (down) Assert.InRange(res[1], 0f, 10f);                       // the toe tip lands before the far edge, within 10 cm of it (the aim is 5)
                    else Assert.True(res[1] > 8f, $"up, offset {off:0.0}: the foot is not wholly on the tread ({res[1]:0.0} cm)");
                    Assert.True(scale[1] <= 0.1501f, $"the rate changed by {scale[1] * 100f:0.0} percent");
                }
            }
        }

        [Fact]
        public void TheFirstLandingStaysWhereItShouldGoUpToThirtyFiveDegreesOffSquare()
        {
            var rigs = RigDb.LoadFromFiles(Find("rigs/humanoid.json"), Find("rigs/child.json")); rigs.Value.TryRig("humanoid", out var rig);
            var clips = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json")); clips.Value.TryClip("walk", out var walk);
            var harness = new LocomotionHarness(rig, walk); var contacts = ClipContacts.Analyse(rig, walk, 0.22f);
            foreach (float deg in new[] { 0f, 20f, 35f, -35f })
                foreach (bool down in new[] { true, false })
                {
                    float a = deg * MathF.PI / 180f; var without = new System.Collections.Generic.List<float>(); var with = new System.Collections.Generic.List<float>();
                    for (float off = 0f; off <= 1.101f; off += 0.1f)
                        for (int k = 0; k < 2; k++)
                        {
                            var solver = new PacedSinkOnly(rig, walk, contacts, k == 1, 3f + off, 4f + off, down, down ? 3f : 0f);
                            harness.Run(new FootScenario { Name = "x", Ground = down ? StairProfile.Down(3f + off, 0.5f, 1f, 6) : StairProfile.Up(3f + off, 0.5f, 1f, 6), StartX = 0f, Speed = 2.4f, Seconds = 4.5f / MathF.Cos(a), Heading = a }, solver);
                            (k == 1 ? with : without).Add(solver.FirstMargin * 60f);
                        }
                    string F(System.Collections.Generic.List<float> v) { v.Sort(); return $"{v[0],6:0.0} to {v[^1],6:0.0}"; }
                    _out.WriteLine($"{deg,4:0} deg {(down ? "down" : "up  ")}: without {F(without)} cm, with {F(with)} cm");
                    if (MathF.Abs(deg) <= 35f)
                    {
                        with.Sort();
                        if (down) Assert.True(with[0] > -8f && with[^1] < 12f, $"{deg} degrees down: the toe tip lands {with[0]:0.0} to {with[^1]:0.0} cm from the far edge (aim 5)");
                        else Assert.True(with[0] > 0f, $"{deg} degrees up: the foot is not wholly on the tread ({with[0]:0.0} cm)");
                    }
                }
        }

        [Fact]
        public void OffSquareThePacerFadesAndAtASteepAngleItDoesNothing()
        {
            var rigs = RigDb.LoadFromFiles(Find("rigs/humanoid.json"), Find("rigs/child.json")); rigs.Value.TryRig("humanoid", out var rig);
            var clips = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json")); clips.Value.TryClip("walk", out var walk);
            var harness = new LocomotionHarness(rig, walk); var contacts = ClipContacts.Analyse(rig, walk, 0.22f);
            foreach (float deg in new[] { 0f, 20f, 35f, 50f, 70f, 85f })
            {
                float worst = 0f; float a = deg * MathF.PI / 180f;
                for (float off = 0f; off <= 1.101f; off += 0.275f)
                    foreach (bool down in new[] { true, false })
                    {
                        var solver = new PacedSinkOnly(rig, walk, contacts, true, 3f + off, 4f + off, down, down ? 3f : 0f);
                        harness.Run(new FootScenario { Name = "x", Ground = down ? StairProfile.Down(3f + off, 0.5f, 1f, 6) : StairProfile.Up(3f + off, 0.5f, 1f, 6), StartX = 0f, Speed = 2.4f, Seconds = 4.5f / MathF.Cos(a), Heading = a }, solver);
                        worst = Math.Max(worst, Math.Max(solver.MaxScaleSeen - 1f, 1f - solver.MinScaleSeen));
                    }
                _out.WriteLine($"{deg,3:0} degrees off square: the largest rate change is {worst * 100f:0.0} percent");
                if (deg >= 70f) Assert.True(worst < 0.001f, $"{deg} degrees: the pacer should be silent ({worst * 100f:0.0} percent)");
            }
        }

        [Fact]
        public void OnLevelGroundThePacerDoesNothingAtAll()
        {
            var rigs = RigDb.LoadFromFiles(Find("rigs/humanoid.json"), Find("rigs/child.json")); rigs.Value.TryRig("humanoid", out var rig);
            var clips = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json")); clips.Value.TryClip("walk", out var walk);
            var harness = new LocomotionHarness(rig, walk); var contacts = ClipContacts.Analyse(rig, walk, 0.22f);
            var with = new PacedSinkOnly(rig, walk, contacts, true, 99f, 100f, false, 0f);
            var a = harness.Run(new FootScenario { Name = "flat", Ground = new FlatGround(0f), StartX = 0f, Speed = 2.4f, Seconds = 8f }, with);
            var b = harness.Run(new FootScenario { Name = "flat", Ground = new FlatGround(0f), StartX = 0f, Speed = 2.4f, Seconds = 8f }, new SinkOnlyFootPlanter(rig));
            Assert.Equal(1f, with.MaxScaleSeen); Assert.Equal(1f, with.MinScaleSeen);
            Assert.Equal(b.ToString(), a.ToString().Replace("sink-only + pacer", "sink-only (today)"));       // the same numbers, to the printed digit
        }
    }
}
