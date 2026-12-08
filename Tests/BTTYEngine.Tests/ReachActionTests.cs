using System;
using BTTYEngine.Characters;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class ReachActionTests
    {
        const float Dt = 1f / 60f;

        static CharacterController Body()
        {
            var body = new CharacterController(new VoxelCharacterTerrain(new VoxelWorld(1, 1, 1)));
            body.Yaw = 0f;
            return body;
        }

        static ReachTarget On(float z, float height = 0.1f) => new ReachTarget { Position = new Vector3(0f, 0f, z), Height = height, ShoulderHeight = 2.2f, ArmLength = 1.1f };

        // Steps until something is reported, at most this many.
        static ReachEvent Next(ReachAction reach, CharacterController body, ReachTarget target, int steps = 120)
        {
            var move = Vector2.Zero;
            for (int i = 0; i < steps; i++)
            {
                var e = reach.UpdatePick(Dt, body, target, false, ref move);
                if (e != ReachEvent.None) return e;
            }
            return ReachEvent.None;
        }

        [Fact]
        public void Walks_up_reaches_takes_once_and_straightens()
        {
            var reach = new ReachAction(); var body = Body(); var move = Vector2.Zero;
            reach.StartPick();
            Assert.Equal(ReachEvent.None, reach.UpdatePick(Dt, body, On(2f), false, ref move));
            Assert.Equal(new Vector2(0f, 1f), move);
            Assert.False(reach.Picking);
            Assert.Equal(ReachEvent.BeganReach, Next(reach, body, On(0.5f)));
            Assert.True(reach.Picking);
            Assert.Equal(ReachEvent.Take, Next(reach, body, On(0.5f)));
            Assert.Equal(1f, reach.Weight);
            Assert.Equal(ReachEvent.None, Next(reach, body, On(0.5f)));
            Assert.Equal((PickPhase.None, 0f), (reach.Pick, reach.Weight));
        }

        [Fact]
        public void A_low_item_needs_a_crouch_and_a_high_one_does_not()
        {
            var low = new ReachAction(); low.StartPick(); Next(low, Body(), On(0.5f, 0.1f), 1);
            var high = new ReachAction(); high.StartPick(); Next(high, Body(), On(0.5f, 1.4f), 1);
            Assert.Equal(0.9f, low.Crouch, 4);
            Assert.Equal(0f, high.Crouch);
            Assert.True(low.Lean > high.Lean);
        }

        [Fact]
        public void An_approach_gives_up_when_told_or_when_it_takes_too_long()
        {
            var reach = new ReachAction(); var move = Vector2.Zero;
            reach.StartPick();
            reach.UpdatePick(Dt, Body(), On(2f), true, ref move);
            Assert.Equal(PickPhase.None, reach.Pick);
            reach.StartPick();
            Next(reach, Body(), On(2f), 200);
            Assert.Equal(PickPhase.None, reach.Pick);
        }

        [Fact]
        public void Putting_down_releases_once_unless_the_hands_empty_first()
        {
            var reach = new ReachAction(); int releases = 0;
            reach.StartPutDown(false);
            for (int i = 0; i < 120; i++) if (reach.UpdatePutDown(Dt, true) == ReachEvent.Release) releases++;
            Assert.Equal(1, releases);
            Assert.Equal((PlacePhase.None, 0f), (reach.Place, reach.Weight));
            reach.StartPutDown(true);
            Assert.Equal(ReachEvent.None, reach.UpdatePutDown(Dt, false));
            Assert.False(reach.Placing);
        }

        [Fact]
        public void Updating_does_not_allocate()
        {
            var reach = new ReachAction(); var body = Body(); var move = Vector2.Zero; var target = On(0.5f);
            reach.StartPick(); Next(reach, body, target);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                if (reach.Pick == PickPhase.None) reach.StartPick();
                reach.UpdatePick(Dt, body, target, false, ref move);
                reach.UpdatePutDown(Dt, true);
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
