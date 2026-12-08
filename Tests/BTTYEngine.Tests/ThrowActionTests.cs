using System;
using BTTYEngine.Animation;
using BTTYEngine.Characters;
using BTTYEngine.Physics;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class ThrowActionTests
    {
        const float Dt = 1f / 60f;

        sealed class Flat : ICharacterTerrain
        {
            public float HeightAt(float x, float z) => 0f;
            public bool Walkable(float x, float z, float fromGround) => true;
            public float WaterSurfaceAt(float x, float z) => -1f;
            public Vector3 CurrentAt(Vector3 position) => Vector3.Zero;
            public bool TryGround(float x, float z, float topY, float bottomY, out GroundHit hit) { hit = new GroundHit(0f, Vector3.UnitY); return true; }
        }

        internal static CharacterController Body() { var b = new CharacterController(new Flat()); b.Place(0f, 0f, 0f); return b; }

        [Fact]
        public void Releases_once_after_the_wind_up_then_ends()
        {
            var body = Body(); var action = new ThrowAction();
            Assert.True(action.Start());
            Assert.False(action.Start());
            int releases = 0, releasedAt = 0, steps = 0;
            while (action.Busy && steps < 120)
            {
                steps++;
                if (action.Update(Dt, body, new Vector3(0f, 0f, 8f)) == ThrowEvent.Release) { releases++; releasedAt = steps; }
            }
            Assert.Equal(1, releases);
            Assert.Equal((int)MathF.Round(action.WindUpSeconds / Dt), releasedAt);
            Assert.InRange(steps * Dt, action.WindUpSeconds + action.FollowSeconds - 0.001f, action.WindUpSeconds + action.FollowSeconds + 2 * Dt);
        }

        [Fact]
        public void Cancelling_before_the_release_says_the_item_is_still_in_hand()
        {
            var body = Body(); var action = new ThrowAction();
            action.Start(); action.Update(Dt, body, null);
            Assert.True(action.Cancel());
            action.Start();
            while (action.Update(Dt, body, null) != ThrowEvent.Release) { }
            Assert.False(action.Cancel());
        }

        [Fact]
        public void The_torso_twists_to_the_target_and_the_body_turns_only_past_that()
        {
            var body = Body(); var action = new ThrowAction();
            action.Start();
            var near = new Vector3(MathF.Sin(0.4f), 0f, MathF.Cos(0.4f)) * 6f;
            for (int i = 0; i < 12; i++) action.Update(Dt, body, near);
            Assert.Equal(0.4f, action.Twist, 2);
            Assert.False(action.TryFaceAt(body, near, out _));
            var behind = new Vector3(0.5f, 0f, -6f);
            Assert.True(action.TryFaceAt(body, behind, out var face));
            for (int i = 0; i < 40; i++) body.Walk(new CharacterMove { AimAt = action.TryFaceAt(body, behind, out var f) ? f : null }, Dt);
            float left = MathHelper.WrapAngle(MathF.Atan2(behind.X, behind.Z) - body.Yaw);
            Assert.True(MathF.Abs(left) <= action.TwistLimit + 0.01f, $"{left} left");
        }

        [Fact]
        public void The_hand_goes_back_then_forward_and_ends_where_it_would_be()
        {
            var body = Body(); var action = new ThrowAction();
            var shoulder = new Vector3(0.4f, 2.2f, 0f); var rest = new Vector3(0.4f, 1.4f, 0.3f);
            action.Start();
            float back = float.MaxValue;
            while (action.Update(Dt, body, null) != ThrowEvent.Release) back = Math.Min(back, action.HandPoint(shoulder, 0f, rest).Z);
            var let = action.HandPoint(shoulder, 0f, rest);
            Assert.True(back < -0.4f);
            Assert.True(let.Z > 0.5f && let.Y > shoulder.Y);
            while (action.Busy) action.Update(Dt, body, null);
            Assert.Equal(rest, action.HandPoint(shoulder, 0f, rest));
        }

        [Fact]
        public void The_left_arm_mirrors_the_right()
        {
            var body = Body();
            Vector3 CockedHand(float side)
            {
                var action = new ThrowAction(); action.Start(side);
                for (int i = 0; i < 9; i++) action.Update(Dt, body, null);
                return action.HandPoint(new Vector3(0f, 2.2f, 0f), 0f, new Vector3(0f, 1.4f, 0.3f));
            }
            var right = CockedHand(1f); var left = CockedHand(-1f);
            Assert.Equal(right.X, -left.X, 4);
            Assert.Equal((right.Y, right.Z), (left.Y, left.Z));
        }

        [Theory]
        [InlineData(Handedness.Either, 0.4f, 1f)]
        [InlineData(Handedness.Either, -0.4f, -1f)]
        [InlineData(Handedness.Right, -0.4f, 1f)]
        [InlineData(Handedness.Left, 0.4f, -1f)]
        public void The_nearest_hand_is_used_unless_the_game_says_otherwise(Handedness handedness, float rightward, float side) =>
            Assert.Equal(side, Hands.Choose(handedness, rightward));

        // A walk whose left foot is down for the first half of a second and the right for the other.
        sealed class Stride : IContactSource
        {
            public float CycleSeconds => 1f;
            static float Phase(bool left, float t) => ((t + (left ? 0f : 0.5f)) % 1f + 1f) % 1f;
            public bool Planted(bool left, float t) => Phase(left, t) < 0.5f;
            public float SecondsToPlanted(bool left, float t) => Planted(left, t) ? 0f : 1f - Phase(left, t);
            public float SecondsSincePlanted(bool left, float t) => Planted(left, t) ? 0f : Phase(left, t) - 0.5f;
        }

        [Theory]
        [InlineData(1f, 0.1f)]
        [InlineData(1f, 0.55f)]
        [InlineData(1f, 0.9f)]
        [InlineData(-1f, 0.2f)]
        [InlineData(-1f, 0.7f)]
        public void A_moving_throw_releases_with_the_opposite_foot_down(float side, float clipTime)
        {
            var body = Body(); var action = new ThrowAction(); var walk = new Stride();
            action.Start(side);
            action.TimeToStride(walk, clipTime, 1f);
            float time = clipTime;
            for (int i = 0; i < 120; i++)
            {
                float rate = action.StrideRate;
                time += Dt * rate;
                if (action.Update(Dt, body, null) == ThrowEvent.Release) break;
            }
            Assert.InRange(action.WindUp, action.ShortestWindUp - 0.001f, action.LongestWindUp + 0.001f);
            Assert.True(walk.Planted(side > 0f, time + 0.04f), $"foot not down at {time % 1f:0.00}");
        }

        [Fact]
        public void Heavy_things_leave_the_hand_more_slowly()
        {
            var action = new ThrowAction();
            Assert.Equal(action.ArmSpeed, action.SpeedFor(0.5f));
            Assert.True(action.SpeedFor(4f) < action.ArmSpeed * 0.7f);
        }

        [Fact]
        public void A_throw_out_of_range_goes_as_far_as_the_arm_can_and_a_runner_throws_further()
        {
            var from = new Vector3(0f, 2.5f, 0f); var far = new Vector3(0f, 0f, 60f);
            Assert.False(ThrowSolver.Solve(from, far, Vector3.Zero, 12f, 10f, 9.81f, out var still));
            Assert.Equal(12f, still.Length(), 3);
            ThrowSolver.Solve(from, far, new Vector3(0f, 0f, 4f), 12f, 10f, 9.81f, out var running);
            Assert.Equal(still.Z + 4f, running.Z, 3);
        }

        [Fact]
        public void Updating_and_solving_do_not_allocate()
        {
            var body = Body(); var action = new ThrowAction();
            void Once()
            {
                if (!action.Busy) action.Start();
                action.Update(Dt, body, new Vector3(1f, 0f, 5f));
                action.HandPoint(new Vector3(0f, 2f, 0f), 0f, Vector3.Zero);
                ThrowSolver.Solve(new Vector3(0f, 2.5f, 0f), new Vector3(0f, 0f, 9f), Vector3.Zero, 12f, 10f, 9.81f, out _);
            }
            Once();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) Once();
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    [Collection(VoxelPhysicsTestKit.CollectionName)]
    public class ThrowLandingTests
    {
        // A hard running throw must not pass through a standing character's capsule.
        [Fact]
        public void The_fastest_throw_strikes_a_character_in_its_way()
        {
            var rig = VoxelPhysicsTestKit.Make(VoxelPhysicsTestKit.Floor(2, 2, 3));
            float ground = VoxelPhysicsTestKit.FloorSurface;
            var person = rig.Physics.Create(BodySpec.Capsule(0.36f, 1.08f, new Vector3(8f, ground + 1.44f, 14f)) with { Kinematic = true });
            var ball = rig.Physics.Create(BodySpec.Sphere(0.12f, new Vector3(8f, ground + 2f, 4f)) with { Velocity = new Vector3(0f, 1.5f, 29f), Mass = 0.7f, Continuous = true });
            for (int i = 0; i < 60; i++) rig.Steps(1);
            Assert.True(rig.Physics.GetPosition(ball).Z < 14f, "it went through");
            Assert.True(rig.Physics.IsAlive(person));
        }

        // The drop below the straight line: a fast throw is nearly straight.
        [Fact]
        public void An_aimed_throw_flies_flat()
        {
            var action = new ThrowAction();
            var from = new Vector3(0f, 2.7f, 0f); var to = new Vector3(0f, 2.7f, 10f);
            ThrowSolver.Solve(from, to, Vector3.Zero, action.ArmSpeed, action.FlatSpeed, 9.81f, out var velocity);
            float apex = velocity.Y * velocity.Y / (2f * 9.81f);
            Assert.InRange(apex, 0f, 0.4f);
        }

        // The whole length of the plaza: still reachable, and well lofted.
        [Fact]
        public void A_very_long_throw_still_lands_on_its_mark()
        {
            var action = new ThrowAction(); var body = ThrowActionTests.Body();
            var from = new Vector3(0f, 2.7f, 0f); var to = new Vector3(0f, 2.9f, 35f);
            var v = action.LaunchVelocity(from, to, body, 0.7f);
            float t = (to.Z - from.Z) / v.Z;
            Assert.Equal(to.Y, from.Y + v.Y * t - 0.5f * 9.81f * t * t, 2);
            Assert.InRange(v.Length(), 0f, action.ArmSpeed + 0.01f);
            Assert.True(v.Y > 8f);
        }

        // How high above the straight line a level throw rises: little close up, much more far off.
        [Fact]
        public void A_longer_throw_arcs_more()
        {
            var action = new ThrowAction(); var body = ThrowActionTests.Body();
            float Rise(float distance)
            {
                var from = new Vector3(0f, 2.7f, 0f);
                var v = action.LaunchVelocity(from, new Vector3(0f, 2.7f, distance), body, 0.7f);
                return v.Y * v.Y / (2f * 9.81f);
            }
            float near = Rise(5f), middle = Rise(11f), far = Rise(20f);
            Assert.InRange(near, 0f, 0.12f);
            Assert.True(middle > near * 3f && far > middle * 3f, $"{near:0.00} {middle:0.00} {far:0.00}");
            Assert.InRange(far, 1.5f, 2.5f);
        }

        // The real physics: a ball launched with the solved velocity comes down on the point aimed at.
        [Theory]
        [InlineData(0f, 8f)]        // standing
        [InlineData(2.4f, 8f)]      // walking
        [InlineData(4.32f, 8f)]     // running
        [InlineData(4.32f, 3f)]     // running, close
        [InlineData(4.32f, 18f)]    // running, far
        public void Lands_on_the_point(float throwerSpeed, float distance)
        {
            var rig = VoxelPhysicsTestKit.Make(VoxelPhysicsTestKit.Floor(2, 2, 3));
            float ground = VoxelPhysicsTestKit.FloorSurface;
            var from = new Vector3(8f, ground + 2.5f, 3f); var to = new Vector3(8.5f, ground + 0.12f, 3f + distance);
            var action = new ThrowAction();
            Assert.True(ThrowSolver.Solve(from, to, new Vector3(0f, 0f, throwerSpeed), action.SpeedFor(0.7f), action.FlatSpeed, 9.81f, out var velocity));
            var ball = rig.Physics.Create(BodySpec.Sphere(0.12f, from) with { Velocity = velocity, Mass = 0.7f });
            var last = from;
            for (int i = 0; i < 240; i++)
            {
                rig.Steps(1);
                var at = rig.Physics.GetPosition(ball);
                if (at.Y <= to.Y + 0.02f) { last = at; break; }
                last = at;
            }
            float miss = new Vector2(last.X - to.X, last.Z - to.Z).Length();
            Assert.True(miss < 0.35f, $"missed by {miss:0.00}");
        }
    }
}
