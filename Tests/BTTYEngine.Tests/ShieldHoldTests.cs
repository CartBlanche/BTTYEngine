using System;
using BTTYEngine.Animation;
using BTTYEngine.Characters;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    /// <summary>Taking a stunned character as a shield: who can be taken, where the pair end up and where the hands go.</summary>
    public class ShieldHoldTests
    {
        const float Dt = 1f / 60f;

        static (CharacterController holder, CharacterController captive) Pair(float apart)
        {
            var holder = ThrowActionTests.Body(); var captive = ThrowActionTests.Body();
            captive.Position = holder.Position + holder.Forward * apart;
            captive.Yaw = holder.Yaw + MathF.PI;                // facing each other
            return (holder, captive);
        }

        [Fact]
        public void Only_a_character_close_by_can_be_taken_and_only_once()
        {
            var (holder, captive) = Pair(1.5f);
            var hold = new ShieldHold();
            captive.Position = holder.Position + holder.Forward * 4f;
            Assert.False(hold.Start(holder, captive));
            captive.Position = holder.Position + holder.Forward * 1.5f;
            Assert.True(hold.Start(holder, captive));
            Assert.False(hold.Start(holder, captive));
        }

        [Fact]
        public void The_captive_ends_just_ahead_facing_the_same_way_and_follows()
        {
            var (holder, captive) = Pair(1.8f);
            var hold = new ShieldHold();
            hold.Start(holder, captive);
            for (int i = 0; i < 60; i++) hold.Update(Dt, holder, captive);
            Assert.Equal(ShieldState.Held, hold.State);
            Assert.InRange(MathF.Abs(MathHelper.WrapAngle(captive.Yaw - holder.Yaw)), 0f, 0.001f);
            Assert.InRange(Vector3.Distance(captive.Position, hold.CaptivePlace(holder)), 0f, 0.05f);
            holder.Yaw += 1f;
            hold.Update(Dt, holder, captive);
            Assert.Equal(holder.Yaw, captive.Yaw);
            Assert.InRange(Vector3.Distance(captive.Position, hold.CaptivePlace(holder)), 0f, 0.05f);
            hold.Release();
            Assert.False(hold.Busy);
        }

        // Open ground up to a wall across z = 3.
        sealed class Walled : ICharacterTerrain
        {
            public float HeightAt(float x, float z) => 0f;
            public bool Walkable(float x, float z, float fromGround) => z < 3f;
            public float WaterSurfaceAt(float x, float z) => -1f;
            public Vector3 CurrentAt(Vector3 position) => Vector3.Zero;
            public bool TryGround(float x, float z, float topY, float bottomY, out GroundHit hit) { hit = new GroundHit(0f, Vector3.UnitY); return true; }
        }

        static ShieldHold Held(CharacterController holder, CharacterController captive)
        {
            captive.Position = holder.Position + holder.Forward * 1.2f;
            var hold = new ShieldHold();
            hold.Start(holder, captive);
            for (int i = 0; i < 60; i++) hold.Update(Dt, holder, captive);
            return hold;
        }

        static void Go(ShieldHold hold, CharacterController holder, CharacterController captive, Vector2 direction, Vector3? faceAt, int steps)
        {
            for (int i = 0; i < steps; i++)
            {
                holder.Walk(hold.Steer(holder, direction, faceAt, Dt), Dt);
                hold.Update(Dt, holder, captive);
            }
        }

        [Fact]
        public void Backing_away_keeps_the_facing_and_goes_at_half_speed()
        {
            var holder = ThrowActionTests.Body(); var captive = ThrowActionTests.Body();
            var hold = Held(holder, captive);
            var from = holder.Position; float yaw = holder.Yaw;
            Go(hold, holder, captive, new Vector2(0f, -1f), null, 60);
            Assert.Equal(yaw, holder.Yaw, 3);
            Assert.Equal(from.Z - holder.WalkSpeed * hold.Pace, holder.Position.Z, 2);
            Assert.True(hold.Moving);
            Assert.InRange(Vector3.Distance(captive.Position, hold.CaptivePlace(holder)), 0f, 0.001f);
        }

        [Fact]
        public void The_pair_turns_to_face_a_point_while_walking_another_way()
        {
            var holder = ThrowActionTests.Body(); var captive = ThrowActionTests.Body();
            var hold = Held(holder, captive);
            Go(hold, holder, captive, new Vector2(0f, -1f), new Vector3(-100f, 0f, 0f), 120);
            Assert.InRange(MathF.Abs(MathHelper.WrapAngle(holder.Yaw + MathF.PI / 2f)), 0f, 0.05f);
            Assert.True(holder.Position.Z < -1f);
        }

        [Fact]
        public void A_wall_stops_the_pair_at_the_captive_not_the_holder()
        {
            var holder = new CharacterController(new Walled()); holder.Place(0f, 0f, 0f);
            var captive = new CharacterController(new Walled()); captive.Place(0f, 1.2f, 0f);
            var hold = Held(holder, captive);
            Go(hold, holder, captive, new Vector2(0f, 1f), null, 600);
            Assert.True(captive.Position.Z < 3f, $"captive at {captive.Position.Z}");
            Assert.True(captive.Position.Z > 2.8f);
            Assert.False(hold.Moving);
        }

        [Theory]
        [InlineData(-1f)]
        [InlineData(1f)]
        public void Both_of_the_holders_hands_reach_their_places(float gunSide)
        {
            var (holder, captive) = Pair(1.6f);
            var hold = new ShieldHold { Struggle = 0f };
            hold.Start(holder, captive, gunSide);
            for (int i = 0; i < 60; i++) hold.Update(Dt, holder, captive);
            var hero = CharacterFigureTests.Figure(); var other = CharacterFigureTests.Figure();
            var captiveRoot = other.Root(captive.Position, captive.Yaw);
            hold.ApplyCaptiveBody(other);
            other.Rig.EvaluateJoints(other.Pose, captiveRoot, other.Joints);
            var root = hero.Root(holder.Position, holder.Yaw);
            hold.ApplyHolderArms(hero, root, holder, other, other.Joints);
            hero.Rig.EvaluateJoints(hero.Pose, root, hero.Scratch);
            var gunHand = hero.Scratch[hero.Rig.IndexOf(gunSide > 0f ? "handR" : "handL")].Translation;
            var freeHand = hero.Scratch[hero.Rig.IndexOf(gunSide > 0f ? "handL" : "handR")].Translation;
            Assert.InRange(Vector3.Distance(gunHand, hold.GunPoint(holder, other, other.Joints, out var aim)), 0f, 0.15f);
            Assert.InRange(Vector3.Distance(freeHand, hold.ChestPoint(holder, other, other.Joints)), 0f, 0.2f);
            Assert.True(Vector3.Dot(aim, holder.Right) * -gunSide > 0.5f);       // the barrel points in at the head
        }

        [Fact]
        public void Holding_allocates_nothing()
        {
            var (holder, captive) = Pair(1.6f);
            var hold = new ShieldHold();
            var hero = CharacterFigureTests.Figure(); var other = CharacterFigureTests.Figure();
            hold.Start(holder, captive);
            void Step()
            {
                hold.Update(Dt, holder, captive);
                var cr = other.Root(captive.Position, captive.Yaw); var hr = hero.Root(holder.Position, holder.Yaw);
                hold.ApplyCaptiveBody(other);
                hold.ApplyCaptiveArms(other, cr, captive, holder);
                other.Rig.EvaluateJoints(other.Pose, cr, other.Joints);
                hold.ApplyHolderArms(hero, hr, holder, other, other.Joints);
            }
            for (int i = 0; i < 40; i++) Step();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 60; i++) Step();
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
