using System.IO;
using System.Text;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class FireVisualAdapterTests
    {
        static (VoxelWorld, DefinitionDb, ChemistrySim) Setup()
        {
            var db = DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(
                @"{""elements"":[{""id"":""fire""}],""materials"":[{""id"":""grass"",""flammability"":0.5,""burnTicks"":1000}],
                   ""rules"":[{""id"":""r"",""source"":""fire"",""target"":""grass"",""effect"":""ignite""}]}")))).Value;
            var w = new VoxelWorld(2, 2, 2);
            return (w, db, new ChemistrySim(w, db));
        }

        static void Grass(VoxelWorld w, int x, int y, int z) => w.SetVoxel(x, y, z, true, 1, VoxelType.Ground, Color.Green, Color.Green, 1);

        [Fact]
        public void OneEmitterPerBucketAndNoneWhenNothingBurns()
        {
            var (w, _, sim) = Setup();
            var fire = new FireManager(1, false);
            var a = new FireVisualAdapter();
            a.Update(sim, fire);
            Assert.Equal(0, a.ActiveEmitters);

            Grass(w, 2, 2, 2); Grass(w, 3, 2, 2); Grass(w, 10, 2, 10);
            sim.Apply("fire", 2, 2, 2); sim.Apply("fire", 3, 2, 2); sim.Apply("fire", 10, 2, 10);
            a.Update(sim, fire);
            Assert.Equal(2, a.ActiveEmitters); // (2,2,2) and (3,2,2) share a 2x2x2 bucket
            Assert.Equal(2, fire.Emitters.Count);
        }

        [Fact]
        public void EmittersAreRemovedAndPooledWhenFireDies()
        {
            var (w, _, sim) = Setup();
            var fire = new FireManager(1, false);
            var a = new FireVisualAdapter();
            Grass(w, 2, 2, 2);
            sim.Apply("fire", 2, 2, 2);
            a.Update(sim, fire);
            Assert.Equal(1, a.ActiveEmitters);

            w.SetVoxelActive(2, 2, 2, false);
            // simulate burn-out by clearing through a step with the cell gone: extinguish directly is not available, so rebuild the sim
            var sim2 = new ChemistrySim(w, Setup().Item2);
            a.Update(sim2, fire);
            Assert.Equal(0, a.ActiveEmitters);
            Assert.Empty(fire.Emitters);
            Assert.Equal(1, fire.PooledEmitters);
        }

        [Fact]
        public void EmitterCountAndLightsAreCapped()
        {
            var (w, _, sim) = Setup();
            var fire = new FireManager(1, false);
            var a = new FireVisualAdapter { MaxEmitters = 5, MaxLights = 3 };
            for (int i = 0; i < 20; i++) { Grass(w, i * 2, 2, 3); sim.Apply("fire", i * 2, 2, 3); }
            a.Update(sim, fire);
            Assert.Equal(5, a.ActiveEmitters);
            for (int i = 0; i < 20; i++) fire.Update(100, null); // let the grids heat up
            w.ClearPointLights();
            Assert.Equal(3, a.RegisterPointLights(w));
            Assert.True(w.PointLights.Count <= 3);
        }

        [Fact]
        public void StrongerBucketsWinWhenCapped()
        {
            var (w, _, sim) = Setup();
            var fire = new FireManager(1, false);
            var a = new FireVisualAdapter { MaxEmitters = 1 };
            Grass(w, 20, 2, 20);                 // lone burning cell
            sim.Apply("fire", 20, 2, 20);
            for (int x = 0; x < 2; x++) for (int y = 2; y < 4; y++) for (int z = 0; z < 2; z++) { Grass(w, x, y, z); sim.Apply("fire", x, y, z); }
            a.Update(sim, fire);
            Assert.Equal(1, a.ActiveEmitters);
            Assert.True(fire.Emitters[0].Position.X < 5f, "the 8-cell bucket near the origin should win");
        }

        [Fact]
        public void ClearReturnsEverything()
        {
            var (w, _, sim) = Setup();
            var fire = new FireManager(1, false);
            var a = new FireVisualAdapter();
            Grass(w, 2, 2, 2); sim.Apply("fire", 2, 2, 2);
            a.Update(sim, fire);
            a.Clear(fire);
            Assert.Equal(0, a.ActiveEmitters);
            Assert.Empty(fire.Emitters);
        }
    }
}
