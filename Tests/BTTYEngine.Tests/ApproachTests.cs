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
    }
}
