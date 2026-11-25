using System.IO;
using System.Text;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class ChemistryBodyTests
    {
        const string DefsJson = @"{
          ""elements"":[{""id"":""fire""},{""id"":""water""}],
          ""materials"":[
            {""id"":""grass"",""flammability"":0.6,""burnTicks"":40,""burnsInto"":""ash""},
            {""id"":""crate"",""flammability"":0.5,""burnTicks"":15,""burnsInto"":""ash""},
            {""id"":""rock""},
            {""id"":""ash""}
          ],
          ""rules"":[
            {""id"":""fire-grass"",""source"":""fire"",""target"":""grass"",""effect"":""ignite"",""chance"":0.5},
            {""id"":""fire-crate"",""source"":""fire"",""target"":""crate"",""effect"":""ignite"",""chance"":0.5},
            {""id"":""water-crate"",""source"":""water"",""target"":""crate"",""effect"":""wet""},
            {""id"":""water-fire"",""source"":""water"",""target"":""fire"",""effect"":""extinguish""}
          ]}";

        static readonly Color C = new Color(1, 2, 3);
        static DefinitionDb Db() => DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(DefsJson)))).Value;
        static byte Id(DefinitionDb db, string m) { db.TryMaterial(m, out var d); return d.Id; }

        static (VoxelWorld w, DefinitionDb db, ChemistrySim sim) Setup()
        {
            var db = Db();
            var w = new VoxelWorld(2, 2, 2);
            return (w, db, new ChemistrySim(w, db));
        }

        static void Run(ChemistrySim sim, int steps, ulong seed = 1, long start = 0)
        {
            for (int i = 0; i < steps; i++)
            {
                long t = start + i;
                sim.Step(new SimStep(t, 1f / 30f, SimRng.SplitMix64(seed ^ SimRng.SplitMix64((ulong)t))));
            }
        }

        static void Grass(VoxelWorld w, DefinitionDb db, int x, int y, int z) => w.SetVoxel(x, y, z, true, 1, VoxelType.Ground, C, C, Id(db, "grass"));

        // World units are voxel * 0.5; (x + 0.5) * 0.5 is a voxel centre.
        static Vector3 Centre(int x, int y, int z) => new Vector3((x + 0.5f) * 0.5f, (y + 0.5f) * 0.5f, (z + 0.5f) * 0.5f);

        [Fact]
        public void BurningBodyIgnitesTheGrassItTouches()
        {
            var (w, db, sim) = Setup();
            for (int x = 0; x < 10; x++) Grass(w, db, x, 3, 3);
            var rock = new ChemistryBody(Centre(2, 3, 3), 0.3f, Id(db, "crate"));
            sim.AddBody(rock);
            Assert.True(sim.ApplyToBody("fire", rock));
            Run(sim, 3);
            Assert.True(sim.IsBurning(2, 3, 3) || sim.IsBurning(1, 3, 3) || sim.IsBurning(3, 3, 3));
        }

        [Fact]
        public void BodyFarFromGrassIgnitesNothing()
        {
            var (w, db, sim) = Setup();
            Grass(w, db, 20, 3, 20);
            var b = new ChemistryBody(Centre(2, 3, 3), 0.3f, Id(db, "crate"));
            sim.AddBody(b);
            sim.ApplyToBody("fire", b);
            Run(sim, 10);
            Assert.False(sim.IsBurning(20, 3, 20));
        }

        [Fact]
        public void BodyCatchesFireFromBurningGrass()
        {
            int caught = 0;
            for (ulong seed = 1; seed <= 100; seed++)
            {
                var (w, db, sim) = Setup();
                Grass(w, db, 4, 3, 3);
                var crate = new ChemistryBody(Centre(4, 3, 3), 0.3f, Id(db, "crate"));
                sim.AddBody(crate);
                sim.Apply("fire", 4, 3, 3);
                Run(sim, 20, seed);
                if (crate.IsBurning || crate.Burnt) caught++;
            }
            Assert.True(caught > 60, $"caught {caught} of 100");
        }

        [Fact]
        public void NonFlammableBodyNeverCatchesFire()
        {
            var (w, db, sim) = Setup();
            Grass(w, db, 4, 3, 3);
            var stone = new ChemistryBody(Centre(4, 3, 3), 0.3f, Id(db, "rock"));
            sim.AddBody(stone);
            sim.Apply("fire", 4, 3, 3);
            Run(sim, 40);
            Assert.False(stone.IsBurning);
            Assert.False(sim.ApplyToBody("fire", stone));
        }

        [Fact]
        public void BodyBurnsOutOnScheduleAndBecomesItsBurnsIntoMaterial()
        {
            var (w, db, sim) = Setup();
            var crate = new ChemistryBody(Centre(5, 5, 5), 0.3f, Id(db, "crate"));
            sim.AddBody(crate);
            int burnt = 0, changes = 0;
            sim.BodyBurntOut += _ => burnt++;
            sim.BodyBurningChanged += (_, _) => changes++;
            sim.ApplyToBody("fire", crate);
            Run(sim, 14);
            Assert.True(crate.IsBurning);
            Run(sim, 1, start: 14);
            Assert.False(crate.IsBurning);
            Assert.True(crate.Burnt);
            Assert.Equal(Id(db, "ash"), crate.Material);
            Assert.Equal(1, burnt);
            Assert.Equal(2, changes); // on, then off
            Run(sim, 20, start: 15);
            Assert.Equal(1, burnt);   // only once
        }

        [Fact]
        public void WaterPutsABodyOutAndLeavesItWet()
        {
            var (w, db, sim) = Setup();
            var crate = new ChemistryBody(Centre(5, 5, 5), 0.3f, Id(db, "crate"));
            sim.AddBody(crate);
            sim.ApplyToBody("fire", crate);
            Assert.True(sim.ApplyToBody("water", crate));
            Assert.False(crate.IsBurning);
            Assert.Equal(255, crate.Wet);
            Assert.False(crate.Burnt);
        }

        [Fact]
        public void WetBodiesCatchFireFarLessOften()
        {
            int Caught(bool wet)
            {
                int n = 0;
                for (ulong seed = 1; seed <= 200; seed++)
                {
                    var (w, db, sim) = Setup();
                    Grass(w, db, 4, 3, 3);
                    var crate = new ChemistryBody(Centre(4, 3, 3), 0.3f, Id(db, "crate"));
                    sim.AddBody(crate);
                    if (wet) sim.ApplyToBody("water", crate);
                    sim.Apply("fire", 4, 3, 3);
                    Run(sim, 1, seed);
                    if (crate.IsBurning) n++;
                }
                return n;
            }
            int dry = Caught(false), wetN = Caught(true);
            Assert.True(dry > 30 && wetN < dry / 3, $"dry {dry} wet {wetN}");
        }

        [Fact]
        public void BodyDoesNothingUntilItBurns()
        {
            var (w, db, sim) = Setup();
            for (int x = 0; x < 6; x++) Grass(w, db, x, 3, 3);
            sim.AddBody(new ChemistryBody(Centre(2, 3, 3), 0.4f, Id(db, "crate")));
            Run(sim, 100);
            Assert.Equal(0, sim.TotalIgnitions);
        }

        [Fact]
        public void SameSeedGivesSameOutcomeWithBodies()
        {
            ulong Go(ulong seed)
            {
                var (w, db, sim) = Setup();
                for (int x = 0; x < 20; x++) for (int z = 0; z < 6; z++) Grass(w, db, x, 3, z);
                var b = new ChemistryBody(Centre(0, 3, 2), 0.4f, Id(db, "crate"));
                sim.AddBody(b);
                sim.ApplyToBody("fire", b);
                Run(sim, 12, seed);
                return sim.StateHash() ^ (ulong)(b.BurnLeft + 1000 * b.Fire);
            }
            Assert.Equal(Go(5), Go(5));
            Assert.NotEqual(Go(5), Go(6));
        }

        [Fact]
        public void ResetPutsBodiesOutButKeepsThem()
        {
            var (w, db, sim) = Setup();
            var b = new ChemistryBody(Centre(2, 3, 3), 0.3f, Id(db, "crate"));
            sim.AddBody(b);
            sim.ApplyToBody("fire", b);
            sim.Reset();
            Assert.False(b.IsBurning);
            Assert.Single(sim.Bodies);
        }
    }
}
