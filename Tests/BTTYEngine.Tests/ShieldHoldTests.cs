using System;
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
        public void Only_a_stunned_character_close_by_can_be_taken()
        {
            var (holder, captive) = Pair(1.5f);
            var hold = new ShieldHold();
            Assert.False(hold.Start(holder, captive, false));
            captive.Position = holder.Position + holder.Forward * 4f;
            Assert.False(hold.Start(holder, captive, true));
            captive.Position = holder.Position + holder.Forward * 1.5f;
            Assert.True(hold.Start(holder, captive, true));
            Assert.False(hold.Start(holder, captive, true));
        }

        [Fact]
        public void The_captive_ends_just_ahead_facing_the_same_way_and_follows()
        {
            var (holder, captive) = Pair(1.8f);
            var hold = new ShieldHold();
            hold.Start(holder, captive, true);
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

        [Theory]
        [InlineData(-1f)]
        [InlineData(1f)]
        public void Both_of_the_holders_hands_reach_their_places(float gunSide)
        {
            var (holder, captive) = Pair(1.6f);
            var hold = new ShieldHold { Struggle = 0f };
            hold.Start(holder, captive, true, gunSide);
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
            hold.Start(holder, captive, true);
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
