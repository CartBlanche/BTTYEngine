using System;
using System.IO;
using System.Linq;
using System.Text;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Physics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;
using static BTTYEngine.Tests.VoxelPhysicsTestKit;

namespace BTTYEngine.Tests
{
    /// <summary>P5: hard hits between listed materials throw a spark element, and ordinary rules say what a spark can light.</summary>
    [Collection(VoxelPhysicsTestKit.CollectionName)]
    public class ImpactSparkTests
    {
        const string Json = @"{
          ""elements"":[{""id"":""fire""},{""id"":""spark""},{""id"":""water""}],
          ""materials"":[
            {""id"":""stone"",""density"":2500,""friction"":0.6},
            {""id"":""steel"",""density"":7800,""friction"":0.5},
            {""id"":""wood"",""density"":600,""friction"":0.8,""flammability"":0.25,""burnTicks"":100},
            {""id"":""straw"",""density"":150,""friction"":0.6,""flammability"":1,""burnTicks"":100}
          ],
          ""rules"":[
            {""id"":""spark-straw"",""source"":""spark"",""target"":""straw"",""effect"":""ignite"",""chance"":1},
            {""id"":""fire-straw"",""source"":""fire"",""target"":""straw"",""effect"":""ignite"",""chance"":0.1},
            {""id"":""water-straw"",""source"":""water"",""target"":""straw"",""effect"":""wet""}
          ],
          ""impacts"":[
            {""between"":[""steel"",""stone""],""emits"":""spark"",""minSpeed"":3,""chance"":1,""reach"":1}
          ]}";

