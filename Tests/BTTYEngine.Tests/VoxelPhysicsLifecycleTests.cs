using System;
using System.Collections.Generic;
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
    public class VoxelPhysicsLifecycleTests
    {
        const string DefsJson = @"{
          ""elements"":[{""id"":""fire""}],
          ""materials"":[
            {""id"":""wood"",""density"":600,""friction"":0.8},
            {""id"":""stone"",""density"":2500,""friction"":0.6},
            {""id"":""straw"",""density"":150}
          ],
          ""rules"":[]}";

        static DefinitionDb Db() => DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(DefsJson)))).Value;
        static byte Id(DefinitionDb db, string m) { db.TryMaterial(m, out var d); return d.Id; }

        [Fact]
        public void Mass_is_density_times_volume_from_the_material()
        {
            var db = Db(); var r = Make(Floor(), db);
            byte wood = Id(db, "wood"), stone = Id(db, "stone");
            var crate = r.Physics.Create(BodySpec.Box(new Vector3(0.4f), new Vector3(4f, 4f, 4f)) with { Material = wood });
            var rock = r.Physics.Create(BodySpec.Sphere(0.25f, new Vector3(6f, 4f, 4f)) with { Material = stone });
            Assert.Equal(600f * 0.8f * 0.8f * 0.8f, r.Physics.GetMass(crate), 0.5f);
            Assert.Equal(2500f * 4f / 3f * MathF.PI * 0.25f * 0.25f * 0.25f, r.Physics.GetMass(rock), 0.5f);
            Assert.True(r.Physics.GetMass(crate) > 10f * 0.0f);
        }

        [Fact]
        public void Explicit_mass_and_density_override_the_material()
        {
            var db = Db(); var r = Make(Floor(), db);
            var a = r.Physics.Create(BodySpec.Box(new Vector3(0.5f), new Vector3(4f, 4f, 4f)) with { Material = Id(db, "wood"), Mass = 3f });
            var b = r.Physics.Create(BodySpec.Box(new Vector3(0.5f), new Vector3(6f, 4f, 4f)) with { Material = Id(db, "wood"), Density = 100f });
            Assert.Equal(3f, r.Physics.GetMass(a), 1e-3f);
            Assert.Equal(100f, r.Physics.GetMass(b), 0.1f);
        }

        [Fact]
        public void Without_data_density_and_friction_fall_back_to_the_configuration()
        {
            var r = Make(Floor(), null, new VoxelPhysicsConfig { DefaultDensity = 1000f });
            var b = r.Physics.Create(BodySpec.Box(new Vector3(0.5f), new Vector3(4f, 4f, 4f)));
            Assert.Equal(1000f, r.Physics.GetMass(b), 0.5f);
        }

        [Fact]
        public void A_removed_body_is_gone_and_its_handle_is_stale_even_when_the_slot_is_reused()
        {
            var r = Make(Floor());
            var a = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(4f, 4f, 4f)));
            r.Steps(5);
            r.Physics.Remove(a);
            Assert.False(r.Physics.IsAlive(a));
            Assert.Equal(0, r.Physics.BodyCount);
            var b = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(5f, 4f, 4f)));
            Assert.Equal(a.Id, b.Id);                 // the slot was reused
            Assert.NotEqual(a, b);                    // but the generation differs
            Assert.False(r.Physics.IsAlive(a));
            Assert.True(r.Physics.IsAlive(b));
            Assert.Throws<ArgumentException>(() => r.Physics.GetPosition(a));
            r.Physics.Remove(a);                      // removing a stale handle must not remove the new body
            Assert.True(r.Physics.IsAlive(b));
            r.Steps(5);
        }

        [Fact]
        public void Creating_and_removing_many_bodies_does_not_grow_what_the_simulation_holds()
        {
            var r = Make(Floor());
            void Cycle() { for (int i = 0; i < 100; i++) { var b = r.Physics.Create(i % 3 == 0 ? BodySpec.Box(new Vector3(0.2f), new Vector3(4f, 3f, 4f)) : BodySpec.Sphere(0.2f, new Vector3(4f, 3f, 4f))); r.Steps(1); r.Physics.Remove(b); } }
            Cycle(); Cycle();
            long before = r.Physics.ShapeCapacity;
            for (int k = 0; k < 5; k++) Cycle();
            Assert.Equal(before, r.Physics.ShapeCapacity);
            Assert.Equal(0, r.Physics.BodyCount);
        }

        [Fact]
        public void At_the_cap_the_oldest_expendable_body_is_recycled_and_reported_and_otherwise_creation_fails()
        {
            var r = Make(Floor(), null, new VoxelPhysicsConfig { MaxBodies = 3 });
            var removed = new List<BodyRemoval>();
            r.Physics.BodyRemoved += removed.Add;
            var keep = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(2f, 4f, 4f)));
            var old = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(3f, 4f, 4f)) with { Expendable = true, Owner = "old" });
            var newer = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(4f, 4f, 4f)) with { Expendable = true });
            var fourth = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(5f, 4f, 4f)));
            Assert.False(fourth.IsNone);
            Assert.False(r.Physics.IsAlive(old));
            Assert.True(r.Physics.IsAlive(keep)); Assert.True(r.Physics.IsAlive(newer));
            Assert.Single(removed);
            Assert.Equal(RemoveReason.Recycled, removed[0].Reason);
            Assert.Equal("old", removed[0].Owner);
            // Now only one expendable is left; use it up, then a request must fail.
            Assert.False(r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(6f, 4f, 4f))).IsNone);
            Assert.True(r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(7f, 4f, 4f))).IsNone);
            Assert.Equal(3, r.Physics.BodyCount);
        }

        [Fact]
        public void A_body_that_falls_out_of_the_world_is_removed_after_the_step_and_reported_to_its_owner()
        {
            var w = new VoxelWorld(1, 1, 1);
            var r = Make(w, null, new VoxelPhysicsConfig { WorldFloorY = -5f });
            var removed = new List<BodyRemoval>();
            r.Physics.BodyRemoved += removed.Add;
            var owner = new object();
            var b = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(2f, 0f, 2f)) with { Owner = owner });
            r.Seconds(2f);
            Assert.False(r.Physics.IsAlive(b));
            var e = Assert.Single(removed);
            Assert.Same(owner, e.Owner);
            Assert.Equal(RemoveReason.FellOutOfWorld, e.Reason);
            Assert.True(e.Position.Y < -5f);
        }

        [Fact]
        public void Disposing_removes_everything()
        {
            var r = Make(Floor());
            for (int i = 0; i < 10; i++) r.Physics.Create(BodySpec.Box(new Vector3(0.2f), new Vector3(3f + i * 0.5f, 3f, 4f)));
            r.Steps(10);
            r.Physics.Dispose();
            Assert.Throws<ObjectDisposedException>(() => r.Physics.Create(BodySpec.Sphere(0.2f, Vector3.One)));
        }

        [Fact]
        public void A_chemistry_body_follows_the_physics_pose()
        {
            var r = Make(Floor());
            var chem = new ChemistryBody(new Vector3(4f, 4f, 4f), 0.3f, 0);
            var b = r.Physics.Create(BodySpec.Box(new Vector3(0.3f), new Vector3(4f, 4f, 4f)) with { Chemistry = chem });
            r.Seconds(2f);
            Assert.Equal(r.Physics.GetPosition(b).Y, chem.Position.Y, 1e-4f);
            Assert.InRange(chem.Position.Y, FloorSurface + 0.3f - 0.02f, FloorSurface + 0.3f + 0.02f);
        }

        [Fact]
        public void Changing_the_material_changes_mass_and_friction()
        {
            var db = Db(); var r = Make(Floor(), db);
            var b = r.Physics.Create(BodySpec.Box(new Vector3(0.25f), new Vector3(4f, 4f, 4f)) with { Material = Id(db, "wood") });
            float wood = r.Physics.GetMass(b);
            r.Physics.SetMaterial(b, Id(db, "stone"));
            Assert.Equal(2500f * 0.125f, r.Physics.GetMass(b), 0.5f);
            Assert.True(r.Physics.GetMass(b) > wood * 3f);
            Assert.Equal(Id(db, "stone"), r.Physics.GetMaterial(b));
            r.Seconds(1f);   // still simulates
        }

        // ------------------------------------------------------------------------------------------------ the kinematic hero

        static PhysicsBody Hero(VoxelPhysicsTestKit.Rig r, Vector3 feet) =>
            r.Physics.Create(BodySpec.Capsule(0.35f, 0.5f, feet + new Vector3(0f, 0.85f, 0f)) with { Kinematic = true });

        [Fact]
        public void The_kinematic_hero_moves_exactly_as_told_is_not_pulled_by_gravity_and_ignores_the_terrain()
        {
            var r = Make(Floor());
            var h = Hero(r, new Vector3(4f, FloorSurface - 0.3f, 4f));     // standing partly inside the floor
            var start = r.Physics.GetPosition(h);
            for (int i = 0; i < 60; i++) { r.Physics.SetVelocity(h, new Vector3(1f, 0f, 0f)); r.Steps(1); }
            var p = r.Physics.GetPosition(h);
            Assert.Equal(start.X + 1f, p.X, 0.02f);
            Assert.Equal(start.Y, p.Y, 1e-3f);
            Assert.Equal(1, r.Physics.KinematicCount);
            Assert.Equal(0, r.Physics.BodyCount);
        }

        [Fact]
        public void The_hero_pushes_a_crate_and_is_not_pushed_back_and_the_push_is_reported_with_the_crates_mass()
        {
            var db = Db(); var r = Make(Floor(), db);
            var crate = r.Physics.Create(BodySpec.Box(new Vector3(0.4f), new Vector3(5f, FloorSurface + 0.4f + 0.01f, 4f)) with { Material = Id(db, "wood") });
            var h = Hero(r, new Vector3(3.5f, FloorSurface, 4f));
            float heroStart = r.Physics.GetPosition(h).X, crateStart = r.Physics.GetPosition(crate).X;
            bool reported = false; float pressing = 0f, mass = 0f; Vector3 normal = Vector3.Zero;
            for (int i = 0; i < 90; i++)
            {
                r.Physics.SetVelocity(h, new Vector3(1f, 0f, 0f));
                r.Steps(1);
                foreach (var pc in r.Physics.PushContacts)
                    if (pc.Pusher == h && pc.Body == crate) { reported = true; pressing = pc.Pressing; mass = pc.Mass; normal = pc.Normal; }
            }
            Assert.Equal(heroStart + 1.5f, r.Physics.GetPosition(h).X, 0.03f);          // never slowed or pushed back
            Assert.True(r.Physics.GetPosition(crate).X > crateStart + 0.5f);              // the crate went ahead of him
            Assert.True(reported);
            Assert.InRange(pressing, 0.8f, 1.2f);
            Assert.Equal(600f * 0.512f, mass, 1f);
            Assert.True(normal.X > 0.9f);                                                  // from the hero towards the crate
        }

        [Fact]
        public void The_hero_wakes_and_pushes_a_sleeping_crate()
        {
            var r = Make(Floor());
            var crate = r.Physics.Create(BodySpec.Box(new Vector3(0.3f), new Vector3(5f, FloorSurface + 0.3f + 0.01f, 4f)));
            r.Seconds(3f);
            Assert.False(r.Physics.IsAwake(crate));
            float x0 = r.Physics.GetPosition(crate).X;
            var h = Hero(r, new Vector3(3.8f, FloorSurface, 4f));
            for (int i = 0; i < 60; i++) { r.Physics.SetVelocity(h, new Vector3(1f, 0f, 0f)); r.Steps(1); }
            Assert.True(r.Physics.GetPosition(crate).X > x0 + 0.3f);
        }

        [Fact]
        public void A_push_with_nothing_touching_reports_nothing()
        {
            var r = Make(Floor());
            var h = Hero(r, new Vector3(3.5f, FloorSurface, 4f));
            r.Physics.SetVelocity(h, new Vector3(1f, 0f, 0f));
            r.Steps(10);
            Assert.Equal(0, r.Physics.PushContacts.Length);
        }

        [Theory]
        [InlineData(10f, 100f, 1.0f)]       // light: full speed
        [InlineData(20f, 100f, 1.0f)]       // exactly 20 percent of his strength: still full speed
        [InlineData(60f, 100f, 0.6f)]       // between: falls linearly from 1 to 0.2
        [InlineData(100f, 100f, 0.2f)]      // at his strength: 20 percent of walk speed
        [InlineData(101f, 100f, 0.0f)]      // beyond: blocked
        public void Push_resistance_follows_the_first_guess_curve(float mass, float strength, float expected)
        {
            Assert.Equal(expected, PushResistance.SpeedScale(mass, strength), 0.001f);
        }

        [Fact]
        public void A_body_above_the_maximum_pushable_mass_blocks_the_hero_whatever_his_strength()
        {
            Assert.Equal(0f, PushResistance.SpeedScale(50f, 1000f, 40f), 1e-6f);
            Assert.True(PushResistance.SpeedScale(30f, 1000f, 40f) > 0.9f);
        }
    }
}
