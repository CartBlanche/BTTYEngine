using System.IO;
using System.Text;
using BTTYEngine.Defs;
using Microsoft.Xna.Framework;
using Xunit;
using static BTTYEngine.Tests.VoxelPhysicsTestKit;

namespace BTTYEngine.Tests
{
    /// <summary>Cutting voxels with a tool: a material says how many hits it takes (0 = cannot be cut).</summary>
    public class VoxelCutterTests
    {
        const string Json = @"{""materials"":[{""id"":""stone""},{""id"":""wood"",""chopHits"":3}]}";

        static DefinitionDb Db(string json = Json) => DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(json)))).Value;
        static byte Id(DefinitionDb db, string m) { db.TryMaterial(m, out var d); return d.Id; }

        static VoxelWorld World(DefinitionDb db)
        {
            var w = Floor(material: Id(db, "stone"));
            w.SetVoxel(8, FloorTopIndex + 1, 8, true, 0, VoxelType.Ground, C, C, Id(db, "wood"));
            return w;
        }

        [Fact]
        public void Wood_gives_way_on_the_last_hit_and_stone_never_does()
        {
            var db = Db(); var w = World(db); var cutter = new VoxelCutter(w, db);
            Assert.Equal(CutResult.Damaged, cutter.Hit(8, FloorTopIndex + 1, 8));
            Assert.Equal(CutResult.Damaged, cutter.Hit(8, FloorTopIndex + 1, 8));
            Assert.True(w.GetVoxel(8, FloorTopIndex + 1, 8).Active);
            Assert.Equal(CutResult.Removed, cutter.Hit(8, FloorTopIndex + 1, 8));
            Assert.False(w.GetVoxel(8, FloorTopIndex + 1, 8).Active);
            for (int i = 0; i < 10; i++) Assert.Equal(CutResult.None, cutter.Hit(8, FloorTopIndex, 8));
            Assert.Equal(CutResult.None, cutter.Hit(8, FloorTopIndex + 1, 8));          // empty now
            Assert.Equal(CutResult.None, cutter.Hit(-1, 0, 0));
        }

        [Fact]
        public void Damage_is_forgotten_when_the_voxel_goes_or_the_cutter_is_reset_but_not_when_only_its_colour_changes()
        {
            var db = Db(); var w = World(db); var cutter = new VoxelCutter(w, db);
            cutter.Hit(8, FloorTopIndex + 1, 8); cutter.Hit(8, FloorTopIndex + 1, 8);
            w.SetVoxel(8, FloorTopIndex + 1, 8, true, 0, VoxelType.Ground, Color.Black, Color.Black, Id(db, "wood"));     // scorched
            Assert.Equal(CutResult.Removed, cutter.Hit(8, FloorTopIndex + 1, 8));
            w.SetVoxel(8, FloorTopIndex + 1, 8, true, 0, VoxelType.Ground, C, C, Id(db, "wood"));
            cutter.Hit(8, FloorTopIndex + 1, 8); cutter.Hit(8, FloorTopIndex + 1, 8);
            w.SetVoxelActive(8, FloorTopIndex + 1, 8, false);
            w.SetVoxel(8, FloorTopIndex + 1, 8, true, 0, VoxelType.Ground, C, C, Id(db, "wood"));
            Assert.Equal(CutResult.Damaged, cutter.Hit(8, FloorTopIndex + 1, 8));
            cutter.Hit(8, FloorTopIndex + 1, 8); cutter.Reset();
            Assert.Equal(CutResult.Damaged, cutter.Hit(8, FloorTopIndex + 1, 8));
        }

        [Fact]
        public void A_bad_chop_count_is_reported()
        {
            var result = DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(Json.Replace("3", "-1")))));
            Assert.Contains(result.Diagnostics, d => d.ToString().Contains("DEF055"));
        }
    }
}