        static DefinitionDb Db(string json = Json) => DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(json)))).Value;
        static byte Id(DefinitionDb db, string m) { db.TryMaterial(m, out var d); return d.Id; }
        static byte El(DefinitionDb db, string e) { db.TryElement(e, out var d); return d.Id; }

        // A stone floor with one straw voxel set into its surface at (9, top, 8). Voxel (8, top, 8) is the stone beside it, centred on x 4.
        static VoxelWorld World(DefinitionDb db, string beside = "straw")
        {
            var w = Floor(material: Id(db, "stone"));
            w.SetVoxel(9, FloorTopIndex, 8, true, 0, VoxelType.Ground, C, C, Id(db, beside));
            return w;
        }

        sealed class Setup
        {
            public Rig Rig; public ChemistrySim Chem; public ChemistryImpactCoupler Coupler; public DefinitionDb Db; public int Sparks, Lit;
        }

        static Setup Make(DefinitionDb db, VoxelWorld w)
        {
            var s = new Setup { Db = db, Rig = VoxelPhysicsTestKit.Make(w, db), Chem = new ChemistrySim(w, db) };
            s.Coupler = new ChemistryImpactCoupler(s.Rig.Physics, s.Chem, db);
            s.Coupler.Struck += k => { s.Sparks++; s.Lit += k.Lit; };
            s.Rig.Clock.Add(s.Coupler);
            return s;
        }

        static void Drop(Setup s, string material, float height) =>
            s.Rig.Physics.Create(BodySpec.Box(new Vector3(0.15f), new Vector3(4f, FloorSurface + 0.15f + height, 4f)) with { Material = Id(s.Db, material), Restitution = 0f });

        [Fact]
        public void Steel_dropped_hard_on_stone_lights_the_straw_beside_the_hit_with_ordinary_fire()
        {
            var db = Db(); var w = World(db); var s = Make(db, w);
            Drop(s, "steel", 1.5f);                 // about 5.4 m/s
            s.Rig.Seconds(1f);
            Assert.Equal(1, s.Sparks);
            Assert.True(s.Chem.IsBurning(9, FloorTopIndex, 8));
            Assert.Equal(El(db, "fire"), s.Chem.BurningCells().First().element);
        }

        [Theory]
        [InlineData("steel", 0.3f)]          // about 2.4 m/s: a hard enough hit for an impact event, too soft to spark
        [InlineData("wood", 1.5f)]           // wood on stone is not in the table
        public void A_soft_hit_or_an_unlisted_pair_throws_no_spark(string material, float height)
        {
            var db = Db(); var s = Make(db, World(db));
            Drop(s, material, height);
            s.Rig.Seconds(1f);
            Assert.Equal(0, s.Sparks);
            Assert.False(s.Chem.IsBurning(9, FloorTopIndex, 8));
        }

        [Fact]
        public void A_spark_never_lights_wet_material()
        {
            var db = Db(); var s = Make(db, World(db));
            s.Chem.Apply("water", 9, FloorTopIndex, 8);
            Drop(s, "steel", 1.5f);
            s.Rig.Seconds(1f);
            Assert.Equal(1, s.Sparks);
            Assert.False(s.Chem.IsBurning(9, FloorTopIndex, 8));
        }

        sealed class Pool : IFluidSource
        {
            public int X, Y, Z;
            public int WaterLevel(int x, int y, int z) => x == X && y == Y && z == Z ? 255 : 0;
            public int TakeWater(int x, int y, int z, int amount) => 0;
        }

        [Fact]
        public void A_spark_does_nothing_next_to_water()
        {
            var db = Db(); var s = Make(db, World(db));
            s.Chem.Fluid = new Pool { X = 9, Y = FloorTopIndex + 1, Z = 8 };        // water standing on the straw
            var rng = new SimRng(1);
            Assert.Equal(0, s.Chem.Strike(El(db, "spark"), 8, FloorTopIndex, 8, 1, ref rng));
        }

        [Fact]
        public void Reach_limits_how_far_a_spark_scatters_and_buried_cells_are_left_alone()
        {
            var db = Db(); var w = World(db);
            w.SetVoxel(11, FloorTopIndex, 8, true, 0, VoxelType.Ground, C, C, Id(db, "straw"));       // three cells from the strike
            w.SetVoxel(8, FloorTopIndex - 1, 8, true, 0, VoxelType.Ground, C, C, Id(db, "straw"));    // under the struck stone
            var chem = new ChemistrySim(w, db); var rng = new SimRng(1);
            Assert.Equal(1, chem.Strike(El(db, "spark"), 8, FloorTopIndex, 8, 1, ref rng));
            Assert.False(chem.IsBurning(11, FloorTopIndex, 8));
            Assert.False(chem.IsBurning(8, FloorTopIndex - 1, 8));
        }

        [Fact]
        public void The_material_on_material_rule_is_still_rejected_and_bad_impact_entries_are_reported()
        {
            var rule = Json.Replace(@"""source"":""spark""", @"""source"":""steel""");
            Assert.Contains(DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(rule)))).Diagnostics, d => d.ToString().Contains("RULE3"));
            foreach (var (from, to, code) in new[]
            {
                (@"""between"":[""steel"",""stone""]", @"""between"":[""steel""]", "DEF051"),
                (@"""between"":[""steel"",""stone""]", @"""between"":[""steel"",""cheese""]", "DEF051"),
                (@"""emits"":""spark""", @"""emits"":""steel""", "DEF052"),
                (@"""reach"":1", @"""reach"":9", "DEF053"),
            })
            {
                var result = DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(Json.Replace(from, to)))));
                Assert.Contains(result.Diagnostics, d => d.ToString().Contains(code));
            }
        }

        [Fact]
        public void A_reported_hit_such_as_a_swung_blade_sparks_like_a_physics_impact_once()
        {
            var db = Db(); var w = World(db); var s = Make(db, w);
            s.Coupler.Report(Id(db, "steel"), Id(db, "stone"), new Vector3(4f, FloorSurface, 4f), Vector3.Up, 7f);
            s.Rig.Seconds(0.5f);
            Assert.Equal(1, s.Sparks);
            Assert.True(s.Chem.IsBurning(9, FloorTopIndex, 8));
        }

        [Fact]
        public void A_reported_hit_obeys_the_table()
        {
            var db = Db(); var s = Make(db, World(db));
            s.Coupler.Report(Id(db, "steel"), Id(db, "stone"), new Vector3(4f, FloorSurface, 4f), Vector3.Up, 2f);     // too slow
            s.Coupler.Report(Id(db, "wood"), Id(db, "stone"), new Vector3(4f, FloorSurface, 4f), Vector3.Up, 7f);      // not listed
            s.Rig.Seconds(0.5f);
            Assert.Equal(0, s.Sparks);
        }

        [Fact]
        public void Reading_impacts_allocates_nothing_when_nothing_catches()
        {
            var db = Db(); var w = World(db, "stone"); var s = Make(db, w);
            for (int i = 0; i < 6; i++) Drop(s, "steel", 1f + i * 0.5f);
            s.Rig.Seconds(3f);                       // warm up: every path has run
            for (int i = 0; i < 6; i++) { var rng = new SimRng(3); s.Chem.Strike(El(db, "spark"), 8, FloorTopIndex, 8, 2, ref rng); }
            var r = new SimRng(5); var step = new SimStep(2, 1f / 60f, 9);
            s.Coupler.Step(step);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++) { s.Coupler.Report(Id(db, "steel"), Id(db, "stone"), new Vector3(4f, FloorSurface, 4f), Vector3.Up, 7f); s.Coupler.Step(step); s.Chem.Strike(El(db, "spark"), 8, FloorTopIndex, 8, 2, ref r); }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
