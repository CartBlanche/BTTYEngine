using System;
using System.IO;
using System.Text;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class AirFieldTests
    {
        const string DefsJson = @"{
          ""elements"":[{""id"":""fire"",""plume"":{""speed"":4,""height"":1.2,""radius"":0.5,""countFull"":4}},{""id"":""water""}],
          ""materials"":[{""id"":""grass"",""flammability"":0.6,""burnTicks"":200}],
          ""rules"":[
            {""id"":""fire-grass"",""source"":""fire"",""target"":""grass"",""effect"":""ignite"",""chance"":0.0001},
            {""id"":""water-fire"",""source"":""water"",""target"":""fire"",""effect"":""extinguish""},
            {""id"":""water-grass"",""source"":""water"",""target"":""grass"",""effect"":""wet""}
          ]}";

        static DefinitionDb Db(string json = DefsJson)
        {
            var r = DefinitionDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(json))));
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            return r.Value;
        }

        static readonly Color C = new Color(10, 10, 10);

        // A patch of burning grass (n cells in a column, so the field sees n), in a world, with the heat field attached.
        static (ChemistrySim sim, AirField air, HeatSystem heat, VoxelWorld w, DefinitionDb db) Fire(int cellsInColumn = 4)
        {
            var db = Db(); var w = new VoxelWorld(2, 2, 2);
            var sim = new ChemistrySim(w, db);
            var air = new AirField(); db.TryElement("fire", out var fire); air.SetProfile(fire);
            var heat = new HeatSystem(air); heat.Add(new ChemistryHeat(sim));
            db.TryMaterial("grass", out var grass);
            for (int y = 3; y < 3 + cellsInColumn; y++) { w.SetVoxel(10, y, 10, true, 1, VoxelType.Ground, C, C, grass.Id); sim.Apply("fire", 10, y, 10); }
            heat.Rebuild();
            return (sim, air, heat, w, db);
        }

        static Vector3 Above(float h, float side = 0f, int cells = 4) => new Vector3(10 * Voxel.SIZE + side, (3 + cells) * Voxel.SIZE - Voxel.HALF_SIZE + h, 10 * Voxel.SIZE);

        [Fact]
        public void NoFireNoWindMeansNoAirMovementAnywhere()
        {
            var air = new AirField();
            Assert.Equal(Vector3.Zero, air.VelocityAt(new Vector3(3f, 2f, 5f)));
            var (_, a, _, _, _) = Fire();
            Assert.Equal(Vector3.Zero, new AirField().VelocityAt(Above(1f)));
            Assert.True(a.Heat.Any);
        }

        [Fact]
        public void TheDefinitionsCarryThePlumeAndRejectBadOnes()
        {
            var db = Db(); db.TryElement("fire", out var fire);
            Assert.Equal(4f, fire.PlumeSpeed); Assert.Equal(1.2f, fire.PlumeHeight); db.TryElement("water", out var water); Assert.Equal(0f, water.PlumeSpeed);
            var bad = DefinitionDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(@"{""elements"":[{""id"":""f"",""plume"":{""speed"":-1}},{""id"":""g"",""plume"":{""speed"":2,""height"":0,""radius"":0,""countFull"":0}}]}"))));
            Assert.Contains(bad.Diagnostics, d => d.Code == "DEF040"); Assert.Contains(bad.Diagnostics, d => d.Code == "DEF041");
            Assert.Contains(bad.Diagnostics, d => d.Code == "DEF042"); Assert.Contains(bad.Diagnostics, d => d.Code == "DEF043");
        }

        [Fact]
        public void TheUpdraftIsZeroAwayFromTheFireAndBelowIt_PositiveAbove_AndFallsWithHeight()
        {
            var (_, air, _, _, _) = Fire();
            float low = air.Heat.UpdraftAt(Above(0.3f)), mid = air.Heat.UpdraftAt(Above(1.5f)), high = air.Heat.UpdraftAt(Above(4f));
            Assert.True(low > 1f);
            Assert.True(low > mid && mid > high);
            Assert.Equal(0f, air.Heat.UpdraftAt(Above(30f)));                         // above the plume
            Assert.Equal(0f, air.Heat.UpdraftAt(Above(0.3f, side: 5f)));              // well to the side
            Assert.Equal(0f, air.Heat.UpdraftAt(Above(-3f)));                         // below the top of the fire
            Assert.True(low <= air.Heat.Profile.Speed);
        }

        [Fact]
        public void ThePlumeWidensWithHeightAndRisesWithTheBurningCountUpToACap()
        {
            var (_, air, _, _, _) = Fire();
            // sideways reach: the share of the centre speed at 0.8 units to the side is larger higher up
            float nearShare = air.Heat.UpdraftAt(Above(0.3f, 0.8f)) / air.Heat.UpdraftAt(Above(0.3f));
            float farShare = air.Heat.UpdraftAt(Above(1.2f, 0.8f)) / air.Heat.UpdraftAt(Above(1.2f));
            Assert.True(farShare > nearShare);

            float one = Fire(1).air.Heat.UpdraftAt(Above(0.3f, 0f, 1)), four = Fire(4).air.Heat.UpdraftAt(Above(0.3f, 0f, 4)), many = Fire(8).air.Heat.UpdraftAt(Above(0.3f, 0f, 8));
            Assert.True(one < four);
            Assert.True(many >= four && many <= 4f + 1e-3f);                          // never above the profile's speed
        }

        [Fact]
        public void PuttingTheFireOutRemovesThePlumeOnTheNextRebuild()
        {
            var (sim, air, heat, _, _) = Fire();
            Assert.True(air.Heat.UpdraftAt(Above(0.5f)) > 0.5f);
            for (int y = 3; y < 7; y++) sim.Apply("water", 10, y, 10);
            heat.Rebuild();
            Assert.Equal(0f, air.Heat.UpdraftAt(Above(0.5f)));
        }

        [Fact]
        public void APointSourceNeedsNoChemistryAtAll()
        {
            var air = new AirField { Heat = { Profile = new PlumeProfile { Speed = 3, Height = 1, Radius = 0.5f, CountFull = 2 } } };
            var camp = new PointHeat(new Vector3(5f, 1f, 5f), 4f);
            var heat = new HeatSystem(air); heat.Add(camp); heat.Rebuild();
            Assert.True(air.VelocityAt(new Vector3(5f, 1.4f, 5f)).Y > 1f);
            camp.Enabled = false; heat.Rebuild();
            Assert.Equal(0f, air.VelocityAt(new Vector3(5f, 1.4f, 5f)).Y);
        }

        [Fact]
        public void TheUpdraftDoesNotJumpAcrossAColumnBoundary()
        {
            var (_, air, _, _, _) = Fire();
            float prev = air.Heat.UpdraftAt(Above(0.6f, -1f)), worst = 0f;
            for (float x = -1f; x <= 1f; x += 0.01f)
            {
                float v = air.Heat.UpdraftAt(Above(0.6f, x));
                worst = Math.Max(worst, Math.Abs(v - prev)); prev = v;
            }
            Assert.True(worst < 0.15f, $"largest step {worst}");
        }

        // A body falling and carried in the air, stepped by hand the way the Hero World steps its bodies.
        static float Rise(AirField air, float mass, float area, float seconds = 3f)
        {
            var p = Above(0.2f); float y0 = p.Y; var v = Vector3.Zero; float dt = 1f / 60f, best = 0f;
            for (float t = 0; t < seconds; t += dt)
            {
                v += (new Vector3(0f, -9.81f, 0f) + AirCoupler.Evaluate(air, p, v, mass, area, 1f, dt)) * dt;
                p += v * dt; best = Math.Max(best, p.Y - y0);
            }
            return best;
        }

        [Fact]
        public void APaperScrapRisesInThePlumeAndACrateDoesNot_AndNothingRisesWithoutFire()
        {
            var (_, air, heat, _, _) = Fire();
            float paper = Rise(air, 0.004f, 0.04f), crate = Rise(air, 20f, 0.25f);
            Assert.True(paper > 0.5f, $"paper rose {paper}");
            Assert.True(crate < 0.05f, $"crate rose {crate}");
            heat.Rebuild(); air.Heat.Clear();
            Assert.True(Rise(air, 0.004f, 0.04f) <= 0f);                              // no fire: it only falls
        }

        // ---------------------------------------------------------------- turbulence

        static AirField Gusty(float turbulence)
        {
            var (_, air, _, _, _) = Fire(4);
            air.Heat.Profile.Turbulence = turbulence;
            return air;
        }

        // A scrap dropped into the plume; returns its height each second for 40 s.
        static float[] Flight(AirField air, int seconds = 40)
        {
            var p = Above(0.2f); var v = Vector3.Zero; float dt = 1f / 60f; var ys = new float[seconds];
            for (int i = 0; i < seconds * 60; i++)
            {
                air.Time = i * dt;
                v += (new Vector3(0f, -9.81f, 0f) + AirCoupler.Evaluate(air, p, v, 0.004f, 0.04f, 1f, dt)) * dt;
                p += v * dt;
                if (p.Y < 0f) { p.Y = 0f; v = Vector3.Zero; }
                if (i % 60 == 59) ys[i / 60] = p.Y;
            }
            return ys;
        }

        [Fact]
        public void TurbulenceIsOffByDefaultAndTheAirIsSteady()
        {
            var air = Gusty(0f); var at = Above(0.5f);
            air.Time = 0f; var a = air.VelocityAt(at); air.Time = 3.7f; var b = air.VelocityAt(at);
            Assert.Equal(a, b); Assert.Equal(0f, a.X); Assert.Equal(0f, a.Z);
        }

        [Fact]
        public void GustsAreDeterministicMoveWithTimeAndVanishAwayFromThePlume()
        {
            var air = Gusty(0.5f); var at = Above(0.5f);
            air.Time = 1f; var a = air.VelocityAt(at); var a2 = air.VelocityAt(at); air.Time = 1.6f; var b = air.VelocityAt(at);
            Assert.Equal(a, a2); Assert.NotEqual(a, b);
            Assert.True(Math.Abs(a.X) > 0.01f || Math.Abs(a.Z) > 0.01f);
            air.Time = 1f;
            Assert.Equal(Vector3.Zero, air.VelocityAt(Above(0.5f, side: 8f)));                    // far from the fire: calm
            Assert.True(Math.Abs(AirField.Gust(at, 1f).X) <= 1f && Math.Abs(AirField.Gust(at, 1f).Y) <= 1f);
        }

        [Fact]
        public void TheAirIsStirredAboveTheTopOfTheUpdraftSoThingsCanBeLetDown()
        {
            var air = Gusty(0.5f);
            float topOfUpdraft = 1.2f * 2f;                                  // height 1.2 times sqrt(4 cells)
            var above = Above(topOfUpdraft + 0.4f);
            Assert.Equal(0f, air.Heat.UpdraftAt(above));
            air.Heat.UpdraftAt(above, out float presence);
            Assert.True(presence > 0f);
            bool down = false, up = false;
            for (int i = 0; i < 200; i++) { air.Time = i * 0.1f; float y = air.VelocityAt(above).Y; down |= y < -0.3f; up |= y > 0.3f; }
            Assert.True(down && up);
        }

        [Fact]
        public void AScrapWithTurbulenceDoesNotHoverAtOneHeightAndASmoothPlumeLetsItSettle()
        {
            float Spread(float[] ys, int from) { float lo = float.MaxValue, hi = float.MinValue; for (int i = from; i < ys.Length; i++) { lo = Math.Min(lo, ys[i]); hi = Math.Max(hi, ys[i]); } return hi - lo; }
            var smooth = Flight(Gusty(0f)); var gusty = Flight(Gusty(0.5f));
            Assert.True(smooth[30] > 0.5f && Spread(smooth, 20) < 0.05f, $"smooth {smooth[30]} spread {Spread(smooth, 20)}");      // hovers at one height for ever
            Assert.True(gusty[39] < smooth[39] - 0.5f, "gusty ends at " + gusty[39] + " smooth at " + smooth[39]);       // the smooth one hovers for ever, the stirred one is let down
        }

        [Fact]
        public void TurbulenceIsReplayableAndDoesNotAllocate()
        {
            Assert.Equal(Flight(Gusty(0.5f)), Flight(Gusty(0.5f)));
            var air = Gusty(0.5f); var at = Above(1f);
            for (int i = 0; i < 5; i++) air.VelocityAt(at);
            long before = GC.GetAllocatedBytesForCurrentThread(); float sink = 0f;
            for (int i = 0; i < 1000; i++) { air.Time = i * 0.01f; sink += air.VelocityAt(at).Y; }
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 512); Assert.True(sink > -1e9f);
        }

        [Fact]
        public void TurbulenceDataLoadsAndANegativeValueIsRejected()
        {
            var ok = Db(DefsJson.Replace("\"countFull\":4", "\"countFull\":4,\"turbulence\":0.5"));
            ok.TryElement("fire", out var fire); Assert.Equal(0.5f, fire.PlumeTurbulence);
            Db().TryElement("fire", out var plain); Assert.Equal(0f, plain.PlumeTurbulence);
            var bad = DefinitionDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(DefsJson.Replace("\"countFull\":4", "\"countFull\":4,\"turbulence\":-1")))));
            Assert.Contains(bad.Diagnostics, d => d.Code == "DEF048");
        }

        [Fact]
        public void WindAloneMovesALightBodyAndNotAHeavyOne()
        {
            var air = new AirField { Wind = new Vector3(3f, 0f, 0f) };
            var p = Vector3.Zero;
            var light = AirCoupler.Evaluate(air, p, Vector3.Zero, 0.004f, 0.04f);
            var heavy = AirCoupler.Evaluate(air, p, Vector3.Zero, 20f, 0.25f);
            Assert.True(light.X > 10f * heavy.X);
            Assert.Equal(Vector3.Zero, AirCoupler.Evaluate(air, p, air.Wind, 1f, 1f));  // moving with the air: no drag
        }

        [Fact]
        public void TheAirTakesItsWindFromTheChemistrySimulation()
        {
            var (sim, air, heat, _, _) = Fire();
            sim.WindDirection = new Vector3(1f, 0f, 0f); sim.WindStrength = 0.5f;
            var h2 = new HeatSystem(air, sim); h2.Rebuild();
            Assert.Equal(1.5f, air.Wind.X, 3);
        }

        [Fact]
        public void ALightBodyNeverOvershootsTheAirInOneStep()
        {
            var air = new AirField { Wind = new Vector3(0f, 6f, 0f) };
            var a = AirCoupler.Evaluate(air, Vector3.Zero, Vector3.Zero, 0.0005f, 0.5f, 1f, 1f / 60f);
            Assert.True(a.Y / 60f <= 6.0001f);
        }

        [Fact]
        public void QueriesAndRebuildsDoNotAllocateOnceWarm()
        {
            var (_, air, heat, _, _) = Fire(6);
            for (int i = 0; i < 5; i++) { heat.Rebuild(); air.VelocityAt(Above(1f)); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            float sink = 0f;
            for (int i = 0; i < 200; i++) { heat.Rebuild(); sink += air.VelocityAt(Above(0.5f + (i % 5) * 0.2f)).Y; }
            long used = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(sink > 0f);
            Assert.True(used < 2048, $"allocated {used} bytes");
        }

        [Fact]
        public void TwoRunsGiveTheSameFieldAndTheSameBodyPath()
        {
            float A() { var (_, air, _, _, _) = Fire(); return Rise(air, 0.004f, 0.04f); }
            Assert.Equal(A(), A());
        }
    }
}
