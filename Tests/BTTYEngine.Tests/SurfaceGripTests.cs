using System;
using System.IO;
using System.Linq;
using System.Text;
using BTTYEngine.Animation;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class SurfaceGripTests
    {
        const string DefsJson = @"{
          ""elements"":[{""id"":""fire""},{""id"":""water""},{""id"":""soap""}],
          ""materials"":[
            {""id"":""stone"",""friction"":0.6,""slipWet"":0.5,""absorbency"":0},   {""id"":""slate"",""absorbency"":0},
            {""id"":""rubber"",""friction"":0.9,""slipWet"":0.1},
            {""id"":""mystery""},
            {""id"":""plank"",""friction"":0.8,""flammability"":1,""burnTicks"":200}
          ],
          ""rules"":[
            {""id"":""water-stone"",""source"":""water"",""target"":""stone"",""effect"":""wet""},
            {""id"":""water-slate"",""source"":""water"",""target"":""slate"",""effect"":""wet""},
            {""id"":""water-rubber"",""source"":""water"",""target"":""rubber"",""effect"":""wet""},
            {""id"":""water-mystery"",""source"":""water"",""target"":""mystery"",""effect"":""wet""},
            {""id"":""soap-stone"",""source"":""soap"",""target"":""stone"",""effect"":""slick"",""factor"":0.4},
            {""id"":""fire-plank"",""source"":""fire"",""target"":""plank"",""effect"":""ignite"",""chance"":1},
            {""id"":""soap-plank"",""source"":""soap"",""target"":""plank"",""effect"":""slick"",""factor"":0.4},
            {""id"":""soap-mystery"",""source"":""soap"",""target"":""mystery"",""effect"":""slick"",""factor"":0.4}
          ]}";

        static DefinitionDb Db(string json = DefsJson)
        {
            var r = DefinitionDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(json))));
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            return r.Value;
        }

        static readonly Color C = new Color(10, 10, 10);
        const int X = 3, Y = 3, Z = 3;
        static float SurfaceY => Y * Voxel.SIZE + Voxel.HALF_SIZE;
        static float WorldX => X * Voxel.SIZE;
        static float WorldZ => Z * Voxel.SIZE;

        static (VoxelWorld w, DefinitionDb db, ChemistrySim sim, ChemistryGripProbe grip) Setup(string material = "stone")
        {
            var db = Db();
            var w = new VoxelWorld(2, 2, 2);
            w.SetVoxel(X, Y, Z, true, 1, VoxelType.Ground, C, C, db.TryMaterial(material, out var m) ? m.Id : (byte)0);
            var sim = new ChemistrySim(w, db);
            return (w, db, sim, new ChemistryGripProbe(w, db, sim));
        }

        static float Grip(ChemistryGripProbe g) { Assert.True(g.TryGrip(WorldX, WorldZ, SurfaceY, out float mu)); return mu; }

        static void Run(ChemistrySim sim, int steps)
        {
            for (int i = 0; i < steps; i++)
                sim.Step(new SimStep(i, 1f / 30f, SimRng.SplitMix64(1UL ^ SimRng.SplitMix64((ulong)i))));
        }

        // ---------------------------------------------------------------- definitions

        [Fact]
        public void FrictionAndSlipWetLoadAndValidate()
        {
            var db = Db();
            Assert.True(db.TryMaterial("stone", out var stone));
            Assert.Equal(0.6f, stone.Friction, 3);
            Assert.Equal(0.5f, stone.SlipWet, 3);
            Assert.True(db.TryMaterial("mystery", out var none));
            Assert.Equal(0f, none.Friction);

            var bad = DefinitionDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(
                @"{""materials"":[{""id"":""a"",""friction"":-1},{""id"":""b"",""friction"":0.5,""slipWet"":2}]}"))));
            Assert.Contains(bad.Diagnostics, d => d.Code == "DEF018");
            Assert.Contains(bad.Diagnostics, d => d.Code == "DEF019");
        }

        [Fact]
        public void ASlickRuleNeedsAFactorBelowOneAndAMaterialWithFriction()
        {
            string json = @"{""elements"":[{""id"":""soap""}],""materials"":[{""id"":""stone""}],
              ""rules"":[{""id"":""s"",""source"":""soap"",""target"":""stone"",""effect"":""slick"",""factor"":1.5}]}";
            var db = Db(json);
            var diags = ChemistryRules.Validate(db);
            Assert.Contains(diags, d => d.Code == "CHEM007");
            Assert.Contains(diags, d => d.Code == "CHEM008");
            Assert.DoesNotContain(ChemistryRules.Validate(Db()), d => d.Severity == BTTYEngine.Diagnostics.Severity.Error);
        }

        // ---------------------------------------------------------------- grip

        [Fact]
        public void GripFallsWithWaterFallsAgainWithSoapAndMultiplies()
        {
            var (_, _, sim, g) = Setup();
            float dry = Grip(g);
            Assert.Equal(0.6f, dry, 3);

            sim.Apply("water", X, Y, Z);
            float wet = Grip(g);
            Assert.Equal(0.6f * 0.5f, wet, 3);       // slipWet 0.5 at full wet

            sim.Apply("soap", X, Y, Z);
            float soapyWet = Grip(g);
            Assert.Equal(0.6f * 0.5f * 0.4f, soapyWet, 3);   // the two multiply
            Assert.True(soapyWet < wet && wet < dry);
        }

        [Fact]
        public void SoapAloneIsSlipperyAndItOutlastsWater()
        {
            var (_, _, sim, g) = Setup();
            sim.Apply("soap", X, Y, Z);
            Assert.Equal(0.6f * 0.4f, Grip(g), 3);

            sim.Apply("water", X, Y, Z);
            Run(sim, sim.WetSteps + 10);            // water has dried
            Assert.Equal(0, sim.WetLevel(X, Y, Z));
            Assert.True(sim.SlickLevel(X, Y, Z) > 200);
            Assert.True(Grip(g) < 0.6f * 0.5f);     // soap still on
        }

        [Fact]
        public void ASoapCoatWearsOffAndTheCellLeavesTheLayer()
        {
            var (_, db, sim, g) = Setup();
            sim.SlickSteps = 40;
            int changes = 0; bool lastSlick = false;
            sim.SlickChanged += (x, y, z, s) => { changes++; lastSlick = s; };
            sim.Apply("soap", X, Y, Z);
            Run(sim, 80);
            Assert.Equal(0, sim.SlickLevel(X, Y, Z));
            Assert.Equal(0.6f, Grip(g), 3);
            Assert.Equal(2, changes); Assert.False(lastSlick);
            Assert.Equal(new ChemistrySim(new VoxelWorld(2, 2, 2), db).StateHash(), sim.StateHash());
        }

        [Fact]
        public void MaterialsWithNoFrictionDataReportNoGripAndTakeNoCoat()
        {
            var (_, _, sim, g) = Setup("mystery");
            Assert.False(g.TryGrip(WorldX, WorldZ, SurfaceY, out _));
            Assert.False(sim.Apply("soap", X, Y, Z));
            sim.Apply("water", X, Y, Z);
            Assert.False(g.TryGrip(WorldX, WorldZ, SurfaceY, out _));
        }

        [Fact]
        public void StoneThatHoldsNoLiquidStillGetsASurfaceFilmButOnlyWithFrictionData()
        {
            var (w, db, sim, g) = Setup();                // stone has absorbency 0 and friction 0.6
            sim.Apply("water", X, Y, Z);
            Assert.Equal(255, sim.WetLevel(X, Y, Z));
            Assert.Equal(0.3f, Grip(g), 3);

            // slate has neither friction data nor absorbency: unchanged, nothing is wetted
            w.SetVoxel(4, Y, Z, true, 1, VoxelType.Ground, C, C, db.TryMaterial("slate", out var slate) ? slate.Id : (byte)0);
            sim.Apply("water", 4, Y, Z);
            Assert.Equal(0, sim.WetLevel(4, Y, Z));
        }

        [Fact]
        public void WaterTakesLessGripOffAMaterialThatShedsIt()
        {
            var (_, _, sim, g) = Setup("rubber");
            sim.Apply("water", X, Y, Z);
            Assert.Equal(0.9f * 0.9f, Grip(g), 3);
        }

        [Fact]
        public void FireBurnsACoatingOff()
        {
            var (_, _, sim, g) = Setup("plank");
            sim.Apply("soap", X, Y, Z);
            Assert.True(sim.SlickLevel(X, Y, Z) > 0);
            sim.Apply("fire", X, Y, Z);
            Run(sim, 1);
            Assert.Equal(0, sim.SlickLevel(X, Y, Z));
            Assert.Equal(0.8f, Grip(g), 3);
        }

        [Fact]
        public void DryingACellRestoresItsGripAtOnce()
        {
            var (_, db, sim, g) = Setup();
            sim.Apply("water", X, Y, Z); sim.Apply("soap", X, Y, Z);
            Assert.True(Grip(g) < 0.2f);
            Assert.True(sim.Dry(X, Y, Z));
            Assert.Equal(0.6f, Grip(g), 3);
            Assert.False(sim.Dry(X, Y, Z));                                   // nothing left to wipe
            Run(sim, 1);
            Assert.Equal(new ChemistrySim(new VoxelWorld(2, 2, 2), db).StateHash(), sim.StateHash());
        }

        [Fact]
        public void TheSlickStateIsPartOfTheStateHash()
        {
            var (_, db, a, _) = Setup(); var (_, _, b, _) = Setup();
            Assert.Equal(a.StateHash(), b.StateHash());
            a.Apply("soap", X, Y, Z);
            Assert.NotEqual(a.StateHash(), b.StateHash());
        }

        [Fact]
        public void GripOnOpenAirOrOutsideTheWorldIsNoData()
        {
            var (_, _, _, g) = Setup();
            Assert.False(g.TryGrip(0f, 0f, 10f, out _));
            Assert.False(g.TryGrip(-5f, -5f, 0.25f, out _));
        }

        // ---------------------------------------------------------------- model

        [Fact]
        public void SlipSpeedIsLowerGoingDownThanUpAndLowerWetThanDry()
        {
            var m = new SlipModel();
            float down = m.SlipSpeed(0.3f, 0f, 0.5f), flat = m.SlipSpeed(0.3f, 0f, 0f), up = m.SlipSpeed(0.3f, 0f, -0.5f);
            Assert.True(down < flat && flat < up);
            Assert.True(m.SlipSpeed(0.6f, 0f, 0.5f) > m.SlipSpeed(0.3f, 0f, 0.5f));
            Assert.True(m.SlipSpeed(0.3f, 2f, 0.5f) < down);   // turning hard slips sooner
        }

        [Fact]
        public void TurningHarderThanTheCapAsksForNoMoreGrip()
        {
            var m = new SlipModel();
            Assert.Equal(m.Needed(3f, m.MaxTurnRate, 0f), m.Needed(3f, 50f, 0f));
            Assert.True(m.Needed(3f, 1f, 0f) < m.Needed(3f, 3f, 0f));
        }

        [Fact]
        public void NeededGripAtTheSlipSpeedEqualsTheGripThereIs()
        {
            var m = new SlipModel();
            foreach (float mu in new[] { 0.2f, 0.3f, 0.6f })
                foreach (float grad in new[] { -0.5f, 0f, 0.5f })
                {
                    float v = m.SlipSpeed(mu, 0.3f, grad);
                    if (v <= 0f) continue;
                    Assert.Equal(mu, m.Needed(v, 0.3f, grad), 3);
                }
            Assert.Equal(0f, m.SlipSpeed(0.05f, 0f, 0f));   // too slick to even creep
        }

        // ---------------------------------------------------------------- monitor

        [Fact]
        public void TheMonitorRaisesOncePerEpisodeAndRearmsAfterASafeFootfall()
        {
            var mon = new SlipMonitor();
            int raised = 0; mon.Slipped += e => raised++;
            float t = 0f;
            for (int i = 0; i < 6; i++) mon.Footfall(t += 0.1f, 6f, 0f, 0.5f, 0.3f);   // running on slick stairs
            Assert.Equal(1, raised);                                                    // within the cooldown: one event
            mon.Footfall(t += 0.3f, 1f, 0f, 0f, 0.6f);                                  // a safe, slow footfall
            mon.Footfall(t += 0.3f, 6f, 0f, 0.5f, 0.3f);
            Assert.Equal(2, raised);
            Assert.Equal(2, mon.Episodes);
        }

        [Fact]
        public void TheMonitorIgnoresSurfacesWithNoGripData()
        {
            var mon = new SlipMonitor();
            int raised = 0; mon.Slipped += e => raised++;
            for (int i = 0; i < 5; i++) mon.Footfall(i, 20f, 0f, 1f, 0f);
            Assert.Equal(0, raised);
            Assert.False(mon.HasLast);
        }

        // ---------------------------------------------------------------- stairs end to end

        // One footfall per stride down (or up) a flight, each checked against the grip probe and the slope found in the ground probe.
        static int Episodes(StairProfile stairs, IGripProbe grip, float speed, out float firstSlipSpeed)
        {
            var mon = new SlipMonitor();
            float stride = 1.07f, t = 0f; firstSlipSpeed = float.NaN;
            float dir = stairs.Descending ? 1f : 1f;
            for (float x = stairs.StartX - 3f; x < stairs.StartX + stairs.Length + 2f; x += stride * dir)
            {
                var pos = new Vector3(x, stairs.HeightAt(x), 0f);
                float grad = GroundSlope.Down(stairs, pos, Vector3.UnitX, 1f);
                grip.TryGrip(x, 0f, pos.Y, out float mu);
                var e = mon.Footfall(t += stride / speed, speed, 0f, grad, mu);
                if (e.Slipped && float.IsNaN(firstSlipSpeed)) firstSlipSpeed = speed;
            }
            return mon.Episodes;
        }

        [Fact]
        public void WalkingWetStairsDownIsSafeAndRunningThemSlips()
        {
            var stairs = StairProfile.Down(0f, 0.5f, 1f, 6);
            var dry = new UniformGrip(0.6f); var wet = new UniformGrip(0.6f * 0.5f);
            Assert.Equal(0, Episodes(stairs, dry, 2.4f, out _));
            Assert.Equal(0, Episodes(stairs, dry, 6f, out _));          // dry stone is fine even running
            Assert.Equal(0, Episodes(stairs, wet, 2.4f, out _));        // careful on wet stone
            Assert.True(Episodes(stairs, wet, 4.5f, out _) >= 1);       // running on wet stone
        }

        [Fact]
        public void TheSpeedWhereWetStairsFirstSlipMatchesTheModel()
        {
            var stairs = StairProfile.Down(0f, 0.5f, 1f, 6);
            var wet = new UniformGrip(0.3f);
            float expected = new SlipModel().SlipSpeed(0.3f, 0f, 0.5f);
            float found = float.NaN;
            for (float v = 0.5f; v <= 10f; v += 0.05f)
            {
                Episodes(stairs, wet, v, out float s);
                if (!float.IsNaN(s)) { found = v; break; }
            }
            Assert.InRange(found, expected, expected + 0.1f);
        }

        [Fact]
        public void SoapMakesTheSameStairsSlipAtAWalk()
        {
            var stairs = StairProfile.Down(0f, 0.5f, 1f, 6);
            var soapy = new UniformGrip(0.6f * 0.5f * 0.4f);
            Assert.True(Episodes(stairs, soapy, 2.4f, out _) >= 1);
        }

        [Fact]
        public void GoingUpIsSaferThanGoingDownOnTheSameWetStairs()
        {
            var wet = new UniformGrip(0.3f);
            var down = StairProfile.Down(0f, 0.5f, 1f, 6); var up = StairProfile.Up(0f, 0.5f, 1f, 6);
            Assert.True(Episodes(down, wet, 4f, out _) >= 1);
            Assert.Equal(0, Episodes(up, wet, 4f, out _));
        }

        sealed class Contacts : IContactSource
        {
            public bool L, R;
            public bool Planted(bool left, float clipTime) => left ? L : R;
            public float SecondsToPlanted(bool left, float clipTime) => 0f;
            public float SecondsSincePlanted(bool left, float clipTime) => 0f;
        }

        [Fact]
        public void TheFootfallDetectorReportsEachTouchdownOnceAndNotTheFirstLook()
        {
            var c = new Contacts { L = true }; var d = new FootfallDetector();
            Assert.False(d.Update(c, 0f, out _, out _));               // already planted when first seen: not a touchdown
            c.L = false; Assert.False(d.Update(c, 0.1f, out _, out _));
            c.R = true; Assert.True(d.Update(c, 0.2f, out bool l, out bool r)); Assert.False(l); Assert.True(r);
            Assert.False(d.Update(c, 0.3f, out _, out _));             // still planted: no new event
            c.L = true; Assert.True(d.Update(c, 0.4f, out l, out r)); Assert.True(l); Assert.False(r);
        }

        [Fact]
        public void PackageParamsSetTheSlipModel()
        {
            var spec = StairsSpec.From(new System.Collections.Generic.Dictionary<string, float> { ["slipBase"] = 0.2f, ["slipSpeed"] = 0.1f, ["slipSlope"] = 0.3f });
            var m = new SlipModel(); spec.ApplyTo(m);
            Assert.Equal(0.2f, m.Base); Assert.Equal(0.1f, m.KSpeed); Assert.Equal(0.3f, m.SlopeK);
            Assert.Equal(0.04f, m.KTurn);                               // untouched keys keep the defaults
        }

        [Fact]
        public void GroundSlopeReadsDownPositiveAndUpNegative()
        {
            var down = StairProfile.Down(0f, 0.5f, 1f, 4); var up = StairProfile.Up(0f, 0.5f, 1f, 4);
            Assert.Equal(0.5f, GroundSlope.Down(down, new Vector3(0.5f, down.HeightAt(0.5f), 0f), Vector3.UnitX, 1f), 3);
            Assert.Equal(-0.5f, GroundSlope.Down(up, new Vector3(0.5f, up.HeightAt(0.5f), 0f), Vector3.UnitX, 1f), 3);
            Assert.Equal(0f, GroundSlope.Down(new FlatGround(0f), new Vector3(0.5f, 0f, 0f), Vector3.UnitX, 1f), 3);
        }
    }
}
