using BTTYEngine.Fluids;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class FluidMeshTests
    {
        static readonly Color C = new Color(1, 2, 3);
        const int M = FluidSim.MaxLevel;

        // A world with a floor at y 0..1 and a sealed walled cell so that settled water stays where we put it.
        static (VoxelWorld, FluidSim) Setup()
        {
            var w = new VoxelWorld(2, 2, 2);
            for (int x = 0; x < 20; x++) for (int z = 0; z < 20; z++) for (int y = 0; y < 2; y++) w.SetVoxel(x, y, z, true, 1, VoxelType.Ground, C, C);
            return (w, new FluidSim(w));
        }

        static void Wall(VoxelWorld w, int x, int y, int z) => w.SetVoxel(x, y, z, true, 1, VoxelType.Ground, C, C);

        static void Box(VoxelWorld w, int x, int z)
        {
            // walls around (x, z) at y = 2
            Wall(w, x + 1, 2, z); Wall(w, x - 1, 2, z); Wall(w, x, 2, z + 1); Wall(w, x, 2, z - 1);
        }

        [Fact]
        public void NoWaterMeansNoGeometry()
        {
            var (_, sim) = Setup();
            var mesh = new FluidMesh();
            mesh.Build(sim);
            Assert.Equal(0, mesh.QuadCount);
            Assert.Equal(0, mesh.BatchCount);
        }

        [Fact]
        public void OneFullCellInAWellHasOnlyATopFace()
        {
            var (w, sim) = Setup(); Box(w, 5, 5);
            sim.AddWater(5, 2, 5, M);
            var mesh = new FluidMesh(); mesh.Build(sim);
            Assert.Equal(1, mesh.QuadCount);   // walls hide all four sides
        }

        [Fact]
        public void OpenCellShowsTopAndFourSides()
        {
            var (_, sim) = Setup();
            sim.AddWater(5, 2, 5, M);
            // Do not step: the water is still a single cell.
            var mesh = new FluidMesh(); mesh.Build(sim);
            Assert.Equal(5, mesh.QuadCount);
        }

        [Fact]
        public void SharedSidesBetweenEqualNeighboursAreHidden()
        {
            var (_, sim) = Setup();
            sim.AddWater(5, 2, 5, M); sim.AddWater(6, 2, 5, M);
            var mesh = new FluidMesh(); mesh.Build(sim);
            Assert.Equal(2 + 6, mesh.QuadCount);   // two tops, six outer sides
        }

        [Fact]
        public void StackedFullCellsHideTheInnerTop()
        {
            var (w, sim) = Setup(); Box(w, 5, 5); Wall(w, 6, 3, 5); Wall(w, 4, 3, 5); Wall(w, 5, 3, 6); Wall(w, 5, 3, 4);
            sim.AddWater(5, 2, 5, M); sim.AddWater(5, 3, 5, M);
            var mesh = new FluidMesh(); mesh.Build(sim);
            Assert.Equal(1, mesh.QuadCount);       // only the upper cell's top
        }

        [Fact]
        public void PartialCellsDrawTheirActualHeight()
        {
            var (w, sim) = Setup(); Box(w, 5, 5);
            sim.AddWater(5, 2, 5, M / 4);
            var mesh = new FluidMesh(); mesh.Build(sim);
            float floor = 2 * Voxel.SIZE - Voxel.HALF_SIZE;
            Assert.Equal(floor + Voxel.SIZE / 4f, mesh.Batches[0].Vertices[0].position.Y, 3);
        }

        [Fact]
        public void ExposedSideIsOnlyTheDifferenceToTheLowerNeighbour()
        {
            var (_, sim) = Setup();
            sim.AddWater(5, 2, 5, M); sim.AddWater(6, 2, 5, M / 2);
            var mesh = new FluidMesh(); mesh.Build(sim);
            // The shared face between a full and a half cell is visible from the full cell's side only, and only for its upper half.
            float shared = 5 * Voxel.SIZE + Voxel.HALF_SIZE;
            float floor = 2 * Voxel.SIZE - Voxel.HALF_SIZE;
            bool found = false;
            foreach (var b in mesh.Batches)
                for (int v = 0; v < b.VertexCount; v += 4)
                    if (System.Math.Abs(b.Vertices[v].position.X - shared) < 1e-4f && System.Math.Abs(b.Vertices[v + 2].position.X - shared) < 1e-4f
                        && System.Math.Abs(b.Vertices[v].position.Y - (floor + Voxel.SIZE)) < 1e-3f)
                    { found = true; Assert.Equal(floor + Voxel.SIZE / 2f, b.Vertices[v + 2].position.Y, 3); }
            Assert.True(found);
        }

        [Fact]
        public void UpdateRebuildsOnlyWhenTheWaterChanged()
        {
            var (_, sim) = Setup();
            var mesh = new FluidMesh();
            sim.AddWater(5, 2, 5, M);
            Assert.True(mesh.Update(sim));
            Assert.False(mesh.Update(sim));
            sim.AddWater(7, 2, 5, 10);
            Assert.True(mesh.Update(sim));
        }

        [Fact]
        public void ResetEmptiesTheMeshOnTheNextUpdate()
        {
            var (_, sim) = Setup();
            var mesh = new FluidMesh();
            sim.AddWater(5, 2, 5, M);
            mesh.Update(sim);
            Assert.True(mesh.QuadCount > 0);
            sim.Reset();
            Assert.True(mesh.Update(sim));   // the version changed even though nothing was added
            Assert.Equal(0, mesh.QuadCount);
        }

        [Fact]
        public void LargeBodiesSplitIntoBatchesThatFitSixteenBitIndices()
        {
            var (_, sim) = Setup();
            for (int x = 0; x < 20; x++) for (int z = 0; z < 20; z++) for (int y = 2; y < 6; y++) sim.AddWater(x, y, z, M);
            var mesh = new FluidMesh(); mesh.Build(sim);
            Assert.True(mesh.BatchCount > 1 || mesh.QuadCount * 4 <= FluidBatch.MaxVertices);
            foreach (var b in mesh.Batches) Assert.InRange(b.VertexCount, 0, FluidBatch.MaxVertices);
        }

        [Fact]
        public void OutputIsOrderIndependentOfHowWaterWasAdded()
        {
            ulong H(bool reverse)
            {
                var (_, sim) = Setup();
                var xs = new[] { 3, 4, 5, 6, 7 };
                if (reverse) System.Array.Reverse(xs);
                foreach (var x in xs) sim.AddWater(x, 2, 5, M / 2 + x);
                var mesh = new FluidMesh(); mesh.Build(sim);
                var h = SimHash.Create();
                foreach (var b in mesh.Batches) for (int i = 0; i < b.VertexCount; i++) { h.Add(b.Vertices[i].position.X); h.Add(b.Vertices[i].position.Y); h.Add(b.Vertices[i].position.Z); }
                return h.Value;
            }
            Assert.Equal(H(false), H(true));
        }
    }
}
