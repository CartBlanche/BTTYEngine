using System.Collections.Generic;
using System.Linq;
using BTTYEngine.Fluids;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class FluidSimTests
    {
        const int M = FluidSim.MaxLevel;
        static readonly Color C = new Color(1, 2, 3);

        static VoxelWorld NewWorld() => new VoxelWorld(2, 2, 2); // 32 x 32 x 64 voxels

        static void Solid(VoxelWorld w, int x, int y, int z) => w.SetVoxel(x, y, z, true, 1, VoxelType.Ground, C, C);

        static void Floor(VoxelWorld w, int size = 30, int thickness = 2)
        {
            for (int x = 0; x < size; x++) for (int z = 0; z < size; z++) for (int y = 0; y < thickness; y++) Solid(w, x, y, z);
        }

        /// <summary>Square basin with walls: interior x,z in [x0, x0+n) on a floor already at y &lt; 2, walls up to y = 2 + height - 1.</summary>
        static void Basin(VoxelWorld w, int x0, int z0, int n, int height)
        {
            for (int i = -1; i <= n; i++)
                for (int y = 2; y < 2 + height; y++)
                {
                    Solid(w, x0 + i, y, z0 - 1); Solid(w, x0 + i, y, z0 + n);
                    Solid(w, x0 - 1, y, z0 + i); Solid(w, x0 + n, y, z0 + i);
                }
        }

        static void Run(FluidSim sim, int steps, long start = 0)
        {
            for (int i = 0; i < steps; i++)
            {
                long t = start + i;
                sim.Step(new SimStep(t, 1f / 60f, SimRng.SplitMix64((ulong)t)));
            }
        }

        static long SumLevels(FluidSim sim)
        {
            var cells = new List<FluidCell>();
            sim.GetCells(cells);
            return cells.Sum(c => (long)c.Level);
        }

        [Fact]
        public void WaterFallsAndRestsOnTheFloor()
        {
            var w = NewWorld(); Floor(w);
            var sim = new FluidSim(w);
            sim.AddWater(10, 12, 10, 200);
            Run(sim, 40);
            Assert.Equal(0, sim.Level(10, 12, 10));
            // floor top is y = 1, so water rests in y = 2
            var cells = new List<FluidCell>(); sim.GetCells(cells);
            Assert.All(cells, c => Assert.Equal(2, c.Y));
            Assert.Equal(200, SumLevels(sim));
        }

        [Fact]
        public void VolumeIsConservedAndTrackedExactly()
        {
            var w = NewWorld(); Floor(w); Basin(w, 8, 8, 6, 3);
            var sim = new FluidSim(w);
            sim.AddWater(10, 8, 10, M * 5 + 77);
            sim.AddWater(12, 9, 12, 300);
            Run(sim, 200);
            Assert.Equal(sim.TotalAdded - sim.TotalDrained - sim.TotalEvaporated - sim.LostVolume, sim.Volume);
            Assert.Equal(sim.Volume, SumLevels(sim));
            Assert.Equal(M * 5 + 77 + 300, sim.Volume);
        }

        [Fact]
        public void WaterLevelsOutFlatInsideWalls()
        {
            var w = NewWorld(); Floor(w); Basin(w, 8, 8, 5, 3);
            var sim = new FluidSim(w);
            sim.AddWater(10, 2, 10, M * 5);   // one fifth of a layer's worth per cell on average: 5 cells' worth over 25 cells
            Run(sim, 400);
            // Levels are whole numbers and flow is a fifth of the difference, so a settled surface may keep a slope of up to 4 units per cell.
            int sum = 0;
            for (int x = 8; x < 13; x++) for (int z = 8; z < 13; z++)
            {
                sum += sim.Level(x, 2, z);
                if (x < 12) Assert.InRange(System.Math.Abs(sim.Level(x, 2, z) - sim.Level(x + 1, 2, z)), 0, 4);
                if (z < 12) Assert.InRange(System.Math.Abs(sim.Level(x, 2, z) - sim.Level(x, 2, z + 1)), 0, 4);
            }
            Assert.Equal(M * 5, sum);
            Assert.Equal(0, sim.PendingCount);
        }

        [Fact]
        public void BasinFillsFromTheBottomUp()
        {
            var w = NewWorld(); Floor(w); Basin(w, 8, 8, 4, 4);
            var sim = new FluidSim(w);
            for (int x = 8; x < 12; x++) for (int z = 8; z < 12; z++) sim.AddWater(x, 2, z, M);          // one full layer (4x4)
            for (int x = 8; x < 10; x++) for (int z = 8; z < 12; z++) sim.AddWater(x, 3, z, M);          // and half a layer on top, on one side
            Run(sim, 600);
            for (int x = 8; x < 12; x++) for (int z = 8; z < 12; z++) Assert.InRange(sim.Level(x, 2, z), M * 97 / 100, M);
            int sum = 0, mn = M, mx = 0;
            for (int x = 8; x < 12; x++) for (int z = 8; z < 12; z++) { int l = sim.Level(x, 3, z); sum += l; mn = System.Math.Min(mn, l); mx = System.Math.Max(mx, l); }
            Assert.InRange(sum, M * 8 - 100, M * 8 + 100);   // the rest is in the floor layer's last few units
            Assert.InRange(mx - mn, 0, 60);
        }

        [Fact]
        public void WallsContainTheWater()
        {
            var w = NewWorld(); Floor(w); Basin(w, 8, 8, 4, 6);
            var sim = new FluidSim(w);
            sim.AddWater(9, 2, 9, M * 30);
            Run(sim, 600);
            var cells = new List<FluidCell>(); sim.GetCells(cells);
            Assert.All(cells, c => { Assert.InRange(c.X, 8, 11); Assert.InRange(c.Z, 8, 11); });
        }

        [Fact]
        public void SettledWaterCostsNothing()
        {
            var w = NewWorld(); Floor(w); Basin(w, 8, 8, 4, 3);
            var sim = new FluidSim(w);
            sim.AddWater(9, 2, 9, M * 6);
            Run(sim, 600);
            Assert.Equal(0, sim.PendingCount);
            ulong h = sim.StateHash();
            Run(sim, 50, start: 600);
            Assert.Equal(h, sim.StateHash());
        }

        [Fact]
        public void WaterSpillsOverALedgeAndFallsToTheLowerFloor()
        {
            var w = NewWorld(); Floor(w, 30, 2);
            for (int x = 10; x < 20; x++) for (int z = 5; z < 15; z++) for (int y = 2; y < 6; y++) Solid(w, x, y, z); // raised block, top at y = 5
            var sim = new FluidSim(w);
            sim.AddWater(14, 6, 10, M * 6);
            Run(sim, 800);
            var cells = new List<FluidCell>(); sim.GetCells(cells);
            Assert.True(cells.Any(c => c.Y == 2 && (c.X < 10 || c.X >= 20 || c.Z < 5 || c.Z >= 15)), "water should reach the lower floor");
            Assert.Equal(M * 6, SumLevels(sim));
        }

        [Fact]
        public void PlacingAVoxelDisplacesWaterWithoutLosingIt()
        {
            var w = NewWorld(); Floor(w); Basin(w, 8, 8, 6, 4);
            var sim = new FluidSim(w);
            sim.AddWater(10, 2, 10, M * 12);
            Run(sim, 300);
            long before = sim.Volume;
            Solid(w, 10, 2, 10);
            Solid(w, 11, 2, 10);
            Run(sim, 300, start: 300);
            Assert.Equal(before, sim.Volume + sim.LostVolume);
            Assert.Equal(0, sim.LostVolume);
            Assert.Equal(0, sim.Level(10, 2, 10));
        }

        [Fact]
        public void RemovingAWallReleasesTheWater()
        {
            var w = NewWorld(); Floor(w); Basin(w, 8, 8, 4, 3);
            var sim = new FluidSim(w);
            sim.AddWater(9, 2, 9, M * 16);
            Run(sim, 300);
            Assert.Equal(0, sim.PendingCount);
            for (int y = 2; y < 5; y++) w.SetVoxelActive(12, y, 9, false);   // knock a hole in the +X wall
            Run(sim, 400, start: 300);
            Assert.True(sim.Level(12, 2, 9) > 0 || sim.Level(13, 2, 9) > 0, "water should flow out through the gap");
            Assert.Equal(M * 16, sim.Volume);
        }

        [Fact]
        public void SourceAddsEveryStepAndDrainRemoves()
        {
            var w = NewWorld(); Floor(w); Basin(w, 8, 8, 6, 5);
            var sim = new FluidSim(w);
            sim.AddSource(10, 3, 10, 40);
            Run(sim, 50);
            Assert.Equal(2000, sim.Volume);
            sim.ClearSources();
            sim.FilmEvaporation = 40;
            sim.AddDrain(8, 2, 8);
            Run(sim, 3000, start: 50);
            Assert.Equal(0, sim.Volume);                                  // thin residue dries up, so the drain really empties the basin
            Assert.Equal(sim.TotalAdded, sim.TotalDrained + sim.TotalEvaporated);
        }

        [Fact]
        public void SourceInAFullCellRisesInsteadOfLosingWater()
        {
            var w = NewWorld(); Floor(w);
            for (int y = 2; y < 6; y++) { Solid(w, 9, y, 10); Solid(w, 11, y, 10); Solid(w, 10, y, 9); Solid(w, 10, y, 11); } // a 1x1 well
            var sim = new FluidSim(w);
            sim.AddSource(10, 2, 10, M);
            Run(sim, 4);
            Assert.True(sim.Level(10, 2, 10) == M && sim.Level(10, 3, 10) == M);
            Assert.Equal(sim.TotalAdded, sim.Volume);
        }

        [Fact]
        public void SameInputsGiveSameWaterAndDifferentInputsDiffer()
        {
            ulong Go(int amount)
            {
                var w = NewWorld(); Floor(w); Basin(w, 8, 8, 8, 3);
                var sim = new FluidSim(w);
                sim.AddWater(11, 6, 11, amount);
                sim.AddWater(9, 4, 12, 300);
                Run(sim, 150);
                return sim.StateHash();
            }
            Assert.Equal(Go(1500), Go(1500));
            Assert.NotEqual(Go(1500), Go(1501));
        }

        [Fact]
        public void SpreadHasNoStrongDirectionalBias()
        {
            var w = NewWorld(); Floor(w, 31); Basin(w, 1, 1, 29, 3);   // walled and symmetric about x = z = 15
            var sim = new FluidSim(w);
            sim.AddWater(15, 2, 15, M * 8);
            Run(sim, 400);
            var cells = new List<FluidCell>(); sim.GetCells(cells);
            long east = cells.Where(c => c.X > 15).Sum(c => (long)c.Level), west = cells.Where(c => c.X < 15).Sum(c => (long)c.Level);
            long north = cells.Where(c => c.Z > 15).Sum(c => (long)c.Level), south = cells.Where(c => c.Z < 15).Sum(c => (long)c.Level);
            Assert.InRange(System.Math.Abs(east - west), 0, M);
            Assert.InRange(System.Math.Abs(north - south), 0, M);
        }

        [Fact]
        public void FlowingWaterHasACurrentThatFadesWhenItSettles()
        {
            var w = NewWorld(); Floor(w);
            // A long walled channel along +X with a source at one end and a drain at the other.
            for (int x = 3; x <= 24; x++) { Solid(w, x, 2, 9); Solid(w, x, 2, 11); Solid(w, x, 3, 9); Solid(w, x, 3, 11); }
            Solid(w, 2, 2, 10); Solid(w, 2, 3, 10);
            var sim = new FluidSim(w);
            sim.AddSource(3, 2, 10, 80);
            sim.AddDrain(24, 2, 10);
            Run(sim, 300);
            var mid = sim.CurrentAt(12, 2, 10);
            Assert.True(mid.X > 0.05f, $"downstream current {mid}");
            Assert.True(System.Math.Abs(mid.Z) < System.Math.Abs(mid.X), "the current runs along the channel");
            Assert.Equal(0f, mid.Y);                       // falling water adds no vertical current

            sim.ClearSources();
            Run(sim, 3000, start: 300);
            Assert.Equal(Vector3.Zero, sim.CurrentAt(12, 2, 10));
        }

        [Fact]
        public void StillWaterHasNoCurrent()
        {
            var w = NewWorld(); Floor(w); Basin(w, 8, 8, 5, 3);
            var sim = new FluidSim(w);
            for (int x = 8; x < 13; x++) for (int z = 8; z < 13; z++) sim.AddWater(x, 2, z, M);
            Run(sim, 200);
            Assert.Equal(Vector3.Zero, sim.CurrentAt(10, 2, 10));
        }

        [Fact]
        public void ResetClearsEverythingAndTheSimIsUsableAgain()
        {
            var w = NewWorld(); Floor(w);
            var sim = new FluidSim(w);
            sim.AddSource(5, 3, 5, 20);
            Run(sim, 10);
            sim.Reset();
            Assert.Equal(0, sim.Volume);
            Assert.Equal(0, sim.CellCount);
            Run(sim, 10, start: 10);
            Assert.Equal(0, sim.Volume);     // the source was cleared too
            sim.AddWater(5, 3, 5, 100);
            Assert.Equal(100, sim.Volume);
        }

        [Fact]
        public void ProfileSetsTheTuningValues()
        {
            var db = BTTYEngine.Defs.DefinitionDb.Load(("t", new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                @"{""fluids"":[{""id"":""oil"",""density"":850,""spreadIterations"":2,""filmEvaporation"":7,""linearDrag"":4,""angularDrag"":3}]}")))).Value;
            db.TryFluid("oil", out var oil);
            var sim = new FluidSim(NewWorld());
            sim.ApplyProfile(oil);
            Assert.Equal(850f, sim.Density);
            Assert.Equal(2, sim.SpreadIterations);
            Assert.Equal(7, sim.FilmEvaporation);
            Assert.Equal(4f, sim.LinearDrag);
            Assert.Equal(3f, sim.AngularDrag);
        }

        [Fact]
        public void WaterNeverEntersSolidOrOutOfBoundsCells()
        {
            var w = NewWorld(); Floor(w);
            var sim = new FluidSim(w);
            Assert.Equal(0, sim.AddWater(5, 0, 5, 100));    // inside the floor
            Assert.Equal(0, sim.AddWater(-1, 3, 5, 100));
            Assert.Equal(0, sim.Volume);
        }
    }
}
