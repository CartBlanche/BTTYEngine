using System;
using System.IO;
using System.Text;
using BTTYEngine.Animation;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class RadiantHeatTests
    {
        const string DefsJson = @"{
          ""elements"":[{""id"":""fire"",""radiant"":{""radius"":3.5,""scale"":0.35}},{""id"":""water""}],
          ""materials"":[
            {""id"":""cloth"",""flammability"":0.5,""burnTicks"":300,""ignitionHeat"":4,""dryBoost"":8,""burnsInto"":""ash""},
            {""id"":""wood"",""flammability"":0.5,""burnTicks"":300},
            {""id"":""ash""}
          ],
          ""rules"":[
            {""id"":""fire-cloth"",""source"":""fire"",""target"":""cloth"",""effect"":""ignite"",""chance"":0.2},
            {""id"":""fire-wood"",""source"":""fire"",""target"":""wood"",""effect"":""ignite"",""chance"":0.2},
            {""id"":""water-cloth"",""source"":""water"",""target"":""cloth"",""effect"":""wet""},
            {""id"":""water-fire"",""source"":""water"",""target"":""fire"",""effect"":""extinguish""}
          ]}";

        static DefinitionDb Db(string json = DefsJson)
        {
            var r = DefinitionDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(json))));
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            return r.Value;
        }

        static (ChemistrySim sim, AirField air, HeatSystem heat, DefinitionDb db) World()
        {
            var db = Db(); var w = new VoxelWorld(2, 2, 2);
            var sim = new ChemistrySim(w, db);
            var air = new AirField(); db.TryElement("fire", out var fire); air.SetProfile(fire);
            return (sim, air, new HeatSystem(air, sim), db);
        }

        static ChemistryBody Person(DefinitionDb db, Vector3 feet, string mat = "cloth", float height = 2.9f)
        {
            db.TryMaterial(mat, out var m);
            return new ChemistryBody(feet + new Vector3(0f, height * 0.5f, 0f), 0.3f, m.Id) { Height = height };
        }

        static void Run(HeatSystem heat, ChemistrySim sim, int steps)
        {
            for (int i = 0; i < steps; i++)
            {
                var st = new SimStep(i, 1f / 30f, SimRng.SplitMix64((ulong)i));
                sim.Step(st); heat.Step(st);
            }
        }

        // ---------------------------------------------------------------- definitions

        [Fact]
        public void RadiantAndIgnitionDataLoadAndBadValuesAreRejected()
        {
            var db = Db(); db.TryElement("fire", out var fire); db.TryMaterial("cloth", out var cloth); db.TryMaterial("wood", out var wood);
            Assert.Equal(3.5f, fire.RadiantRadius); Assert.Equal(0.35f, fire.RadiantScale);
            Assert.Equal(4f, cloth.IgnitionHeat); Assert.Equal(0f, wood.IgnitionHeat);
            var bad = DefinitionDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(
                @"{""elements"":[{""id"":""a"",""radiant"":{""radius"":-1}},{""id"":""b"",""radiant"":{""radius"":2,""scale"":0}}],""materials"":[{""id"":""m"",""ignitionHeat"":-2,""dryBoost"":0.5}]}"))));
            foreach (var code in new[] { "DEF044", "DEF045", "DEF046", "DEF047" }) Assert.Contains(bad.Diagnostics, d => d.Code == code);
        }

        // ---------------------------------------------------------------- the radiant query

        [Fact]
        public void RadiantHeatFallsWithDistanceIsZeroBeyondTheRadiusAndSaturatesBelowOne()
        {
            var (_, air, _, _) = World();
            air.Heat.Add(new Vector3(5f, 1f, 5f), 6f);
            float near = air.Heat.RadiantAt(new Vector3(5.5f, 1f, 5f)), mid = air.Heat.RadiantAt(new Vector3(7f, 1f, 5f)), far = air.Heat.RadiantAt(new Vector3(8.4f, 1f, 5f));
            Assert.True(near > mid && mid > far && far > 0f);
            Assert.True(near < 1f);
            Assert.Equal(0f, air.Heat.RadiantAt(new Vector3(9.1f, 1f, 5f)));
            Assert.Equal(air.Heat.RadiantAt(new Vector3(5f, 1f, 7f)), air.Heat.RadiantAt(new Vector3(5f, 3f, 5f)), 4);          // three dimensional: the same distance up or sideways
            air.Heat.Add(new Vector3(5f, 1f, 5f), 60f);
            Assert.InRange(air.Heat.RadiantAt(new Vector3(5.2f, 1f, 5f)), 0.99f, 1f);
        }

        [Fact]
        public void NoRadiantDataMeansNoRadiantHeatAnywhere()
        {
            var air = new AirField(); air.Heat.Add(new Vector3(1f, 1f, 1f), 10f);
            Assert.Equal(0f, air.Heat.RadiantAt(new Vector3(1f, 1f, 1f)));
        }

        [Fact]
        public void ASourceNeverWarmsItsOwnerButWarmsEveryoneElse()
        {
            var (_, air, _, _) = World();
            var me = new object(); var other = new object();
            air.Heat.Add(new Vector3(5f, 1f, 5f), 2f, me);
            Assert.Equal(0f, air.Heat.RadiantAt(new Vector3(5.4f, 1f, 5f), me));
            Assert.True(air.Heat.RadiantAt(new Vector3(5.4f, 1f, 5f), other) > 0.2f);
            Assert.True(air.Heat.RadiantAt(new Vector3(5.4f, 1f, 5f)) > 0.2f);
        }

        [Fact]
        public void ManyBurningCellsMergeIntoFewPointsAndStillAddUp()
        {
            var (_, air, _, _) = World();
            float one;
            air.Heat.Add(new Vector3(5f, 1f, 5f), 1f); one = air.Heat.RadiantAt(new Vector3(6.5f, 1f, 5f));
            air.Heat.Clear();
            for (int i = 0; i < 9; i++) air.Heat.Add(new Vector3(5f + (i % 3) * 0.15f, 1f, 5f + (i / 3) * 0.15f), 1f);
            Assert.True(air.Heat.RadiantAt(new Vector3(6.5f, 1f, 5f)) > one * 2f);
        }

        // ---------------------------------------------------------------- heat exposure

        static float[] Samples(float v, int n = 4) { var s = new float[n]; Array.Fill(s, v); return s; }

        [Fact]
        public void ADryBodyInFullHeatIgnitesAfterAboutIgnitionHeatSeconds()
        {
            var (sim, _, _, db) = World();
            var b = Person(db, Vector3.Zero); sim.AddBody(b);
            float t = 0f; var s = Samples(1f);
            while (!b.IsBurning && t < 20f) { sim.Expose(b, s, 1f / 30f); t += 1f / 30f; }
            Assert.True(b.IsBurning);
            Assert.InRange(t, 3.6f, 4.8f);                       // ignitionHeat 4 less the cooling that does not apply at full exposure
        }

        [Fact]
        public void AWetBodyDoesNotHeatAndALightExposureNeverIgnites()
        {
            var (sim, _, _, db) = World();
            var wet = Person(db, Vector3.Zero); sim.AddBody(wet); sim.ApplyToBody("water", wet);
            for (int i = 0; i < 600; i++) sim.Expose(wet, Samples(1f), 1f / 30f);
            Assert.False(wet.IsBurning); Assert.Equal(0f, wet.Heat);

            var edge = Person(db, Vector3.Zero); sim.AddBody(edge);
            for (int i = 0; i < 3000; i++) sim.Expose(edge, Samples(0.3f), 1f / 30f);
            Assert.False(edge.IsBurning);
        }

        [Fact]
        public void HeatCoolsWhenTheFireIsLeftAndOnlyMaterialsWithIgnitionHeatEverIgnite()
        {
            var (sim, _, _, db) = World();
            var b = Person(db, Vector3.Zero); sim.AddBody(b);
            for (int i = 0; i < 60; i++) sim.Expose(b, Samples(1f), 1f / 30f);
            float hot = b.Heat; Assert.True(hot > 0.3f && !b.IsBurning);
            for (int i = 0; i < 60; i++) sim.Expose(b, Samples(0f), 1f / 30f);
            Assert.True(b.Heat < hot * 0.4f);

            var crate = Person(db, Vector3.Zero, "wood", 1f); sim.AddBody(crate);
            for (int i = 0; i < 3000; i++) sim.Expose(crate, Samples(1f), 1f / 30f);
            Assert.False(crate.IsBurning);
        }

        [Fact]
        public void TheFlamesStartAtTheHighestWarmSampleClimbAndAreCapped_AndPuttingOutResetsThem()
        {
            var (sim, _, _, db) = World();
            var b = Person(db, Vector3.Zero); sim.AddBody(b);
            var low = new float[] { 0.6f, 1f, 0.2f, 0f };
            for (int i = 0; i < 400 && !b.IsBurning; i++) sim.Expose(b, low, 1f / 30f);
            Assert.True(b.IsBurning);
            Assert.Equal(0.375f, b.FireLevel, 3);                // sample 1 of 4: (1 + 0.5) / 4
            var (_, _, heat, _) = World();
            for (int i = 0; i < 30 * 5; i++) sim.Step(new SimStep(i, 1f / 30f, SimRng.SplitMix64((ulong)i)));
            Assert.True(b.FireLevel > 0.375f + 0.2f);            // climbing
            for (int i = 0; i < 30 * 30; i++) sim.Step(new SimStep(i, 1f / 30f, SimRng.SplitMix64((ulong)i)));
            Assert.True(b.FireLevel <= 1f);
            sim.ApplyToBody("water", b);
            Assert.False(b.IsBurning); Assert.Equal(0f, b.FireLevel);
        }

        [Fact]
        public void HeatDriesAWetBodyFasterAndAManagedWetnessIsNeverDrained()
        {
            double Seconds(float exposure, bool managed)
            {
                var (sim, _, _, db) = World(); sim.WetSteps = 300;
                var b = Person(db, Vector3.Zero); b.WetManaged = managed; sim.AddBody(b); sim.ApplyToBody("water", b);
                int steps = 0;
                for (; steps < 3000 && b.Wet > 0; steps++)
                {
                    sim.Expose(b, Samples(exposure), 1f / 30f);
                    sim.Step(new SimStep(steps, 1f / 30f, SimRng.SplitMix64((ulong)steps)));
                }
                return steps;
            }
            double plain = Seconds(0f, false), hot = Seconds(1f, false);
            Assert.True(hot < plain / 4, $"hot {hot} plain {plain}");
            Assert.Equal(3000, Seconds(0f, true));               // a managed wetness stays as the owner set it
        }

        // ---------------------------------------------------------------- the system

        [Fact]
        public void StandingByAPointFireDriesThenIgnitesAndHoldingATorchDoesNot()
        {
            var (sim, air, heat, db) = World();
            var hero = Person(db, new Vector3(5f, 0f, 5f)); sim.AddBody(hero);
            heat.Add(new PointHeat(new Vector3(5.5f, 0.3f, 5f), 6f));
            Run(heat, sim, 30 * 10);
            Assert.True(hero.IsBurning);

            var (sim2, air2, heat2, db2) = World();
            var holder = Person(db2, new Vector3(5f, 0f, 5f)); sim2.AddBody(holder);
            heat2.Add(new PointHeat(new Vector3(5.4f, 1.5f, 5f), 3f) { Owner = holder });      // the torch he holds
            Run(heat2, sim2, 30 * 60);
            Assert.False(holder.IsBurning); Assert.Equal(0f, holder.Heat);
        }

        [Fact]
        public void AFireAFewUnitsAwayWarmsButDoesNotIgnite_AndAWetBodyIsDriedFirst()
        {
            var (sim, air, heat, db) = World();
            var far = Person(db, new Vector3(8f, 0f, 5f)); sim.AddBody(far);
            heat.Add(new PointHeat(new Vector3(5f, 0.3f, 5f), 6f));
            Run(heat, sim, 30 * 60);
            Assert.False(far.IsBurning);

            var (sim2, air2, heat2, db2) = World(); sim2.WetSteps = 3000;
            var wet = Person(db2, new Vector3(5.5f, 0f, 5f)); sim2.AddBody(wet); sim2.ApplyToBody("water", wet);
            heat2.Add(new PointHeat(new Vector3(5f, 0.3f, 5f), 6f));
            Run(heat2, sim2, 30 * 4);
            Assert.False(wet.IsBurning);                         // still drying
            bool ever = false;
            for (int i = 0; i < 30 * 40; i++) { var st = new SimStep(i + 1000, 1f / 30f, SimRng.SplitMix64((ulong)i)); sim2.Step(st); heat2.Step(st); ever |= wet.IsBurning; }
            Assert.True(ever);                                   // dry, then heat, then fire
        }

        [Fact]
        public void BurningCellsAreHeatToo()
        {
            var db = Db(); var w = new VoxelWorld(2, 2, 2); var sim = new ChemistrySim(w, db);
            var air = new AirField(); db.TryElement("fire", out var fire); air.SetProfile(fire);
            var heat = new HeatSystem(air, sim); heat.Add(new ChemistryHeat(sim));
            db.TryMaterial("wood", out var wood);
            for (int y = 3; y < 6; y++) { w.SetVoxel(10, y, 10, true, 1, VoxelType.Ground, Color.Gray, Color.Gray, wood.Id); sim.Apply("fire", 10, y, 10); }
            heat.Rebuild();
            Assert.True(air.Heat.RadiantAt(new Vector3(10f * Voxel.SIZE + 0.5f, 3f * Voxel.SIZE, 10f * Voxel.SIZE)) > 0.3f);
        }

        [Fact]
        public void TheRadiantQueryAndBodyExposureDoNotAllocateOnceWarm_AndAreDeterministic()
        {
            var (sim, air, heat, db) = World();
            var hero = Person(db, new Vector3(5f, 0f, 5f)); hero.WetManaged = true; hero.Wet = 255; sim.AddBody(hero);
            for (int i = 0; i < 40; i++) air.Heat.Add(new Vector3(5.5f + (i % 5) * 0.3f, 0.3f, 5f + (i / 5) * 0.3f), 1f);
            for (int i = 0; i < 5; i++) { heat.ExposeBodies(1f / 30f); air.Heat.RadiantAt(hero.Position); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            float sink = 0f;
            for (int i = 0; i < 300; i++) { heat.ExposeBodies(1f / 30f); sink += air.Heat.RadiantAt(hero.Position, hero); }
            long used = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(used < 2048, $"allocated {used} bytes");
            Assert.True(sink >= 0f);

            float A() { var (s2, a2, h2, d2) = World(); var p = Person(d2, new Vector3(5f, 0f, 5f)); s2.AddBody(p); h2.Add(new PointHeat(new Vector3(5.5f, 0.3f, 5f), 6f)); Run(h2, s2, 100); return p.Heat; }
            Assert.Equal(A(), A());
        }

        // ---------------------------------------------------------------- the pat-down

        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return Path.Combine(dir, "Demos", "Defs", rel);
        }

        static Skeleton Rig()
        {
            var r = RigDb.LoadFromFiles(Find("rigs/humanoid.json"), Find("rigs/child.json")); Assert.True(r.Ok);
            r.Value.TryRig("humanoid", out var rig); return rig;
        }

        static (PatDown pat, Skeleton rig, TwoBoneIk l, TwoBoneIk r) Pat()
        {
            var rig = Rig();
            return (new PatDown(), rig, new TwoBoneIk(rig, "shoulderL", "elbowL", "handL"), new TwoBoneIk(rig, "shoulderR", "elbowR", "handR"));
        }

        static Matrix Root => Matrix.CreateScale(0.22f) * Matrix.CreateTranslation(0f, 0f, 0f);

        [Fact]
        public void PatDownAtWeightZeroLeavesThePoseExactlyAlone()
        {
            var (pat, rig, l, r) = Pat();
            var pose = rig.NewPose(); var copy = rig.NewPose(); var scratch = new Matrix[rig.JointCount];
            pat.ApplyBend(pose, rig.IndexOf("spine")); pat.ApplyHands(rig, pose, Root, scratch, l, r);
            for (int i = 0; i < pose.Rotations.Length; i++) Assert.Equal(copy.Rotations[i], pose.Rotations[i]);
            Assert.False(pat.Patting);
        }

        [Fact]
        public void PatDownPutsTheHandsAtTheFiresLevelAndBendsMoreForALowFire()
        {
            var (pat, rig, l, r) = Pat();
            var scratch = new Matrix[rig.JointCount]; int hl = rig.IndexOf("handL"), hr = rig.IndexOf("handR");
            float Height(float level, out float bend)
            {
                var p = new PatDown();
                for (int i = 0; i < 40; i++) p.Update(1f / 60f, true, level);
                var pose = rig.NewPose(); p.ApplyBend(pose, rig.IndexOf("spine")); p.ApplyHands(rig, pose, Root, scratch, l, r);
                bend = p.Bend; rig.EvaluateJoints(pose, Root, scratch);
                return (scratch[hl].Translation.Y + scratch[hr].Translation.Y) * 0.5f;
            }
            float hiH = Height(0.8f, out float hiBend), midH = Height(0.5f, out float midBend), loH = Height(0.2f, out float loBend);
            Assert.True(hiH > midH && midH > loH, $"{hiH} {midH} {loH}");
            Assert.True(loBend > midBend && midBend > hiBend);
            Assert.Equal(0f, hiBend);
        }

        [Fact]
        public void APatDownHandThatHoldsSomethingIsLeftAloneAndTheOtherStillPats()
        {
            var (pat, rig, l, r) = Pat();
            for (int i = 0; i < 40; i++) pat.Update(1f / 60f, true, 0.5f);
            var scratch = new Matrix[rig.JointCount]; var pose = rig.NewPose(); var rest = rig.NewPose();
            pat.ApplyHands(rig, pose, Root, scratch, l, r, leftFree: false, rightFree: true);
            Assert.Equal(rest.Rotations[l.Root], pose.Rotations[l.Root]); Assert.Equal(rest.Rotations[l.Mid], pose.Rotations[l.Mid]);
            Assert.NotEqual(rest.Rotations[r.Root], pose.Rotations[r.Root]);
        }

        [Fact]
        public void PatDownEasesInAndOutAndTheHandsFollowTheFlamesUp()
        {
            var pat = new PatDown { EaseSeconds = 0.5f };
            pat.Update(0.25f, true, 0.2f); Assert.InRange(pat.Weight, 0.49f, 0.51f);
            for (int i = 0; i < 300; i++) pat.Update(1f / 60f, true, 0.2f);
            Assert.Equal(1f, pat.Weight); Assert.InRange(pat.Level, 0.19f, 0.21f);
            for (int i = 0; i < 300; i++) pat.Update(1f / 60f, true, 0.8f);
            Assert.InRange(pat.Level, 0.79f, 0.81f);
            for (int i = 0; i < 300; i++) pat.Update(1f / 60f, false, 0.8f);
            Assert.False(pat.Patting);
        }
    }
}
