using System;
using System.IO;
using System.Text;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Physics;
using Microsoft.Xna.Framework;
using Xunit;
using static BTTYEngine.Tests.VoxelPhysicsTestKit;

namespace BTTYEngine.Tests
{
    [Collection(VoxelPhysicsTestKit.CollectionName)]
    public class VoxelPhysicsFrictionTests
    {
        const string DefsJson = @"{
          ""elements"":[{""id"":""water"",""tags"":[""wet""]},{""id"":""soap"",""tags"":[""liquid"",""slippery""]}],
          ""materials"":[
            {""id"":""stone"",""density"":2500,""friction"":0.6,""slipWet"":0.5},
            {""id"":""wood"",""density"":600,""friction"":0.8,""slipWet"":0.5},
            {""id"":""ice"",""density"":900,""friction"":0.05}
          ],
          ""rules"":[
            {""id"":""water-stone"",""source"":""water"",""target"":""stone"",""effect"":""wet""},
            {""id"":""soap-stone"",""source"":""soap"",""target"":""stone"",""effect"":""slick"",""factor"":0.4}
          ]}";

        static DefinitionDb Db() => DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(DefsJson)))).Value;
        static byte Id(DefinitionDb db, string m) { db.TryMaterial(m, out var d); return d.Id; }

        sealed class Scene
        {
            public DefinitionDb Db = FrictionDb(); public VoxelWorld World; public ChemistrySim Chem; public Rig R; public byte Stone, Wood;
            static DefinitionDb FrictionDb() => VoxelPhysicsFrictionTests.Db();
            public Scene()
            {
                Stone = Id(Db, "stone"); Wood = Id(Db, "wood");
                World = Floor(material: Stone);
                Chem = new ChemistrySim(World, Db);
                R = Make(World, Db);
                R.Physics.GripProbe = new ChemistryGripProbe(World, Db, Chem);
            }
            /// <summary>Coats the floor top cells in a band of voxels along x (all z).</summary>
            public void Coat(string element, int x0, int x1)
            {
                for (int x = x0; x <= x1; x++) for (int z = 0; z < World.Z_SIZE; z++) Chem.Apply(element, x, FloorTopIndex, z);
            }
            /// <summary>Slides a wooden crate at 3 u/s from x = 2 along the floor for the given time; returns how far it got.</summary>
            public float SlideDistance(float seconds = 3f, bool wetBody = false)
            {
                var chem = wetBody ? new ChemistryBody(Vector3.Zero, 0.3f, Wood) { WetManaged = true, Wet = 255 } : null;
                var b = R.Physics.Create(BodySpec.Box(new Vector3(0.3f), new Vector3(2f, FloorSurface + 0.3f + 0.005f, 4f)) with { Material = Wood, Velocity = new Vector3(3f, 0f, 0f), Chemistry = chem });
                R.Seconds(seconds);
                return R.Physics.GetPosition(b).X - 2f;
            }
        }

        [Fact]
        public void A_crate_slides_farther_on_a_soaped_floor_than_on_a_dry_one()
        {
            var dry = new Scene().SlideDistance();
            var soapy = new Scene(); soapy.Coat("soap", 0, 31);
            float onSoap = soapy.SlideDistance();
            Assert.InRange(dry, 0.3f, 1.2f);                  // friction stops it
            Assert.True(onSoap > dry * 1.3f, $"dry {dry}, soap {onSoap}");
        }

        [Fact]
        public void A_wet_floor_is_slipperier_than_a_dry_one_but_less_than_soap()
        {
            var dry = new Scene().SlideDistance();
            var wet = new Scene(); wet.Coat("water", 0, 31);
            var soap = new Scene(); soap.Coat("soap", 0, 31);
            float d = dry, w = wet.SlideDistance(), s = soap.SlideDistance();
            Assert.True(w > d * 1.05f, $"dry {d}, wet {w}");
            Assert.True(s > w, $"wet {w}, soap {s}");
        }

        [Fact]
        public void Only_the_coated_stretch_is_slippery()
        {
            var s = new Scene(); s.Coat("soap", 14, 31);      // soap from x = 7 on; the crate starts at 2 and has dry floor first
            var dry = new Scene().SlideDistance(1f);
            Assert.InRange(s.SlideDistance(1f), dry - 0.05f, dry + 0.05f);   // within one second it is still on the dry part
        }

        [Fact]
        public void A_wet_body_slides_farther_than_a_dry_one_on_the_same_floor()
        {
            var dry = new Scene().SlideDistance();
            var wet = new Scene().SlideDistance(wetBody: true);
            Assert.True(wet > dry * 1.1f, $"dry {dry}, wet body {wet}");
        }

        [Fact]
        public void A_slippery_material_slides_farther_than_a_grippy_one()
        {
            float Dist(byte mat)
            {
                var sc = new Scene();
                var b = sc.R.Physics.Create(BodySpec.Box(new Vector3(0.3f), new Vector3(2f, FloorSurface + 0.3f + 0.005f, 4f)) with { Material = mat, Velocity = new Vector3(3f, 0f, 0f) });
                sc.R.Seconds(2f);
                return sc.R.Physics.GetPosition(b).X - 2f;
            }
            var db = Db();
            Assert.True(Dist(Id(db, "ice")) > Dist(Id(db, "wood")) * 1.5f);
        }

        [Fact]
        public void Without_a_grip_probe_the_terrain_material_still_sets_the_friction()
        {
            var db = Db(); var w = Floor(material: Id(db, "stone"));
            var r = Make(w, db);       // no probe
            var b = r.Physics.Create(BodySpec.Box(new Vector3(0.3f), new Vector3(2f, FloorSurface + 0.305f, 4f)) with { Material = Id(db, "wood"), Velocity = new Vector3(3f, 0f, 0f) });
            r.Seconds(3f);
            float x = r.Physics.GetPosition(b).X - 2f;
            // sqrt(0.8 * 0.6) = 0.69 -> v^2 / (2 mu g) = 0.66 m.
            Assert.InRange(x, 0.5f, 0.85f);
        }

        [Fact]
        public void Probing_the_grip_every_step_allocates_nothing()
        {
            Scene Build()
            {
                var sc = new Scene(); sc.Coat("soap", 0, 31);
                for (int i = 0; i < 30; i++)
                    sc.R.Physics.Create(BodySpec.Box(new Vector3(0.2f), new Vector3(2f + 0.3f * (i % 10), FloorSurface + 0.205f, 3f + 0.6f * (i / 10))) with { Material = sc.Wood, Velocity = new Vector3(0.5f, 0f, 0.2f) });
                return sc;
            }
            var warm = Build(); warm.R.Seconds(5f); warm.R.Physics.Dispose();
            var s = Build();
            s.R.Seconds(0.5f);
            long builds = s.R.Physics.TerrainBuilds;
            long before = GC.GetAllocatedBytesForCurrentThread();
            s.R.Steps(300);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(builds == s.R.Physics.TerrainBuilds);
            Assert.True(bytes < 512, $"allocated {bytes} bytes over 300 steps");
        }

        // BEPU limits friction by one contact's normal impulse, so the adapter scales by the contact count. These pin the absolute value: a
        // coefficient of 0.6 holds a box on a slope up to atan(0.6) = 31 degrees and lets it go beyond, wherever it sits on the floor.
        [Theory]
        [InlineData(2.0f, 27f, true)]       // on a plain stretch of floor, below the angle: holds
        [InlineData(2.0f, 35f, false)]      // above: slides
        [InlineData(7.75f, 27f, true)]      // straddling the chunk seam (two merged boxes in contact at once): holds
        [InlineData(7.75f, 35f, false)]
        public void A_box_holds_on_a_slope_exactly_up_to_the_friction_angle(float x, float degrees, bool holds)
        {
            float th = degrees * MathF.PI / 180f;
            var cfg = new VoxelPhysicsConfig { DefaultFriction = 0.6f, Gravity = new Vector3(-9.81f * MathF.Sin(th) * 1f, -9.81f * MathF.Cos(th), 0f) };
            var r = Make(Floor(), null, cfg);
            var b = r.Physics.Create(BodySpec.Box(new Vector3(0.3f), new Vector3(x, FloorSurface + 0.3f + 0.0005f, 4f)) with { Continuous = false });
            r.Seconds(3f);
            float moved = MathF.Abs(r.Physics.GetPosition(b).X - x);
            if (holds) Assert.True(moved < 0.05f, $"slid {moved} at {degrees} degrees");
            else Assert.True(moved > 1f, $"only moved {moved} at {degrees} degrees");
        }

        [Fact]
        public void A_sliding_box_stops_in_the_distance_the_coefficient_predicts()
        {
            var r = Make(Floor(), null, new VoxelPhysicsConfig { DefaultFriction = 0.5f });
            var box = r.Physics.Create(BodySpec.Box(new Vector3(0.25f), new Vector3(2f, FloorSurface + 0.255f, 3f)) with { Velocity = new Vector3(3f, 0f, 0f) });
            r.Seconds(3f);
            float d = r.Physics.GetPosition(box).X - 2f;
            // v^2 / (2 mu g) = 9 / (2 * 0.5 * 9.81) = 0.92 m
            Assert.InRange(d, 0.8f, 1.05f);
        }
    }
}
