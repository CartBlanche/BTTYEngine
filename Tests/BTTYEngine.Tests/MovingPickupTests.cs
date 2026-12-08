using System;
using BTTYEngine.Animation;
using BTTYEngine.Characters;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class MovingPickupTests
    {
        const float Dt = 1f / 60f;
        const float Walk = 2.4f, RunSpeed = 4.32f;

        sealed class Flat : ICharacterTerrain
        {
            public float HeightAt(float x, float z) => 0f;
            public bool Walkable(float x, float z, float fromGround) => true;
            public float WaterSurfaceAt(float x, float z) => -1f;
            public Vector3 CurrentAt(Vector3 position) => Vector3.Zero;
            public bool TryGround(float x, float z, float topY, float bottomY, out GroundHit hit) { hit = new GroundHit(0f, Vector3.UnitY); return true; }
        }

        // Walking +Z at the origin. The right hand side of a character facing +Z is +X (as the reach's arm choice has it).
        static CharacterController Walking(bool run = false)
        {
            var body = new CharacterController(new Flat());
            body.Place(0f, 0f, 0f);
            for (int i = 0; i < 40; i++) body.Walk(new CharacterMove { Direction = new Vector2(0f, 1f), Run = run }, Dt);
            return body;
        }

        // aside: to the character's right (they walk +Z, so right is -X).
        static ReachTarget Item(CharacterController body, float ahead, float aside = 0.3f, float height = 0.1f) =>
            new ReachTarget { Position = body.Position + new Vector3(-aside, 0f, ahead), Height = height, ShoulderHeight = 2.2f, ArmLength = 1.1f };

        // Runs the pick-up with the body driven by it until something happens or it goes idle.
        static MovingPickupEvent Drive(MovingPickup pick, CharacterController body, ReachTarget target, bool run, out float grabAhead, out float slowest, int steps = 240)
        {
            grabAhead = float.NaN; slowest = float.MaxValue;
            for (int i = 0; i < steps && pick.State != MovingPickupState.Idle; i++)
            {
                body.Walk(new CharacterMove { Direction = new Vector2(0f, 1f), Run = run, SlowWeight = pick.Slow, SlowTo = Walk * pick.CrouchSpeedShare }, Dt);
                slowest = Math.Min(slowest, body.Speed);
                var e = pick.Update(Dt, body, target, true, false);
                if (e != MovingPickupEvent.None) { grabAhead = target.Position.Z - body.Position.Z; return e; }
            }
            return MovingPickupEvent.None;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Takes_the_item_at_the_same_place_at_a_walk_and_a_run(bool run)
        {
            var body = Walking(run); var pick = new MovingPickup(); var target = Item(body, 1.8f);
            Assert.True(pick.Start(body, target));
            Assert.Equal(MovingPickupEvent.Grab, Drive(pick, body, target, run, out float at, out _));
            Assert.InRange(at, 0.2f, pick.GrabAhead + 0.001f);
        }

        [Fact]
        public void A_floor_item_slows_a_run_towards_half_walking_speed_and_lets_go_afterwards()
        {
            var body = Walking(true); var pick = new MovingPickup(); var target = Item(body, 1.9f);
            pick.Start(body, target);
            Assert.InRange(pick.Crouch, pick.FullSlowCrouch, 1f);
            Drive(pick, body, target, true, out _, out float slowest);
            Assert.Equal(Walk * 0.5f, slowest, 2);
            for (int i = 0; i < 60; i++)
            {
                body.Walk(new CharacterMove { Direction = new Vector2(0f, 1f), Run = true, SlowWeight = pick.Slow, SlowTo = Walk * 0.5f }, Dt);
                pick.Update(Dt, body, target, true, false);
            }
            Assert.Equal(MovingPickupState.Idle, pick.State);
            Assert.Equal(RunSpeed, body.Speed, 2);
        }

        [Fact]
        public void A_waist_high_item_is_taken_at_full_run_with_no_crouch()
        {
            var body = Walking(true); var pick = new MovingPickup(); var target = Item(body, 1.9f, 0.7f, 1.1f);
            pick.Start(body, target);
            Assert.Equal(0f, pick.Crouch);
            Assert.Equal(MovingPickupEvent.Grab, Drive(pick, body, target, true, out _, out float slowest));
            Assert.Equal(RunSpeed, slowest, 2);
        }

        [Fact]
        public void A_late_press_still_takes_time_to_reach()
        {
            var body = Walking(); var pick = new MovingPickup(); var target = Item(body, 0.5f, 0.3f, 1.1f);
            pick.Start(body, target);
            int steps = 0;
            while (pick.State == MovingPickupState.Closing && steps < 60)
            {
                body.Walk(new CharacterMove { Direction = new Vector2(0f, 1f) }, Dt);
                pick.Update(Dt, body, target, true, false); steps++;
            }
            Assert.True(steps >= (int)(pick.MinRiseSeconds / Dt) - 1, $"reached in {steps} steps");
            Assert.Equal(MovingPickupState.CarryingOut, pick.State);
        }

        [Fact]
        public void A_press_a_little_late_still_takes_the_item_at_a_run()
        {
            var body = Walking(true); var pick = new MovingPickup(); var target = Item(body, -0.25f, 0.5f, 1.1f);
            Assert.True(pick.Start(body, target));
            Assert.Equal(MovingPickupEvent.Grab, Drive(pick, body, target, true, out _, out _));
        }

        [Fact]
        public void The_hand_on_the_items_side_reaches()
        {
            var body = Walking(); var pick = new MovingPickup();
            pick.Start(body, Item(body, 1.5f, 0.4f)); Assert.Equal(1f, pick.Side);
            pick.Reset();
            pick.Start(body, Item(body, 1.5f, -0.4f)); Assert.Equal(-1f, pick.Side);
        }

        [Theory]
        [InlineData(-0.5f, 0f)]         // behind
        [InlineData(3.4f, 0f)]          // too far
        [InlineData(1f, 1.7f)]          // too far to the side
        public void Will_not_start_out_of_reach(float ahead, float aside)
        {
            var body = Walking();
            Assert.False(new MovingPickup().Start(body, Item(body, ahead, aside)));
        }

        [Fact]
        public void Will_not_start_standing_still_or_for_a_two_handed_item()
        {
            var still = new CharacterController(new Flat());
            Assert.False(new MovingPickup().Start(still, Item(still, 1f)));
            var body = Walking(); var chest = Item(body, 1f); chest.TwoHanded = true;
            Assert.False(new MovingPickup().Start(body, chest));
        }

        [Fact]
        public void Steering_away_or_losing_the_item_eases_out()
        {
            var body = Walking(); var pick = new MovingPickup(); var target = Item(body, 1.5f);
            pick.Start(body, target);
            for (int i = 0; i < 90 && pick.State != MovingPickupState.Idle; i++)
            {
                body.Walk(new CharacterMove { Direction = new Vector2(-1f, 0f) }, Dt);
                Assert.NotEqual(MovingPickupEvent.Grab, pick.Update(Dt, body, target, true, false));
            }
            Assert.Equal((MovingPickupState.Idle, 0f), (pick.State, pick.Weight));
            body = Walking(); target = Item(body, 1.5f); pick.Start(body, target);
            pick.Update(Dt, body, target, true, true);
            Assert.Equal(MovingPickupState.Aborting, pick.State);
        }

        [Fact]
        public void Stopping_is_reported_and_the_standing_reach_carries_on_from_there()
        {
            var body = Walking(); var pick = new MovingPickup(); var target = Item(body, 1.2f);
            pick.Start(body, target);
            for (int i = 0; i < 15; i++) { body.Walk(new CharacterMove { Direction = new Vector2(0f, 1f), SlowWeight = pick.Slow, SlowTo = 1.2f }, Dt); pick.Update(Dt, body, target, true, false); }
            float weight = pick.Weight;
            Assert.InRange(weight, 0.05f, 0.95f);
            Assert.Equal(MovingPickupEvent.Stopped, pick.Update(Dt, body, target, false, false));
            var reach = new ReachAction(); reach.ResumeReach(target, weight);
            var move = Vector2.Zero;
            reach.UpdatePick(Dt, body, target, false, ref move);
            Assert.InRange(reach.Weight, weight - 0.001f, weight + 0.15f);
        }

        [Fact]
        public void Updating_does_not_allocate()
        {
            var body = Walking(); var pick = new MovingPickup(); var target = Item(body, 1.5f);
            pick.Start(body, target); pick.Update(Dt, body, target, true, false);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                if (pick.State == MovingPickupState.Idle) pick.Start(body, target);
                pick.Update(Dt, body, target, true, false);
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
