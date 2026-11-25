using System.Collections.Generic;
using System.IO;
using System.Text;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Fluids;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class ChemistryFluidBridgeTests
    {
        const string DefsJson = @"{
          ""elements"":[{""id"":""fire""},{""id"":""water""}],
          ""materials"":[
            {""id"":""grass"",""flammability"":0.6,""burnTicks"":40,""burnsInto"":""ash""},
            {""id"":""ash""}
          ],
          ""rules"":[
            {""id"":""fire-grass"",""source"":""fire"",""target"":""grass"",""effect"":""ignite"",""chance"":0.8},
            {""id"":""water-grass"",""source"":""water"",""target"":""grass"",""effect"":""wet""},
            {""id"":""water-fire"",""source"":""water"",""target"":""fire"",""effect"":""extinguish""}
          ]}";

        sealed class StubFluid : IFluidSource
        {
            public readonly Dictionary<(int, int, int), int> Levels = new Dictionary<(int, int, int), int>();
            public int Taken;
            public int WaterLevel(int x, int y, int z) => Levels.TryGetValue((x, y, z), out int l) ? l : 0;
            public int TakeWater(int x, int y, int z, int amount)
            {
                int have = WaterLevel(x, y, z), take = System.Math.Min(have, amount);
                if (take > 0) Levels[(x, y, z)] = have - take;
                Taken += take;
                return take;
            }
        }

        static readonly Color C = new Color(1, 2, 3);
        static DefinitionDb Db() => DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(DefsJson)))).Value;

        static (VoxelWorld w, DefinitionDb db, ChemistrySim sim, StubFluid fluid) Setup(bool withFluid = true)
        {
            var db = Db(); var w = new VoxelWorld(2, 2, 2);
            var sim = new ChemistrySim(w, db);
            var f = new StubFluid();
            if (withFluid) sim.Fluid = f;
            return (w, db, sim, f);
        }

        static void Grass(VoxelWorld w, DefinitionDb db, int x, int y, int z) { db.TryMaterial("grass", out var m); w.SetVoxel(x, y, z, true, 1, VoxelType.Ground, C, C, m.Id); }

        static void Run(ChemistrySim sim, int steps, ulong seed = 1, long start = 0)
        {
            for (int i = 0; i < steps; i++)
            {
                long t = start + i;
                sim.Step(new SimStep(t, 1f / 30f, SimRng.SplitMix64(seed ^ SimRng.SplitMix64((ulong)t))));
            }
        }

        [Fact]
        public void FireNextToEnoughWaterGoesOutAndIsLeftWet()
        {
            var (w, db, sim, fluid) = Setup();
            Grass(w, db, 5, 5, 5);
            fluid.Levels[(6, 5, 5)] = 500;
            sim.Apply("fire", 5, 5, 5);
            Run(sim, 1);
            Assert.False(sim.IsBurning(5, 5, 5));
            Assert.True(sim.WetLevel(5, 5, 5) > 0);
            Assert.Equal(1, sim.TotalExtinguished);
        }

        [Fact]
        public void ShallowWaterBelowTheContactLevelDoesNothing()
        {
            var (w, db, sim, fluid) = Setup();
            Grass(w, db, 5, 5, 5);
            fluid.Levels[(6, 5, 5)] = sim.WaterContactLevel - 1;
            sim.Apply("fire", 5, 5, 5);
            Run(sim, 1);
            Assert.True(sim.IsBurning(5, 5, 5));
        }

        [Fact]
        public void WithoutAFluidNothingHappens()
        {
            var (w, db, sim, _) = Setup(withFluid: false);
            Grass(w, db, 5, 5, 5);
            sim.Apply("fire", 5, 5, 5);
            Run(sim, 5);
            Assert.True(sim.IsBurning(5, 5, 5));
        }

        [Fact]
        public void FireBoilsAwayWaterAndRaisesSteam()
        {
            var (w, db, sim, fluid) = Setup();
            sim.EvaporationPerStep = 30;
            var steam = new List<(int, int, int)>();
            sim.Steam += (x, y, z) => steam.Add((x, y, z));
            Grass(w, db, 5, 5, 5);
            fluid.Levels[(5, 6, 5)] = 400;                       // water above
            sim.Apply("fire", 5, 5, 5);
            Run(sim, 1);
            Assert.Equal(370, fluid.WaterLevel(5, 6, 5));
            Assert.Equal((5, 6, 5), System.Linq.Enumerable.Single(steam));
        }

        [Fact]
        public void FireDoesNotSpreadFromACellThatTouchesWater()
        {
            var (w, db, sim, fluid) = Setup();
            for (int x = 3; x <= 8; x++) Grass(w, db, x, 5, 5);
            fluid.Levels[(5, 6, 5)] = 1000;
            sim.Apply("fire", 5, 5, 5);
            Run(sim, 40);
            Assert.False(sim.IsBurning(4, 5, 5));
            Assert.False(sim.IsBurning(6, 5, 5));
        }

        [Fact]
        public void GrassBesideWaterIsMuchHarderToIgnite()
        {
            int Ignited(bool wetBank)
            {
                int n = 0;
                for (ulong seed = 1; seed <= 300; seed++)
                {
                    var (w, db, sim, fluid) = Setup();
                    Grass(w, db, 5, 5, 5); Grass(w, db, 6, 5, 5);
                    if (wetBank) fluid.Levels[(6, 6, 5)] = 800;      // water above the target only
                    sim.Apply("fire", 5, 5, 5);
                    Run(sim, 1, seed);
                    if (sim.IsBurning(6, 5, 5)) n++;
                }
                return n;
            }
            int dry = Ignited(false), damp = Ignited(true);
            Assert.True(dry > 80, $"dry {dry}");
            Assert.True(damp < dry / 3, $"damp {damp} dry {dry}");
        }

        [Fact]
        public void BridgeKeepsTheRandomStreamUntouchedWhenNoWaterIsNear()
        {
            ulong Hash(bool fluid)
            {
                var (w, db, sim, f) = Setup(fluid);
                for (int x = 0; x < 10; x++) for (int z = 0; z < 10; z++) Grass(w, db, x, 5, z);
                sim.Apply("fire", 5, 5, 5);
                Run(sim, 25, 7);
                return sim.StateHash();
            }
            Assert.Equal(Hash(false), Hash(true));   // an attached but dry fluid must not change the burn
        }

        [Fact]
        public void WorksWithTheRealFluidSimulation()
        {
            var db = Db(); var w = new VoxelWorld(2, 2, 2);
            for (int x = 0; x < 20; x++) for (int z = 0; z < 20; z++) w.SetVoxel(x, 0, z, true, 1, VoxelType.Ground, C, C);
            for (int x = 3; x <= 10; x++) Grass(w, db, x, 1, 5);
            var fluid = new FluidSim(w);
            var sim = new ChemistrySim(w, db) { Fluid = fluid };
            for (int x = 11; x <= 16; x++) for (int z = 2; z <= 8; z++) fluid.AddWater(x, 1, z, FluidSim.MaxLevel);   // a full pool at the east end of the grass line
            sim.Apply("fire", 3, 1, 5);
            for (int i = 0; i < 400; i++)
            {
                long t = i;
                var step = new SimStep(t, 1f / 30f, SimRng.SplitMix64(1 ^ SimRng.SplitMix64((ulong)t)));
                if (i % 2 == 0) fluid.Step(step);
                sim.Step(step);
            }
            Assert.Equal(0, sim.BurningCount);               // everything burnt out or was put out
            Assert.True(sim.TotalExtinguished >= 1);         // the fire reached the pool and was put out there
            db.TryMaterial("grass", out var grass);
            Assert.Equal(grass.Id, w.GetVoxel(10, 1, 5).Material);   // the cell beside the pool was saved, not burnt to ash
            Assert.True(fluid.Level(11, 1, 5) < FluidSim.MaxLevel);   // and the fire boiled some of the pool away
        }

        [Fact]
        public void ADugVoxelTakesItsFireWithIt()
        {
            var (w, db, sim, _) = Setup(withFluid: false);
            Grass(w, db, 5, 5, 5);
            sim.Apply("fire", 5, 5, 5);
            bool burning = true;
            sim.BurningChanged += (_, _, _, on) => burning = on;
            w.SetVoxelActive(5, 5, 5, false);
            Assert.False(burning);
            Assert.False(sim.IsBurning(5, 5, 5));
            Run(sim, 5);                                     // nothing left to burn, and nothing blows up
            Assert.Equal(0, sim.BurningCount);
        }
    }
}
