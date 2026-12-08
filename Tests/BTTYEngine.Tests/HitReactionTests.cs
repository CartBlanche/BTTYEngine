using System;
using System.IO;
using System.Text;
using BTTYEngine.Characters;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;
using BTTYEngine.Physics;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    /// <summary>A blow on a standing character: where it landed, what the strike's data does there, and the stumble and daze that follow.</summary>
    public class HitReactionTests
    {
        const string Strikes = "{ \"strikes\": [ { \"id\": \"bottle\", \"minMomentum\": 2.5, \"head\": { \"knock\": 3.2, \"stun\": 2.5 }, \"torso\": { \"knock\": 1.2 } } ] }";

        static LoadResult<DefinitionDb> Load(string json) => DefinitionDb.Load(("test", new MemoryStream(Encoding.UTF8.GetBytes(json))));

        static StrikeDef Bottle()
        {
            Assert.True(Load(Strikes).Value.TryStrike("bottle", out var strike));
            return strike;
        }

        [Theory]
        [InlineData("{ \"strikes\": [ { \"id\": \"a\" }, { \"id\": \"a\" } ] }", "DEF060")]
        [InlineData("{ \"strikes\": [ { \"id\": \"a\", \"head\": { \"knock\": -1 } } ] }", "DEF061")]
        public void Bad_strikes_are_refused(string json, string code)
        {
            var loaded = Load(json);
            Assert.Null(loaded.Value);
            Assert.Contains(loaded.Diagnostics, d => d.ToString().Contains(code));
        }

        [Fact]
        public void The_head_gets_more_than_the_body_and_a_leg_with_no_data_nothing()
        {
            var strike = Bottle();
            Assert.True(HitResponse.Resolve(strike, BodyRegion.Head, 10f, new Vector3(0f, -3f, 5f), 75f, out var head, out var headStun));
            Assert.True(HitResponse.Resolve(strike, BodyRegion.Torso, 10f, Vector3.UnitZ, 75f, out var body, out var bodyStun));
            Assert.Equal(3.2f, head.Z, 3); Assert.Equal(0f, head.Y);
            Assert.Equal(2.5f, headStun); Assert.Equal(0f, bodyStun);
            Assert.True(head.Length() > body.Length());
            Assert.False(HitResponse.Resolve(strike, BodyRegion.Leg, 10f, Vector3.UnitZ, 75f, out _, out _));
        }

        [Fact]
        public void A_weak_hit_does_nothing_and_a_light_character_is_knocked_faster_as_by_a_blast()
        {
            var strike = Bottle();
            Assert.False(HitResponse.Resolve(strike, BodyRegion.Head, 2f, Vector3.UnitZ, 75f, out _, out _));
            HitResponse.Resolve(strike, BodyRegion.Head, 10f, Vector3.UnitZ, 40f, out var light, out _);
            Assert.Equal(3.2f * BlastCoupler.KnockScale(40f), light.Length(), 3);
        }

        [Fact]
        public void A_stun_outlasts_the_stumble_and_then_ends()
        {
            var react = new HitReaction();
            react.Hit(new Vector3(0f, 0f, 3.2f), 2.5f);
            Assert.Equal(BTTYEngine.Animation.StumbleKind.Hard, react.Stumble.Kind);
            for (int i = 0; i < 90; i++) react.Update(1f / 60f);
            Assert.False(react.Stumble.Active);
            Assert.True(react.Stunned && react.Daze > 0.9f);
            for (int i = 0; i < 90; i++) react.Update(1f / 60f);
            Assert.False(react.Active);
        }

        [Fact]
        public void The_region_is_the_nearest_bone_in_the_pose()
        {
            var f = CharacterFigureTests.Figure();
            var root = f.Root(Vector3.Zero, 0f);
            f.Rig.EvaluateJoints(f.Pose, root, f.Scratch);
            var j = f.Scratch;
            Vector3 At(string joint) => j[f.Rig.IndexOf(joint)].Translation;
            var front = new Vector3(0f, 0f, 0.36f);                 // on the capsule's surface
            Assert.Equal(BodyRegion.Head, HitResponse.Region(f.Rig, j, At("neck") + front + Vector3.Up * 0.25f));
            Assert.Equal(BodyRegion.Torso, HitResponse.Region(f.Rig, j, (At("hips") + At("neck")) * 0.5f + front));
            Assert.Equal(BodyRegion.Arm, HitResponse.Region(f.Rig, j, At("elbowR") + new Vector3(0.1f, 0f, 0f)));
            Assert.Equal(BodyRegion.Leg, HitResponse.Region(f.Rig, j, At("kneeL") + front));
        }

        [Fact]
        public void The_daze_puts_a_hand_to_the_head()
        {
            var f = CharacterFigureTests.Figure();
            var root = f.Root(Vector3.Zero, 0f);
            var react = new HitReaction();
            react.Hit(Vector3.Zero, 3f, -1f);
            for (int i = 0; i < 40; i++) react.Update(1f / 60f);
            react.ApplyBody(f, 0f);
            react.ApplyArms(f, root);
            f.Rig.EvaluateJoints(f.Pose, root, f.Scratch);
            float to = Vector3.Distance(f.Scratch[f.Rig.IndexOf("handL")].Translation, f.Scratch[f.Rig.IndexOf("neck")].Translation);
            Assert.InRange(to, 0f, 0.65f);
        }
    }

    [Collection(VoxelPhysicsTestKit.CollectionName)]
    public class ShardBurstTests
    {
        [Fact]
        public void Shards_scatter_stay_above_the_floor_and_go()
        {
            var rig = VoxelPhysicsTestKit.Make(VoxelPhysicsTestKit.Floor(4, 2, 4));
            var shards = new ShardBurst(rig.Physics, 16);
            var at = new Vector3(16f, VoxelPhysicsTestKit.FloorSurface + 1f, 16f);
            shards.Burst(at, new Vector3(0f, 0f, 20f), -Vector3.UnitZ, 40);          // more than it holds: the oldest are reused
            int alive = 0;
            for (int i = 0; i < 90; i++) { rig.Steps(1); shards.Update(1f / 60f); }
            for (int i = 0; i < shards.Capacity; i++)
                if (shards.TryGet(i, out var p, out _)) { alive++; Assert.True(p.Y > VoxelPhysicsTestKit.FloorSurface - 0.1f, $"shard {i} at {p}, floor {VoxelPhysicsTestKit.FloorSurface}"); }
            Assert.Equal(16, alive);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) { shards.Update(0.0001f); shards.TryGet(i % 16, out _, out _); }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            for (int i = 0; i < 150; i++) { rig.Steps(1); shards.Update(1f / 60f); }
            for (int i = 0; i < shards.Capacity; i++) Assert.False(shards.TryGet(i, out _, out _));
        }
    }
}
