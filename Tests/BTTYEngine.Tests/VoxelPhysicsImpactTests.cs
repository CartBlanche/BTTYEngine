using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BTTYEngine.Defs;
using BTTYEngine.Physics;
using Microsoft.Xna.Framework;
using Xunit;
using static BTTYEngine.Tests.VoxelPhysicsTestKit;

namespace BTTYEngine.Tests
{
    [Collection(VoxelPhysicsTestKit.CollectionName)]
    public class VoxelPhysicsImpactTests
    {
        const string DefsJson = @"{
          ""elements"":[{""id"":""fire""}],
          ""materials"":[
            {""id"":""stone"",""density"":2500,""friction"":0.6},
            {""id"":""wood"",""density"":600,""friction"":0.8},
            {""id"":""metal"",""density"":7800,""friction"":0.4}
          ],
          ""rules"":[]}";
        static DefinitionDb Db() => DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(DefsJson)))).Value;
        static byte Id(DefinitionDb db, string m) { db.TryMaterial(m, out var d); return d.Id; }

        /// <summary>Runs the given steps and returns every impact reported, one step at a time.</summary>
        static List<(int step, ImpactEvent e)> Collect(Rig r, int steps)
        {
            var list = new List<(int, ImpactEvent)>();
            for (int i = 0; i < steps; i++) { r.Steps(1); foreach (var e in r.Physics.Impacts) list.Add((i, e)); }
            return list;
        }

        [Fact]
        public void A_crate_resting_on_the_floor_emits_nothing()
        {
            var r = Make(Floor());
            r.Physics.Create(BodySpec.Box(new Vector3(0.4f), new Vector3(4f, FloorSurface + 0.4f + 0.002f, 4f)));
            r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(6f, FloorSurface + 0.2f + 0.002f, 4f)));
            var events = Collect(r, 600);
            Assert.Empty(events);
        }

        [Fact]
        public void A_dropped_crate_emits_one_impact_with_the_right_speed_point_normal_and_materials()
        {
            var db = Db(); var w = Floor(material: Id(db, "stone")); var r = Make(w, db);
            float h = 2f;       // drop height above the floor surface
            var crate = r.Physics.Create(BodySpec.Box(new Vector3(0.3f), new Vector3(4f, FloorSurface + 0.3f + h, 4f)) with { Material = Id(db, "wood") });
            var events = Collect(r, 240);
            var hit = Assert.Single(events).e;
            Assert.Equal(crate, hit.A);
            Assert.True(hit.B.IsNone);
            float expected = MathF.Sqrt(2f * 9.81f * h);
            Assert.InRange(hit.ApproachSpeed, expected * 0.9f, expected * 1.05f);
            Assert.True(hit.Normal.Y > 0.95f, $"normal {hit.Normal}");                  // away from the floor, into the crate
            Assert.InRange(hit.Point.Y, FloorSurface - 0.05f, FloorSurface + 0.1f);
            Assert.InRange(hit.Point.X, 4f - 0.4f, 4f + 0.4f);
            Assert.Equal(Id(db, "wood"), hit.MaterialA);
            Assert.Equal(Id(db, "stone"), hit.MaterialB);       // the terrain material under the contact
        }

        [Fact]
        public void A_gentle_landing_below_the_threshold_emits_nothing()
        {
            var r = Make(Floor());
            r.Physics.Create(BodySpec.Box(new Vector3(0.3f), new Vector3(4f, FloorSurface + 0.3f + 0.05f, 4f)));     // v = 1.0 m/s at touchdown
            Assert.Empty(Collect(r, 120));
        }

        [Fact]
        public void The_threshold_is_data()
        {
            var r = Make(Floor(), null, new VoxelPhysicsConfig { MinImpactSpeed = 0.5f });
            r.Physics.Create(BodySpec.Box(new Vector3(0.3f), new Vector3(4f, FloorSurface + 0.3f + 0.05f, 4f)));
            Assert.Single(Collect(r, 120));
        }

        [Fact]
        public void A_body_dropped_on_another_reports_both_and_the_closing_speed()
        {
            var db = Db(); var r = Make(Floor(), db);
            var crate = r.Physics.Create(BodySpec.Box(new Vector3(0.4f), new Vector3(4f, FloorSurface + 0.4f + 0.002f, 4f)) with { Material = Id(db, "wood") });
            r.Seconds(1.5f);
            var ball = r.Physics.Create(BodySpec.Sphere(0.15f, new Vector3(4f, FloorSurface + 0.8f + 0.15f + 1.5f, 4f)) with { Material = Id(db, "metal") });
            var events = Collect(r, 180);
            Assert.Single(events, e => !e.e.B.IsNone);
            var hit = events.Find(e => !e.e.B.IsNone).e;
            Assert.True((hit.A == crate && hit.B == ball) || (hit.A == ball && hit.B == crate));
            float expected = MathF.Sqrt(2f * 9.81f * 1.5f);
            Assert.InRange(hit.ApproachSpeed, expected * 0.9f, expected * 1.05f);
            Assert.True(MathF.Abs(hit.Normal.Y) > 0.95f);
            Assert.Contains(Id(db, "metal"), new[] { hit.MaterialA, hit.MaterialB });
            Assert.Contains(Id(db, "wood"), new[] { hit.MaterialA, hit.MaterialB });
        }

        [Fact]
        public void A_body_thrown_at_a_wall_reports_the_wall_hit_once_not_every_step()
        {
            var w = Floor(); Block(w, 20, FloorTopIndex + 1, 0, 20, FloorTopIndex + 8, 31);
            var r = Make(w);
            r.Physics.Create(BodySpec.Box(new Vector3(0.25f), new Vector3(7f, FloorSurface + 0.25f + 0.002f, 6f)) with { Velocity = new Vector3(12f, 0f, 0f) });
            var events = Collect(r, 120);
            var wall = events.FindAll(e => MathF.Abs(e.e.Normal.X) > 0.9f);
            Assert.Single(wall);
            Assert.InRange(wall[0].e.ApproachSpeed, 8f, 12.5f);
            Assert.True(wall[0].e.Normal.X < -0.9f);            // away from the wall (the wall is east of the crate)
        }

        [Fact]
        public void A_second_hard_hit_after_the_cooldown_is_reported_again()
        {
            var r = Make(Floor());
            var b = r.Physics.Create(BodySpec.Box(new Vector3(0.3f), new Vector3(4f, FloorSurface + 0.3f + 1f, 4f)));
            var first = Collect(r, 120);
            Assert.Single(first);
            r.Physics.SetVelocity(b, new Vector3(0f, -6f, 0f));
            r.Physics.SetPose(b, new Vector3(4f, FloorSurface + 0.3f + 1.2f, 4f), Quaternion.Identity);
            var second = Collect(r, 120);
            Assert.Single(second);
        }

        [Fact]
        public void Events_are_replayable()
        {
            string Run()
            {
                var w = Floor(); var r = Make(w); var sb = new StringBuilder();
                for (int i = 0; i < 20; i++)
                    r.Physics.Create(BodySpec.Box(new Vector3(0.2f), new Vector3(3f + 0.3f * i, 2.5f + 0.4f * i, 4f + 0.1f * i)));
                for (int i = 0; i < 300; i++) { r.Steps(1); foreach (var e in r.Physics.Impacts) sb.Append($"{i}:{e.A.Id}:{e.B.Id}:{e.ApproachSpeed:0.0000};"); }
                return sb.ToString();
            }
            var a = Run();
            Assert.NotEmpty(a);
            Assert.Equal(a, Run());
        }

        [Fact]
        public void A_full_event_buffer_drops_the_rest_and_counts_them()
        {
            var r = Make(Floor(), null, new VoxelPhysicsConfig { EventBufferCapacity = 3 });
            for (int i = 0; i < 10; i++)
                r.Physics.Create(BodySpec.Sphere(0.15f, new Vector3(2f + 0.6f * i, FloorSurface + 0.15f + 3f, 4f)));
            var events = Collect(r, 120);
            Assert.Equal(3, events.Count);
            Assert.Equal(7, r.Physics.DroppedImpacts);
        }

        [Fact]
        public void Gathering_and_reading_impacts_allocates_nothing()
        {
            var ids = new PhysicsBody[40];
            Rig Scene()
            {
                var r = Make(Floor());
                for (int i = 0; i < 40; i++) ids[i] = r.Physics.Create(i % 2 == 0 ? BodySpec.Box(new Vector3(0.2f), new Vector3(2f + 0.35f * (i % 10), 3f + 0.5f * (i / 10), 3f + 0.6f * (i / 10))) : BodySpec.Sphere(0.15f, new Vector3(2.1f + 0.35f * (i % 10), 3f + 0.5f * (i / 10), 3.1f + 0.6f * (i / 10))));
                return r;
            }
            void Throw(Rig r) { for (int i = 0; i < ids.Length; i++) r.Physics.SetVelocity(ids[i], new Vector3(0.4f, 5f, 0.2f)); }
            int count = 0;
            void Run(Rig r, int steps) { for (int i = 0; i < steps; i++) { r.Steps(1); foreach (var e in r.Physics.Impacts) count += e.ApproachSpeed > 0 ? 1 : 0; } }
            var warm = Scene(); warm.Seconds(5f); Throw(warm); Run(warm, 400); warm.Physics.Dispose();
            var s = Scene(); s.Seconds(5f); Throw(s); Run(s, 400); Throw(s); Run(s, 13);
            long builds = s.Physics.TerrainBuilds, before = GC.GetAllocatedBytesForCurrentThread();
            int seen = count;
            Run(s, 300);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(count > seen, "the test must see impacts to mean anything");
            Assert.Equal(builds, s.Physics.TerrainBuilds);
            Assert.True(bytes < 512, $"allocated {bytes} bytes over 300 steps with impacts");
        }

        [Fact]
        public void A_body_with_restitution_bounces_back_up_by_the_fraction_and_one_without_stays_down()
        {
            var r = Make(Floor());
            var ball = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(4f, FloorSurface + 0.2f + 2f, 4f)) with { Restitution = 0.5f });
            var dead = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(6f, FloorSurface + 0.2f + 2f, 4f)));
            float bestUp = 0f, deadUp = 0f; bool landed = false;
            for (int i = 0; i < 90; i++)
            {
                r.Steps(1);
                var v = r.Physics.GetVelocity(ball).Y; if (landed) bestUp = Math.Max(bestUp, v); else landed = r.Physics.Impacts.Length > 0;
                deadUp = Math.Max(deadUp, r.Physics.GetVelocity(dead).Y);
            }
            float approach = MathF.Sqrt(2f * 9.81f * 2f);
            Assert.InRange(bestUp, 0.45f * approach, 0.55f * approach);
            Assert.True(deadUp < 0.5f, $"dead ball rose at {deadUp}");
        }

        [Theory]
        [InlineData(BounceMode.Impulse)]
        [InlineData(BounceMode.Spring)]
        public void Both_bounce_modes_give_back_roughly_the_wanted_height(BounceMode mode)
        {
            var r = Make(Floor()); r.Physics.Bounce = mode;
            var ball = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(4f, FloorSurface + 0.2f + 2f, 4f)) with { Restitution = 0.5f });
            float apex = 0f; bool landed = false; float lastY = r.Physics.GetPosition(ball).Y;
            for (int i = 0; i < 120; i++)
            {
                r.Steps(1); float y = r.Physics.GetPosition(ball).Y; float vy = r.Physics.GetVelocity(ball).Y;
                if (!landed && vy > 0.5f) landed = true;
                if (landed) apex = Math.Max(apex, y - (FloorSurface + 0.2f));
            }
            Console.WriteLine($"BOUNCE {mode} apex {apex:0.000} (ideal {2f * 0.25f:0.000})");
            Assert.InRange(apex, 0.3f, 0.6f);
        }

        [Fact]
        public void A_bouncy_ball_rebounds_off_a_crate_in_both_modes()
        {
            float Rebound(BounceMode mode)
            {
                var r = Make(Floor()); r.Physics.Bounce = mode;
                r.Physics.Create(BodySpec.Box(new Vector3(0.5f), new Vector3(4f, FloorSurface + 0.5f + 0.002f, 4f)) with { Mass = 300f });
                var ball = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(4f, FloorSurface + 1f + 0.2f + 1.5f, 4f)) with { Restitution = 0.6f, Mass = 0.5f });
                float up = 0f;
                for (int i = 0; i < 60; i++) { r.Steps(1); up = Math.Max(up, r.Physics.GetVelocity(ball).Y); }
                return up;
            }
            float spring = Rebound(BounceMode.Spring), impulse = Rebound(BounceMode.Impulse);
            Assert.True(spring > 1.5f, $"spring rebound {spring}");
            Assert.True(impulse > 1.5f, $"impulse rebound {impulse}");
        }

        [Theory]
        [InlineData(1f)]
        [InlineData(0.5f)]
        public void Two_bodies_meeting_head_on_part_at_e_times_the_closing_speed_and_keep_their_momentum(float e)
        {
            var r = Make(Floor(), null, new VoxelPhysicsConfig { Gravity = Vector3.Zero });
            var heavy = r.Physics.Create(BodySpec.Sphere(0.25f, new Vector3(3f, 6f, 4f)) with { Mass = 3f, Restitution = e, Velocity = new Vector3(3f, 0f, 0f) });
            var light = r.Physics.Create(BodySpec.Sphere(0.25f, new Vector3(5f, 6f, 4f)) with { Mass = 1f, Restitution = 0f, Velocity = new Vector3(-3f, 0f, 0f) });
            r.Steps(40);
            float vh = r.Physics.GetVelocity(heavy).X, vl = r.Physics.GetVelocity(light).X;
            Assert.InRange(3f * vh + vl, 6f - 0.05f, 6f + 0.05f);           // momentum before: 3*3 - 1*3
            Assert.InRange(vl - vh, e * 6f * 0.93f, e * 6f * 1.05f);
        }

        const string BouncyDefs = @"{
          ""elements"":[{""id"":""fire""}],
          ""materials"":[
            {""id"":""clay"",""density"":2000,""friction"":0.6},
            {""id"":""rubber"",""density"":1100,""friction"":0.9,""restitution"":0.8}
          ],
          ""rules"":[]}";

        [Theory]
        [InlineData("clay", "clay", false)]
        [InlineData("rubber", "clay", true)]
        [InlineData("clay", "rubber", true)]
        public void Bounce_comes_from_the_materials_of_the_body_or_the_floor(string ballMaterial, string floorMaterial, bool bounces)
        {
            var db = DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(BouncyDefs)))).Value;
            var r = Make(Floor(material: Id(db, floorMaterial)), db);
            var ball = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(4f, FloorSurface + 1.7f, 4f)) with { Material = Id(db, ballMaterial) });
            float up = 0f;
            for (int i = 0; i < 60; i++) { r.Steps(1); up = Math.Max(up, r.Physics.GetVelocity(ball).Y); }
            if (bounces) Assert.True(up > 3.5f, $"rebound {up}"); else Assert.True(up < 0.5f, $"rebound {up}");
        }

        [Fact]
        public void A_stack_of_slightly_bouncy_crates_comes_to_rest()
        {
            var r = Make(Floor());
            var crates = new PhysicsBody[4];
            for (int i = 0; i < 4; i++)
                crates[i] = r.Physics.Create(BodySpec.Box(new Vector3(0.4f), new Vector3(4f, FloorSurface + 0.4f + i * 0.9f, 4f)) with { Restitution = 0.25f });
            r.Seconds(8f);
            for (int i = 0; i < 4; i++)
            {
                Assert.False(r.Physics.IsAwake(crates[i]), $"crate {i} still awake");
                Assert.InRange(r.Physics.GetPosition(crates[i]).Y, FloorSurface + 0.35f + i * 0.8f - 0.05f, FloorSurface + 0.45f + i * 0.8f + 0.05f);
            }
        }

        const string RollingDefs = @"{
          ""elements"":[{""id"":""fire""}],
          ""materials"":[
            {""id"":""ice"",""density"":900,""friction"":0.9},
            {""id"":""turf"",""density"":300,""friction"":0.9,""rollingResistance"":0.2}
          ],
          ""rules"":[]}";

        [Theory]
        [InlineData("ice", 2.6f, 3.1f)]          // no rolling resistance: still rolling at nearly the rolling speed
        [InlineData("turf", 0f, 0.05f)]          // 0.2 g: stopped well within two seconds
        public void A_rolling_ball_is_slowed_by_the_ground_material(string floor, float min, float max)
        {
            var db = DefinitionDb.Load(("t", new MemoryStream(Encoding.UTF8.GetBytes(RollingDefs)))).Value;
            var r = Make(Floor(4, 2, 2, Id(db, floor)), db);
            var ball = r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(2f, FloorSurface + 0.2f, 4f)) with { Mass = 0.5f, Friction = 0.9f, Velocity = new Vector3(3f, 0f, 0f), AngularVelocity = new Vector3(0f, 0f, -15f) });
            r.Seconds(2f);
            Assert.InRange(r.Physics.GetVelocity(ball).X, min, max);
        }

        [Fact]
        public void A_walking_character_pushes_a_bouncy_box_without_kicking_it_away()
        {
            var r = Make(Floor(4, 2, 2), null, new VoxelPhysicsConfig { WorldFloorY = -20f });
            var hero = r.Physics.Create(BodySpec.Capsule(0.35f, 1.1f, new Vector3(2f, FloorSurface + 1.45f, 4f)) with { Kinematic = true });
            var box = r.Physics.Create(BodySpec.Box(new Vector3(0.3f), new Vector3(3f, FloorSurface + 0.3f + 0.002f, 4f)) with { Mass = 25f, Restitution = 0.35f });
            r.Physics.SetVelocity(hero, new Vector3(2.4f, 0f, 0f));
            float fastest = 0f;
            for (int i = 0; i < 60; i++) { r.Steps(1); fastest = Math.Max(fastest, r.Physics.GetVelocity(box).X); }
            Assert.InRange(fastest, 2.0f, 2.7f);           // carried along at his pace, not launched
        }
    }
}
