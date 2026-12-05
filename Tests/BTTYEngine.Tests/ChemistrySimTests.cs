using System;
using System.IO;
using System.Linq;
using System.Text;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class ChemistrySimTests
    {
        const string DefsJson = @"{
          ""elements"":[{""id"":""fire"",""tags"":[""hot""]},{""id"":""water""},{""id"":""petrol""}],
          ""materials"":[
            {""id"":""grass"",""flammability"":0.6,""burnTicks"":20,""burnsInto"":""ash"",""color"":""#4A9A3A""},
            {""id"":""straw"",""flammability"":0.9,""burnTicks"":10},
            {""id"":""stone""},
            {""id"":""sponge"",""absorbency"":0.5},
            {""id"":""slate"",""absorbency"":0},
            {""id"":""ash"",""color"":""#3A3A3E""}
          ],
          ""rules"":[
            {""id"":""fire-grass"",""source"":""fire"",""target"":""grass"",""effect"":""ignite"",""chance"":0.5},
            {""id"":""fire-straw"",""source"":""fire"",""target"":""straw"",""effect"":""ignite"",""chance"":0.5},
            {""id"":""water-grass"",""source"":""water"",""target"":""grass"",""effect"":""wet""},
            {""id"":""water-sponge"",""source"":""water"",""target"":""sponge"",""effect"":""wet""},
            {""id"":""water-slate"",""source"":""water"",""target"":""slate"",""effect"":""wet""},
            {""id"":""petrol-sponge"",""source"":""petrol"",""target"":""sponge"",""effect"":""soak"",""factor"":4},
            {""id"":""petrol-grass"",""source"":""petrol"",""target"":""grass"",""effect"":""soak"",""factor"":6},
            {""id"":""water-fire"",""source"":""water"",""target"":""fire"",""effect"":""extinguish""}
          ]}";

        static DefinitionDb Db()
        {
            var r = DefinitionDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(DefsJson))));
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            return r.Value;
        }

        static readonly Color C = new Color(10, 10, 10);

        static void Put(VoxelWorld w, DefinitionDb db, string mat, int x, int y, int z)
            => w.SetVoxel(x, y, z, true, 1, VoxelType.Ground, C, C, db.TryMaterial(mat, out var m) ? m.Id : (byte)0);

        static (VoxelWorld w, DefinitionDb db, ChemistrySim sim, Telemetry tel) Setup()
        {
            var db = Db();
            var w = new VoxelWorld(2, 2, 2);
            var tel = new Telemetry();
            return (w, db, new ChemistrySim(w, db, tel), tel);
        }

        static void Run(ChemistrySim sim, int steps, ulong seed = 1, long startTick = 0)
        {
            for (int i = 0; i < steps; i++)
            {
                long tick = startTick + i; // same derivation as SimClock, so each tick has its own stream
                sim.Step(new SimStep(tick, 1f / 30f, SimRng.SplitMix64(seed ^ SimRng.SplitMix64((ulong)tick))));
            }
        }

        [Fact]
        public void FireSpreadsAlongEachAxisInFull3D()
        {
            foreach (var (dx, dy, dz) in new[] { (1, 0, 0), (0, 1, 0), (0, 0, 1) })
            {
                var (w, db, sim, _) = Setup();
                for (int i = 0; i < 12; i++) Put(w, db, "grass", 2 + dx * i, 2 + dy * i, 2 + dz * i);
                Assert.True(sim.Apply("fire", 2, 2, 2));
                Run(sim, 400);
                // everything burned out to ash
                for (int i = 0; i < 12; i++)
                    Assert.Equal(db.TryMaterial("ash", out var ash) ? ash.Id : (byte)0, w.GetVoxel(2 + dx * i, 2 + dy * i, 2 + dz * i).Material);
                Assert.Equal(0, sim.BurningCount);
            }
        }

        [Fact]
        public void FireStopsAtStone()
        {
            var (w, db, sim, _) = Setup();
            for (int x = 0; x < 5; x++) Put(w, db, "grass", x, 3, 3);
            Put(w, db, "stone", 5, 3, 3);
            for (int x = 6; x < 10; x++) Put(w, db, "grass", x, 3, 3);
            sim.Apply("fire", 0, 3, 3);
            Run(sim, 400);
            db.TryMaterial("ash", out var ash); db.TryMaterial("grass", out var grass); db.TryMaterial("stone", out var stone);
            for (int x = 0; x < 5; x++) Assert.Equal(ash.Id, w.GetVoxel(x, 3, 3).Material);
            Assert.Equal(stone.Id, w.GetVoxel(5, 3, 3).Material);
            for (int x = 6; x < 10; x++) Assert.Equal(grass.Id, w.GetVoxel(x, 3, 3).Material);
        }

        [Fact]
        public void DiagonalNeighboursAreNotLit()
        {
            var (w, db, sim, _) = Setup();
            Put(w, db, "grass", 3, 3, 3);
            Put(w, db, "grass", 4, 4, 3); // diagonal only
            sim.Apply("fire", 3, 3, 3);
            Run(sim, 300);
            db.TryMaterial("grass", out var grass);
            Assert.Equal(grass.Id, w.GetVoxel(4, 4, 3).Material);
        }

        [Fact]
        public void BurnOutPaintsTheBurnsIntoMaterial()
        {
            var (w, db, sim, _) = Setup();
            Put(w, db, "grass", 3, 3, 3);
            sim.Apply("fire", 3, 3, 3);
            Run(sim, 30);
            var v = w.GetVoxel(3, 3, 3);
            db.TryMaterial("ash", out var ash);
            Assert.True(v.Active);
            Assert.Equal(ash.Id, v.Material);
            Assert.Equal((byte)0x3A, v.TR);
            Assert.Equal((byte)0x3E, v.TB);
        }

        [Fact]
        public void BurnOutQueuesAMeshRebuild()
        {
            var (w, db, sim, _) = Setup();
            Put(w, db, "grass", 3, 3, 3);
            Assert.Equal(0, w.PendingRebuilds); // SetVoxel alone does not queue
            sim.Apply("fire", 3, 3, 3);
            Run(sim, 30);
            Assert.True(w.PendingRebuilds > 0);
        }

        [Fact]
        public void MaterialWithoutBurnsIntoVanishes()
        {
            var (w, db, sim, _) = Setup();
            Put(w, db, "straw", 3, 3, 3);
            sim.Apply("fire", 3, 3, 3);
            Run(sim, 20);
            Assert.False(w.GetVoxel(3, 3, 3).Active);
            Assert.Equal(0, w.GetVoxel(3, 3, 3).Material);
        }

        [Fact]
        public void BurnDurationIsExact()
        {
            var (w, db, sim, _) = Setup();
            Put(w, db, "grass", 3, 3, 3);
            sim.Apply("fire", 3, 3, 3);
            Run(sim, 19);
            Assert.True(sim.IsBurning(3, 3, 3));
            Run(sim, 1, startTick: 19);
            Assert.False(sim.IsBurning(3, 3, 3));
        }

        [Fact]
        public void WaterExtinguishesBurningCellAndLeavesItWet()
        {
            var (w, db, sim, tel) = Setup();
            Put(w, db, "grass", 3, 3, 3);
            sim.Apply("fire", 3, 3, 3);
            Assert.True(sim.IsBurning(3, 3, 3));
            Assert.True(sim.Apply("water", 3, 3, 3));
            Assert.False(sim.IsBurning(3, 3, 3));
            Assert.Equal(255, sim.WetLevel(3, 3, 3));
            Assert.Equal(1, tel.Counter("chem.extinguished"));
            db.TryMaterial("grass", out var grass);
            Assert.Equal(grass.Id, w.GetVoxel(3, 3, 3).Material); // saved, not burnt
        }

        [Fact]
        public void WetCellsDryOutOverTime()
        {
            var (w, db, sim, _) = Setup();
            sim.WetSteps = 50;
            Put(w, db, "grass", 3, 3, 3);
            sim.Apply("water", 3, 3, 3);
            Run(sim, 20);
            int mid = sim.WetLevel(3, 3, 3);
            Assert.InRange(mid, 1, 254);
            Run(sim, 60, startTick: 20);
            Assert.Equal(0, sim.WetLevel(3, 3, 3));
            Assert.Equal(0, sim.WetCount);
        }

        [Fact]
        public void ARestingWorldCostsNothingAndMatchesAFreshSimulation()
        {
            var (w, db, sim, _) = Setup();
            sim.WetSteps = 30;
            for (int i = 0; i < 6; i++) Put(w, db, "grass", 2 + i, 2, 2);
            sim.Apply("water", 2, 2, 2);
            sim.Apply("fire", 4, 2, 2);
            Run(sim, 300);
            Assert.Equal(0, sim.BurningCount);
            Assert.Equal(0, sim.WetCount);
            var fresh = new ChemistrySim(new VoxelWorld(2, 2, 2), db);
            Assert.Equal(fresh.StateHash(), sim.StateHash());
        }

        [Fact]
        public void ACellPutOutAndRelitInTheSameStepStillBurnsAtTheNormalRate()
        {
            var (w, db, sim, _) = Setup();
            Put(w, db, "straw", 3, 3, 3);
            sim.Apply("fire", 3, 3, 3);
            sim.Apply("water", 3, 3, 3);   // straw takes no water, so the cell is empty and leaves the layer
            sim.Apply("fire", 3, 3, 3);    // and comes straight back
            Run(sim, 7);                   // burnTicks 10: still alight if each step counts once
            Assert.True(sim.IsBurning(3, 3, 3));
        }

        // How many steps until a level reaches zero: the setting should mean what it says, not whatever the byte rounding makes of it.
        static int StepsUntil(ChemistrySim sim, System.Func<int> level, int limit)
        {
            for (int i = 0; i < limit; i++) { Run(sim, 1, 1, i); if (level() == 0) return i + 1; }
            return limit;
        }

        [Fact]
        public void AFullyWetCellDriesInAboutWetSteps()
        {
            foreach (int steps in new[] { 100, 150, 400 })
            {
                var (w, db, sim, _) = Setup();
                sim.WetSteps = steps;
                Put(w, db, "grass", 3, 3, 3);
                sim.Apply("water", 3, 3, 3);
                Assert.Equal(255, sim.WetLevel(3, 3, 3));
                int took = StepsUntil(sim, () => sim.WetLevel(3, 3, 3), steps * 2);
                Assert.InRange(took, (int)(steps * 0.95f), (int)(steps * 1.05f) + 1);
            }
        }

        [Fact]
        public void AFullySoakedCellLosesItsAccelerantInAboutSoakSteps()
        {
            foreach (int steps in new[] { 300, 1200 })
            {
                var (w, db, sim, _) = Setup();
                sim.SoakSteps = steps;
                Put(w, db, "grass", 3, 3, 3);
                sim.Apply("petrol", 3, 3, 3);
                Assert.Equal(255, sim.FuelLevel(3, 3, 3));
                int took = StepsUntil(sim, () => sim.FuelLevel(3, 3, 3), steps * 2);
                Assert.InRange(took, (int)(steps * 0.95f), (int)(steps * 1.05f) + 1);
            }
        }

        static int Ignited(bool wet)
        {
            int n = 0;
            for (ulong seed = 1; seed <= 300; seed++)
            {
                var (w, db, sim, _) = Setup();
                Put(w, db, "grass", 3, 3, 3);
                Put(w, db, "grass", 4, 3, 3);
                if (wet) sim.Apply("water", 4, 3, 3);
                sim.Apply("fire", 3, 3, 3);
                Run(sim, 1, seed);
                if (sim.IsBurning(4, 3, 3)) n++;
            }
            return n;
        }

        [Fact]
        public void WetCellsIgniteMuchLessOften()
        {
            int dry = Ignited(false), wet = Ignited(true);
            Assert.True(dry > 40, $"dry {dry}");
            Assert.True(wet < dry / 3, $"wet {wet} dry {dry}");
        }

        [Fact]
        public void WindBiasesSpreadDownwind()
        {
            int Reach(Vector3 wind)
            {
                var (w, db, sim, _) = Setup();
                sim.WindDirection = wind; sim.WindStrength = 0.9f;
                for (int x = -20; x <= 20; x++) Put(w, db, "grass", 24 + x, 3, 3);
                sim.Apply("fire", 24, 3, 3);
                Run(sim, 25);
                int east = 0, west = 0;
                foreach (var (x, _, _, _) in sim.BurningCells()) { if (x > 24) east = System.Math.Max(east, x - 24); else if (x < 24) west = System.Math.Max(west, 24 - x); }
                return east - west;
            }
            Assert.True(Reach(Vector3.UnitX) > 0);
            Assert.True(Reach(-Vector3.UnitX) < 0);
        }

        [Fact]
        public void FireClimbsFasterThanItDescends()
        {
            int up = 0, down = 0;
            for (ulong seed = 1; seed <= 30; seed++)
            {
                var (w, db, sim, _) = Setup();
                for (int y = 0; y < 32; y++) Put(w, db, "grass", 3, y, 3);
                sim.Apply("fire", 3, 20, 3);
                Run(sim, 15, seed);
                foreach (var (_, y, _, _) in sim.BurningCells()) { up = System.Math.Max(up, y - 20); down = System.Math.Max(down, 20 - y); }
            }
            Assert.True(up > down, $"up {up} down {down}");
        }

        [Fact]
        public void Rule3_NothingHappensWithoutFire()
        {
            var (w, db, sim, tel) = Setup();
            for (int x = 0; x < 10; x++) for (int z = 0; z < 10; z++) Put(w, db, "grass", x, 3, z);
            ulong before = Hash(w, sim);
            Run(sim, 500);
            Assert.Equal(before, Hash(w, sim));
            Assert.Equal(0, tel.Counter("chem.ignitions"));
        }

        [Fact]
        public void OnlyBurningElementsChangeMaterials()
        {
            // Everything ash or stone appears only where something burned: count burn-outs equals count of voxels that changed.
            var (w, db, sim, tel) = Setup();
            for (int x = 0; x < 8; x++) Put(w, db, "grass", x, 3, 3);
            sim.Apply("fire", 0, 3, 3);
            Run(sim, 300);
            db.TryMaterial("ash", out var ash);
            int ashCount = Enumerable.Range(0, 8).Count(x => w.GetVoxel(x, 3, 3).Material == ash.Id);
            Assert.Equal(ashCount, sim.TotalBurnouts);
        }

        static ulong Hash(VoxelWorld w, ChemistrySim sim)
        {
            var h = SimHash.Create();
            for (int x = 0; x < 16; x++) for (int y = 0; y < 8; y++) for (int z = 0; z < 16; z++)
            { var v = w.GetVoxel(x, y, z); h.Add(v.Active); h.Add(v.Material); h.Add(v.TR); }
            h.Add(sim.StateHash());
            return h.Value;
        }

        static ulong Burn(ulong seed)
        {
            var (w, db, sim, _) = Setup();
            for (int x = 0; x < 16; x++) for (int z = 0; z < 16; z++) Put(w, db, "grass", x, 3, z);
            sim.Apply("fire", 8, 3, 8);
            Run(sim, 12, seed); // mid-burn, so the front position depends on the seed
            return Hash(w, sim);
        }

        [Fact]
        public void SameSeedGivesSameBurnPattern() => Assert.Equal(Burn(7), Burn(7));

        [Fact]
        public void DifferentSeedsGiveDifferentPatterns() => Assert.NotEqual(Burn(7), Burn(8));

        [Fact]
        public void RunsOnTheSimClock()
        {
            var (w, db, sim, _) = Setup();
            for (int x = 0; x < 6; x++) Put(w, db, "grass", x, 3, 3);
            sim.Apply("fire", 0, 3, 3);
            var clock = new SimClock(3);
            clock.Add(sim);
            Assert.Equal(4, sim.Divisor);
            for (int i = 0; i < 40; i++) clock.Advance(1.0 / 60); // 40 frames = 20 chemistry steps at 30 Hz
            Assert.True(sim.TotalIgnitions > 1);
        }

        [Fact]
        public void BurningChangedReportsIgniteExtinguishAndBurnOut()
        {
            var (w, db, sim, _) = Setup();
            var log = new System.Collections.Generic.List<(int, int, int, bool)>();
            sim.BurningChanged += (x, y, z, on) => log.Add((x, y, z, on));
            Put(w, db, "grass", 3, 3, 3);
            Put(w, db, "grass", 8, 3, 3);

            sim.Apply("fire", 3, 3, 3);
            Assert.Equal(new[] { (3, 3, 3, true) }, log.ToArray());

            sim.Apply("water", 3, 3, 3);
            Assert.Equal((3, 3, 3, false), log[1]);

            sim.Apply("fire", 8, 3, 3);
            Run(sim, 20);
            Assert.Equal((8, 3, 3, false), log[^1]); // burn-out
            Assert.Equal(4, log.Count);
        }

        [Fact]
        public void SpreadIgnitionsAreReported()
        {
            var (w, db, sim, _) = Setup();
            int on = 0;
            sim.BurningChanged += (_, _, _, b) => { if (b) on++; };
            for (int x = 0; x < 8; x++) Put(w, db, "grass", x, 3, 3);
            sim.Apply("fire", 0, 3, 3);
            Run(sim, 200);
            Assert.Equal(sim.TotalIgnitions, on);
        }

        [Fact]
        public void ResetForgetsAllState()
        {
            var (w, db, sim, _) = Setup();
            Put(w, db, "grass", 3, 3, 3); Put(w, db, "grass", 4, 3, 3);
            sim.Apply("fire", 3, 3, 3); sim.Apply("water", 4, 3, 3);
            Run(sim, 3);
            sim.Reset();
            Assert.Equal(0, sim.BurningCount);
            Assert.Equal(0, sim.WetCount);
            Assert.Equal(0, sim.TotalIgnitions);
            Assert.False(sim.IsBurning(3, 3, 3));
            Assert.Equal(0, sim.WetLevel(4, 3, 3));
            Assert.Equal(new ChemistrySim(w, db).StateHash(), sim.StateHash());
            Assert.True(sim.Apply("fire", 3, 3, 3)); // usable again
        }

        static int IgnitedWith(Action<ChemistrySim> setup, string soakTarget = null)
        {
            int n = 0;
            for (ulong seed = 1; seed <= 300; seed++)
            {
                var (w, db, sim, _) = Setup();
                Put(w, db, "grass", 3, 3, 3);
                Put(w, db, "grass", 4, 3, 3);
                setup(sim);
                if (soakTarget == "neighbour") sim.Apply("petrol", 4, 3, 3);
                sim.Apply("fire", 3, 3, 3);
                Run(sim, 1, seed);
                if (sim.IsBurning(4, 3, 3)) n++;
            }
            return n;
        }

        [Fact]
        public void SoakedCellsIgniteMuchMoreOften()
        {
            int plain = IgnitedWith(_ => { });
            int soaked = IgnitedWith(_ => { }, "neighbour");
            Assert.True(soaked > plain * 3, $"soaked {soaked} plain {plain}");
        }

        [Fact]
        public void SpreadRateScalesSpreadSpeed()
        {
            int slow = IgnitedWith(s => s.SpreadRate = 0.25f);
            int normal = IgnitedWith(_ => { });
            int fast = IgnitedWith(s => s.SpreadRate = 2f);
            Assert.True(slow < normal && normal < fast, $"{slow} {normal} {fast}");
        }

        [Fact]
        public void SoakEvaporatesOverTime()
        {
            var (w, db, sim, _) = Setup();
            sim.SoakSteps = 40;
            Put(w, db, "grass", 3, 3, 3);
            Assert.True(sim.Apply("petrol", 3, 3, 3));
            Assert.Equal(255, sim.FuelLevel(3, 3, 3));
            Run(sim, 20);
            Assert.InRange(sim.FuelLevel(3, 3, 3), 1, 254);
            Run(sim, 30, startTick: 20);
            Assert.Equal(0, sim.FuelLevel(3, 3, 3));
        }

        [Fact]
        public void SoakNeverEvaporatesWhenSoakStepsIsZero()
        {
            var (w, db, sim, _) = Setup();
            sim.SoakSteps = 0;
            Put(w, db, "grass", 3, 3, 3);
            sim.Apply("petrol", 3, 3, 3);
            Run(sim, 500);
            Assert.Equal(255, sim.FuelLevel(3, 3, 3));
        }

        [Fact]
        public void SoakOnAMaterialWithNoRuleDoesNothing()
        {
            var (w, db, sim, _) = Setup();
            Put(w, db, "stone", 3, 3, 3);
            Assert.False(sim.Apply("petrol", 3, 3, 3));
        }

        [Fact]
        public void CoatingChangedReportsWetAndSoakTransitionsOnly()
        {
            var (w, db, sim, _) = Setup();
            sim.WetSteps = 30; sim.SoakSteps = 60;
            var log = new System.Collections.Generic.List<(bool wet, bool fuel)>();
            sim.CoatingChanged += (_, _, _, wet, fuel) => log.Add((wet, fuel));
            Put(w, db, "grass", 3, 3, 3);

            sim.Apply("water", 3, 3, 3);
            Assert.Equal(new[] { (true, false) }, log.ToArray());
            sim.Apply("water", 3, 3, 3);              // already fully wet: no event
            Assert.Single(log);

            sim.Apply("petrol", 3, 3, 3);
            Assert.Equal((true, true), log[^1]);
            Run(sim, 5);                              // partial drying: still wet, no event
            Assert.Equal(2, log.Count);

            Run(sim, 40, startTick: 5);               // wet gone, soaked remains
            Assert.Equal((false, true), log[^1]);
            Run(sim, 60, startTick: 45);              // evaporated
            Assert.Equal((false, false), log[^1]);
            Assert.Equal(4, log.Count);
        }

        [Fact]
        public void HeatDriesACellAndBurnOutConsumesItsFuel()
        {
            var (w, db, sim, _) = Setup();
            var log = new System.Collections.Generic.List<(bool wet, bool fuel)>();
            Put(w, db, "grass", 3, 3, 3);
            sim.Apply("water", 3, 3, 3);
            sim.Apply("petrol", 3, 3, 3);
            sim.Apply("fire", 3, 3, 3);               // ignites; wet is cleared on the next step
            sim.CoatingChanged += (_, _, _, wet, fuel) => log.Add((wet, fuel));
            Run(sim, 1);
            Assert.Equal((false, true), log[0]);       // dried by the flames
            Run(sim, 30, startTick: 1);
            Assert.Equal((false, false), log[^1]);     // burnt out: fuel consumed, so no stale entry on the ash voxel
            Assert.Equal(0, sim.FuelLevel(3, 3, 3));
        }

        [Fact]
        public void AbsorbencyScalesHowMuchLiquidACellTakesUp()
        {
            var (w, db, sim, _) = Setup();
            Put(w, db, "grass", 3, 3, 3);
            Put(w, db, "sponge", 4, 3, 3);
            Put(w, db, "slate", 5, 3, 3);
            Assert.True(sim.Apply("water", 3, 3, 3));
            Assert.True(sim.Apply("water", 4, 3, 3));
            Assert.False(sim.Apply("water", 5, 3, 3));   // absorbency 0: not wetted at all
            Assert.Equal(255, sim.WetLevel(3, 3, 3));
            Assert.InRange(sim.WetLevel(4, 3, 3), 126, 129);
            Assert.Equal(0, sim.WetLevel(5, 3, 3));
        }

        [Fact]
        public void LessAbsorbentCellsDryOutSooner()
        {
            var (w, db, sim, _) = Setup();
            sim.WetSteps = 100;
            Put(w, db, "grass", 3, 3, 3);
            Put(w, db, "sponge", 4, 3, 3);
            sim.Apply("water", 3, 3, 3); sim.Apply("water", 4, 3, 3);
            Run(sim, 60);
            Assert.Equal(0, sim.WetLevel(4, 3, 3));      // half as wet, so dry after half the time
            Assert.True(sim.WetLevel(3, 3, 3) > 0);
        }

        [Fact]
        public void AbsorbencyAlsoLimitsAccelerantAndBodyWetness()
        {
            var (w, db, sim, _) = Setup();
            Put(w, db, "sponge", 4, 3, 3);
            Assert.True(sim.Apply("petrol", 4, 3, 3));
            Assert.InRange(sim.FuelLevel(4, 3, 3), 126, 129);
            db.TryMaterial("sponge", out var sp);
            var b = new BTTYEngine.Chemistry.ChemistryBody(new Vector3(1, 1, 1), 0.3f, sp.Id);
            sim.AddBody(b);
            sim.ApplyToBody("water", b);
            Assert.InRange((int)b.Wet, 126, 129);
        }

        [Fact]
        public void BurningCellCountIsReportedAsGauge()
        {
            var (w, db, sim, tel) = Setup();
            Put(w, db, "grass", 3, 3, 3);
            sim.Apply("fire", 3, 3, 3);
            Run(sim, 1);
            Assert.Equal(1, tel.GaugeValue("chem.burning"));
        }

        [Fact]
        public void ExternalApplyOnEmptyOrUnknownDoesNothing()
        {
            var (w, db, sim, _) = Setup();
            Assert.False(sim.Apply("fire", 3, 3, 3));        // empty voxel
            Put(w, db, "stone", 3, 3, 3);
            Assert.False(sim.Apply("fire", 3, 3, 3));        // no rule for stone
            Assert.False(sim.Apply("lava", 3, 3, 3));        // unknown element
        }
    }

    public class ChemistryRulesTests
    {
        static LoadResult<DefinitionDb> Load(string json) =>
            DefinitionDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(json))));

        [Fact]
        public void ShippedSampleDefinitionsAreClean()
        {
            string dir = System.AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "Demos", "Defs"))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            var files = new[] { "elements.json", "materials.json", "rules.json" }.Select(f => Path.Combine(dir, "Demos", "Defs", f)).ToArray();
            var r = DefinitionDb.LoadFromFiles(files);
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            Assert.Empty(ChemistryRules.Validate(r.Value));
        }

        [Fact]
        public void IgniteMustTargetAMaterial()
        {
            var db = Load(@"{""elements"":[{""id"":""fire""},{""id"":""water""}],""rules"":[{""id"":""r"",""source"":""fire"",""target"":""water"",""effect"":""ignite""}]}").Value;
            Assert.Contains(ChemistryRules.Validate(db), d => d.Code == "CHEM001" && d.Severity == Severity.Error);
        }

        [Fact]
        public void ExtinguishMustTargetAnElement()
        {
            var db = Load(@"{""elements"":[{""id"":""water""}],""materials"":[{""id"":""wood""}],""rules"":[{""id"":""r"",""source"":""water"",""target"":""wood"",""effect"":""extinguish""}]}").Value;
            Assert.Contains(ChemistryRules.Validate(db), d => d.Code == "CHEM002");
        }

        [Fact]
        public void UnknownEffectAndUnreachableFlammableAreWarnings()
        {
            var db = Load(@"{""elements"":[{""id"":""fire""}],""materials"":[{""id"":""wood"",""flammability"":0.5,""burnTicks"":10}],
                ""rules"":[{""id"":""r"",""source"":""fire"",""target"":""wood"",""effect"":""explode""}]}").Value;
            var d = ChemistryRules.Validate(db);
            Assert.Contains(d, x => x.Code == "CHEM003" && x.Severity == Severity.Warning);
            Assert.Contains(d, x => x.Code == "CHEM004" && x.Severity == Severity.Warning);
        }

        [Fact]
        public void SoakMustTargetAMaterialAndShouldAccelerate()
        {
            var bad = Load(@"{""elements"":[{""id"":""petrol""},{""id"":""fire""}],""rules"":[{""id"":""r"",""source"":""petrol"",""target"":""fire"",""effect"":""soak"",""factor"":3}]}").Value;
            Assert.Contains(ChemistryRules.Validate(bad), d => d.Code == "CHEM001");
            var weak = Load(@"{""elements"":[{""id"":""petrol""}],""materials"":[{""id"":""g""}],""rules"":[{""id"":""r"",""source"":""petrol"",""target"":""g"",""effect"":""soak""}]}").Value;
            Assert.Contains(ChemistryRules.Validate(weak), d => d.Code == "CHEM006" && d.Severity == Severity.Warning);
        }

        [Fact]
        public void FactorMustBePositive()
        {
            var r = Load(@"{""elements"":[{""id"":""e""}],""materials"":[{""id"":""m""}],""rules"":[{""id"":""r"",""source"":""e"",""target"":""m"",""effect"":""soak"",""factor"":0}]}");
            Assert.Contains(r.Diagnostics, d => d.Code == "DEF026");
        }

        [Fact]
        public void BurnLoopIsAnError()
        {
            var db = Load(@"{""materials"":[
                {""id"":""a"",""flammability"":0.5,""burnTicks"":5,""burnsInto"":""b""},
                {""id"":""b"",""flammability"":0.5,""burnTicks"":5,""burnsInto"":""a""}]}").Value;
            Assert.Contains(ChemistryRules.Validate(db), d => d.Code == "CHEM005");
        }

        [Fact]
        public void BadColorIsAnError()
        {
            var r = Load(@"{""materials"":[{""id"":""a"",""color"":""red""}]}");
            Assert.Contains(r.Diagnostics, d => d.Code == "DEF014");
        }
    }
}
