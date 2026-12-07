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
    /// <summary>P5b: one blast for every source, shielded by what is in the way.</summary>
    [Collection(VoxelPhysicsTestKit.CollectionName)]
    public class BlastCouplerTests
    {
        const string Json = @"{
          ""elements"":[{""id"":""fire""}],
          ""materials"":[
            {""id"":""stone"",""density"":2500,""friction"":0.6,""blastResistance"":20},
            {""id"":""wood"",""density"":600,""friction"":0.8,""blastResistance"":2},
            {""id"":""dirt"",""density"":1500,""friction"":0.7,""blastResistance"":1},
            {""id"":""cloth"",""density"":200,""friction"":0.6,""flammability"":0.5,""burnTicks"":100,""absorbency"":1}
          ],
          ""rules"":[{""id"":""fire-cloth"",""source"":""fire"",""target"":""cloth"",""effect"":""ignite"",""chance"":1}],
          ""blasts"":[{""id"":""frag"",""radius"":4,""power"":10,""impulse"":600,""upward"":0.4,""maxSpeed"":12,""minSpeed"":0.2,""knock"":7,""heat"":8,""waveSpeed"":20,
                       ""fireRadius"":2,""igniteChance"":1,""craterRadius"":3,""craterDepth"":2,""debris"":4}]
        }";

        static DefinitionDb Db(string json = Json) => DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(json)))).Value;
        static byte Id(DefinitionDb db, string m) { db.TryMaterial(m, out var d); return d.Id; }
        static BlastDef Frag(DefinitionDb db) { Assert.True(db.TryBlast("frag", out var b)); return b; }
        // The blast goes off just above the stone floor at voxel (8, 8), world (4, 4).
        static Vector3 Centre => new Vector3(4f, FloorSurface + 0.15f, 4f);

        sealed class Setup { public DefinitionDb Db; public VoxelWorld World; public Rig Rig; public ChemistrySim Chem; public BlastCoupler Blast; }

        static Setup Make(string floor = "stone")
        {
            var db = Db(); var w = Floor(material: Id(db, floor));
            var s = new Setup { Db = db, World = w, Rig = VoxelPhysicsTestKit.Make(w, db), Chem = new ChemistrySim(w, db) };
            s.Blast = new BlastCoupler(w, s.Rig.Physics, db, s.Chem);
            s.Rig.Clock.Add(s.Blast);
            return s;
        }

        static PhysicsBody Box(Setup s, float x, float mass) =>
            s.Rig.Physics.Create(BodySpec.Box(new Vector3(0.2f), new Vector3(x, FloorSurface + 0.2f, 4f)) with { Mass = mass });

        // A wall across the line from the blast towards +x, at voxel x = 10.
        static void Wall(Setup s, string material, int thickness)
        {
            for (int t = 0; t < thickness; t++) for (int y = 1; y <= 4; y++) for (int z = 4; z <= 12; z++)
                s.World.SetVoxel(10 + t, FloorTopIndex + y, z, true, 0, VoxelType.Ground, C, C, Id(s.Db, material));
        }

        [Fact]
        public void Mass_and_distance_decide_the_push_and_nothing_moves_beyond_the_radius()
        {
            var s = Make();
            var light = Box(s, 5.5f, 20f); var heavy = s.Rig.Physics.Create(BodySpec.Box(new Vector3(0.2f), new Vector3(2.5f, FloorSurface + 0.2f, 4f)) with { Mass = 200f });
            var farther = s.Rig.Physics.Create(BodySpec.Box(new Vector3(0.2f), new Vector3(4f, FloorSurface + 0.2f, 6.5f)) with { Mass = 20f });
            var outside = s.Rig.Physics.Create(BodySpec.Box(new Vector3(0.2f), new Vector3(4f, FloorSurface + 0.2f, 8.5f)) with { Mass = 20f });
            s.Rig.Seconds(2f);
            Assert.False(s.Rig.Physics.IsAwake(light));
            s.Blast.Detonate(Frag(s.Db), Centre);
            Assert.True(s.Rig.Physics.IsAwake(light));
            float l = s.Rig.Physics.GetVelocity(light).Length(), h = s.Rig.Physics.GetVelocity(heavy).Length(), f = s.Rig.Physics.GetVelocity(farther).Length();
            Assert.True(l > h * 3f, $"light {l} heavy {h}");
            Assert.True(l > f && f > 0.5f, $"near {l} far {f}");
            Assert.True(s.Rig.Physics.GetVelocity(light).X > 0f && s.Rig.Physics.GetVelocity(light).Y > 0f);
            Assert.True(s.Rig.Physics.GetVelocity(outside).Length() < 0.01f);
        }

        // The same weak blast for paper and a grenade side by side (area over weight decides).
        [Fact]
        public void Paper_reacts_more_than_a_grenade_and_still_stirs_where_the_grenade_no_longer_moves()
        {
            var s = Make();
            var def = Frag(Db(Json.Replace(@"""impulse"":600", @"""impulse"":250").Replace(@"""minSpeed"":0.2", @"""minSpeed"":0.3")));
            PhysicsBody Paper(Vector3 at) => s.Rig.Physics.Create(BodySpec.Sphere(0.07f, at) with { Mass = 0.004f, DragArea = 0.04f });
            PhysicsBody Grenade(Vector3 at) => s.Rig.Physics.Create(BodySpec.Sphere(0.07f, at) with { Mass = 0.45f });
            float y = FloorSurface + 0.07f;
            var nearPaper = Paper(new Vector3(5f, y, 4f)); var nearGrenade = Grenade(new Vector3(3f, y, 4f));
            var edgePaper = Paper(new Vector3(4f, y, 7.5f)); var edgeGrenade = Grenade(new Vector3(4f, y, 0.5f));
            s.Rig.Seconds(2f);
            s.Blast.Detonate(def, Centre);
            float Speed(PhysicsBody b) => s.Rig.Physics.GetVelocity(b).Length();
            Assert.True(Speed(nearPaper) > Speed(nearGrenade) * 1.5f, $"near paper {Speed(nearPaper)} grenade {Speed(nearGrenade)}");
            Assert.True(Speed(nearGrenade) > 1f);
            Assert.True(Speed(edgePaper) > 0.5f && Speed(edgePaper) < Speed(nearPaper), $"edge paper {Speed(edgePaper)}");
            Assert.True(Speed(edgeGrenade) < 0.01f);
            Assert.False(s.Rig.Physics.IsAwake(edgeGrenade));              // too weak to stir it: it is not even woken
        }

        [Fact]
        public void A_thick_stone_wall_shields_and_stands_while_a_thin_wooden_one_breaks_and_lets_some_through()
        {
            float Push(string material, int thickness, out bool standing)
            {
                var s = Make();
                if (thickness > 0) Wall(s, material, thickness);
                var box = Box(s, 6f, 20f);
                s.Blast.Detonate(Frag(s.Db), Centre);
                standing = thickness > 0 && s.World.GetVoxel(10, FloorTopIndex + 1, 8).Active;
                return s.Rig.Physics.GetVelocity(box).Length();
            }
            float open = Push(null, 0, out _), stone = Push("stone", 1, out bool stoneUp), wood = Push("wood", 1, out bool woodUp);
            Assert.True(stoneUp); Assert.Equal(0f, stone);
            Assert.False(woodUp);
            Assert.True(wood > 0.2f && wood < open, $"open {open} wood {wood}");
        }

        [Fact]
        public void Soft_ground_gets_a_bowl_with_steps_of_one_voxel_and_hard_ground_far_out_survives()
        {
            var s = Make("dirt");
            int removed = s.Blast.Detonate(Frag(s.Db), Centre);
            Assert.True(removed > 10);
            Assert.False(s.World.GetVoxel(8, FloorTopIndex, 8).Active);
            Assert.False(s.World.GetVoxel(8, FloorTopIndex - 1, 8).Active);
            Assert.True(s.World.GetVoxel(8, FloorTopIndex - 2, 8).Active);              // craterDepth 2
            Assert.True(s.World.GetVoxel(12, FloorTopIndex, 8).Active);                 // outside craterRadius 3
            var hard = Make("stone");
            hard.Blast.Detonate(Frag(hard.Db), Centre);
            Assert.True(hard.World.GetVoxel(8, FloorTopIndex, 8).Active);               // resistance 20 is above the blast's power
        }

        [Fact]
        public void Debris_bodies_are_thrown_from_what_was_destroyed_and_reported()
        {
            var s = Make("dirt");
            int thrown = 0; BlastEvent seen = default;
            s.Blast.DebrisThrown += (body, voxel) => { thrown++; Assert.True(s.Rig.Physics.IsAlive(body)); };
            s.Blast.Blasted += e => seen = e;
            int removed = s.Blast.Detonate(Frag(s.Db), Centre);
            Assert.Equal(4, thrown);
            Assert.Equal(4, s.Rig.Physics.BodyCount);
            Assert.Equal(removed, seen.Removed);
            Assert.Equal(4f, seen.Radius);
        }

        [Fact]
        public void Dry_flammable_bodies_near_it_catch_and_wet_or_distant_ones_do_not()
        {
            var s = Make();
            var dry = new ChemistryBody(new Vector3(5f, FloorSurface + 0.2f, 4f), 0.3f, Id(s.Db, "cloth"));
            var wet = new ChemistryBody(new Vector3(3f, FloorSurface + 0.2f, 4f), 0.3f, Id(s.Db, "cloth")) { Wet = 200 };
            var far = new ChemistryBody(new Vector3(4f, FloorSurface + 0.2f, 7f), 0.3f, Id(s.Db, "cloth"));
            s.Chem.AddBody(dry); s.Chem.AddBody(wet); s.Chem.AddBody(far);
            s.Blast.Detonate(Frag(s.Db), Centre);
            Assert.True(dry.IsBurning); Assert.False(wet.IsBurning); Assert.False(far.IsBurning);
        }

        [Fact]
        public void A_lighter_character_is_knocked_further_and_cover_protects()
        {
            var s = Make();
            var at = new Vector3(6f, FloorSurface + 0.8f, 4f);
            var adult = s.Blast.KnockOn(Frag(s.Db), Centre, at, 75f);
            var child = s.Blast.KnockOn(Frag(s.Db), Centre, at, 30f);
            Assert.True(adult.X > 1f && adult.Y == 0f && child.Length() > adult.Length() * 1.3f);
            Wall(s, "stone", 1);
            Assert.Equal(Vector3.Zero, s.Blast.KnockOn(Frag(s.Db), Centre, new Vector3(6f, FloorSurface + 0.3f, 4f), 75f));
        }

        [Fact]
        public void The_same_blast_gives_the_same_poses()
        {
            Vector3 Run()
            {
                var s = Make("dirt");
                var box = Box(s, 5.5f, 5f);
                s.Rig.Seconds(0.5f);
                s.Blast.Detonate(Frag(s.Db), Centre);
                s.Rig.Seconds(1.5f);
                return s.Rig.Physics.GetPosition(box);
            }
            Assert.Equal(Run(), Run());
        }

        [Fact]
        public void A_blast_that_breaks_nothing_allocates_nothing()
        {
            var s = Make("stone");
            for (int i = 0; i < 6; i++) Box(s, 4.8f + i * 0.5f, 10f);
            s.Rig.Seconds(1f);
            var def = Frag(s.Db);
            float heard = 0f; s.Blast.Reached += h => heard += h.Strength;
            s.Blast.Detonate(def, Centre); s.Rig.Seconds(1f);
            long before = GC.GetAllocatedBytesForCurrentThread();
            s.Blast.Detonate(def, Centre);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        [Fact]
        public void Everything_reached_is_told_what_reached_it_falling_off_with_distance_and_cover()
        {
            var s = Make();
            var def = Frag(s.Db);
            var near = Box(s, 5f, 20f);
            var far = s.Rig.Physics.Create(BodySpec.Box(new Vector3(0.2f), new Vector3(4f, FloorSurface + 0.2f, 7f)) with { Mass = 20f });
            var boulder = s.Rig.Physics.Create(BodySpec.Box(new Vector3(0.2f), new Vector3(2.5f, FloorSurface + 0.2f, 4f)) with { Mass = 5000f });
            var outside = s.Rig.Physics.Create(BodySpec.Box(new Vector3(0.2f), new Vector3(4f, FloorSurface + 0.2f, 8.5f)) with { Mass = 20f });
            var hits = new System.Collections.Generic.Dictionary<PhysicsBody, BlastHit>();
            s.Blast.Reached += h => hits.Add(h.Body, h);
            s.Rig.Seconds(1f);
            s.Blast.Detonate(def, Centre);

            Assert.Equal(3, hits.Count);
            Assert.False(hits.ContainsKey(outside));
            BlastHit n = hits[near], f = hits[far], b = hits[boulder];
            Assert.True(n.Direction.X > 0.9f && f.Direction.Z > 0.9f && b.Direction.X < -0.9f);
            Assert.InRange(n.Distance, 0.9f, 1.1f);
            Assert.Equal(1f, n.Exposure);
            Assert.True(n.Strength > f.Strength && n.Heat > f.Heat && f.Heat > 0f);
            Assert.True(n.Delay < f.Delay);
            Assert.InRange(n.Delay, n.Distance / 20f - 1e-4f, n.Distance / 20f + 1e-4f);
            Assert.True(n.Velocity.Length() > 0.5f);
            Assert.InRange(n.Impulse, n.Velocity.Length() * 20f * 0.99f, n.Velocity.Length() * 20f * 1.01f);
            Assert.Equal(Vector3.Zero, b.Velocity);                       // too heavy to stir, but the blast still reached it
            Assert.Equal(0f, b.Impulse);
            Assert.True(b.Strength > 0f && b.Pressure > 0f);
        }

        [Fact]
        public void Cover_weakens_the_report_and_full_cover_means_nothing_reached_it()
        {
            var s = Make();
            var at = new Vector3(6f, FloorSurface + 0.3f, 4f);
            var open = s.Blast.Reach(Frag(s.Db), Centre, at, 75f);
            Assert.False(open.IsNone);
            Assert.True(open.Body.IsNone);
            Assert.Equal(s.Blast.KnockOn(Frag(s.Db), Centre, at, 75f), open.Velocity);
            Wall(s, "wood", 1);
            var behind = s.Blast.Reach(Frag(s.Db), Centre, at, 75f);
            Assert.True(behind.Strength < open.Strength && behind.Heat < open.Heat && behind.Pressure < open.Pressure && behind.Exposure < 1f);
            Wall(s, "stone", 1);
            Assert.True(s.Blast.Reach(Frag(s.Db), Centre, at, 75f).IsNone);
        }

        [Fact]
        public void A_report_may_set_off_another_blast()
        {
            var s = Make();
            var def = Frag(s.Db);
            Box(s, 5f, 20f); var second = Box(s, 5.6f, 20f);
            int reports = 0; bool again = false;
            s.Blast.Reached += h =>
            {
                reports++;
                if (again) return;
                again = true;
                s.Rig.Physics.Remove(h.Body);                              // a barrel: it goes, and goes off
                s.Blast.Detonate(def, h.Position);
            };
            s.Rig.Seconds(1f);
            s.Blast.Detonate(def, Centre);
            Assert.Equal(3, reports);                                      // two from the first, one (the box left) from the second
            Assert.True(s.Rig.Physics.IsAlive(second));
        }

        [Theory]
        [InlineData(@"""radius"":4", @"""radius"":0", "DEF056")]
        [InlineData(@"""id"":""frag"",", "", "DEF057")]
        [InlineData(@"""blastResistance"":20", @"""blastResistance"":-1", "DEF058")]
        [InlineData(@"""minSpeed"":0.2", @"""minSpeed"":-1", "DEF056")]
        [InlineData(@"""waveSpeed"":20", @"""waveSpeed"":0", "DEF056")]
        public void Bad_blast_data_is_reported(string from, string to, string code)
        {
            var result = DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(Json.Replace(from, to)))));
            Assert.Contains(result.Diagnostics, d => d.ToString().Contains(code));
        }
    }
}
