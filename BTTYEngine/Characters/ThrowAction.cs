using System;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    public enum ThrowPhase : byte { None, WindUp, FollowThrough }

    public enum ThrowEvent : byte
    {
        None,
        /// <summary>Let go of the item now (one step only).</summary>
        Release,
    }

    /// <summary>
    /// An overarm throw on top of whatever the legs are doing: the hand goes back, comes over and lets go, then follows through. The torso twists towards the
    /// target as far as it can; past that the whole body has to turn (<see cref="TryFaceAt"/>). The game owns the item and where it flies. No allocation.
    /// </summary>
    public sealed class ThrowAction
    {
        public float WindUpSeconds { get; set; } = 0.25f;
        public float FollowSeconds { get; set; } = 0.3f;
        /// <summary>How far the torso turns before the body has to, radians.</summary>
        public float TwistLimit { get; set; } = 0.75f;
        /// <summary>The fastest a light thing leaves the hand, relative to the thrower; things over <see cref="LightMass"/> leave more slowly.</summary>
        public float ArmSpeed { get; set; } = 24f;
        /// <summary>
        /// The speed along the ground an aimed throw tries for. Close (up to <see cref="NearDistance"/>) it is <see cref="FlatSpeed"/>, nearly straight; it eases
        /// to <see cref="FarSpeed"/> at <see cref="FarDistance"/> and beyond, so a long throw is lofted.
        /// </summary>
        public float FlatSpeed { get; set; } = 22f;
        public float FarSpeed { get; set; } = 15f;
        public float NearDistance { get; set; } = 5f;
        public float FarDistance { get; set; } = 22f;

        public float GroundSpeedFor(float distance) =>
            MathHelper.Lerp(FlatSpeed, FarSpeed, Math.Clamp((distance - NearDistance) / Math.Max(0.1f, FarDistance - NearDistance), 0f, 1f));
        /// <summary>A lob (a grenade over cover): the arm's most, and the speed along the ground it tries for.</summary>
        public float LobArmSpeed { get; set; } = 12f;
        public float LobSpeed { get; set; } = 10f;
        public float LightMass { get; set; } = 1.5f;
        /// <summary>The hand's places, from the throwing shoulder: x to the right, y up, z forward.</summary>
        public Vector3 Cocked { get; set; } = new Vector3(0.3f, 0.35f, -0.5f);
        public Vector3 Released { get; set; } = new Vector3(0.1f, 0.5f, 0.6f);
        public Vector3 Followed { get; set; } = new Vector3(-0.35f, -0.35f, 0.55f);

        public ThrowPhase Phase { get; private set; }
        public bool Busy => Phase != ThrowPhase.None;
        /// <summary>The torso's turn this step, radians (positive as yaw).</summary>
        public float Twist { get; private set; }

        float _t, _windUp;

        /// <summary>+1: the right arm throws; -1: the left.</summary>
        public float Side { get; private set; } = 1f;
        /// <summary>Multiply the walk's playing rate by this during the wind up, so the foot opposite the arm is forward at the release.</summary>
        public float StrideRate { get; private set; } = 1f;
        /// <summary>The standing step's length, forward.</summary>
        public float StepLength { get; set; } = 0.55f;

        const float CockShare = 0.65f;      // of the wind up: the rest is the arm coming over

        public bool Start(float side = 1f)
        {
            if (Busy) return false;
            Phase = ThrowPhase.WindUp; _t = 0f; Twist = 0f;
            Side = side < 0f ? -1f : 1f; _windUp = WindUpSeconds; StrideRate = 1f;
            return true;
        }

        /// <summary>
        /// While walking or running: times the wind up so that the release falls as the foot opposite the throwing arm lands in front, or just after
        /// (<see cref="LandedShare"/> of a stride). The wind up stretches or shortens and, if that is not enough, the legs quicken. Call straight after
        /// <see cref="Start"/>. <paramref name="clipTime"/> and <paramref name="rate"/> are the walk layer's.
        /// </summary>
        public void TimeToStride(IContactSource contacts, float clipTime, float rate)
        {
            if (Phase != ThrowPhase.WindUp || contacts == null || contacts.CycleSeconds < 0.1f) return;
            rate = Math.Max(0.1f, rate);
            bool foot = Side > 0f;                  // the left foot for the right arm
            float cycle = contacts.CycleSeconds / rate;
            bool Down(float after) => contacts.Planted(foot, clipTime + after * rate);
            // When it lands, in seconds from now: in the past if it is down already.
            float lands;
            if (Down(0f)) { float since = 0f; while (since < cycle && Down(-since - 0.01f)) since += 0.01f; lands = -since; }
            else lands = contacts.SecondsToPlanted(foot, clipTime) / rate;
            if (float.IsInfinity(lands)) return;
            if (lands + cycle * LandedShare < ShortestWindUp)
            {
                // Too late for this footfall: the next one.
                float up = 0f; while (up < cycle && Down(up)) up += 0.01f;
                lands = up + contacts.SecondsToPlanted(foot, clipTime + up * rate) / rate;
            }
            float release = Math.Max(lands + 0.01f, ShortestWindUp);
            _windUp = Math.Min(release, LongestWindUp);
            StrideRate = Math.Clamp(release / _windUp, 1f, 2f);
        }

        public float LandedShare { get; set; } = 0.2f;
        public float ShortestWindUp { get; set; } = 0.2f;
        public float LongestWindUp { get; set; } = 0.5f;
        /// <summary>This throw's wind up, seconds.</summary>
        public float WindUp => _windUp;

        /// <summary>Stops the throw. True when the item had not left the hand yet (the game drops it).</summary>
        public bool Cancel()
        {
            bool held = Phase == ThrowPhase.WindUp;
            Phase = ThrowPhase.None; Twist = 0f; _t = 0f; StrideRate = 1f;
            return held;
        }

        public float SpeedFor(float mass) => ArmSpeed / MathF.Sqrt(Math.Max(1f, mass / LightMass));

        /// <summary>
        /// The velocity a thing leaves the hand with. Aimed: onto <paramref name="target"/>, no faster from the arm than its weight allows, so a running throw
        /// reaches further. Not aimed: straight ahead. <paramref name="lob"/> arcs it high.
        /// </summary>
        public Vector3 LaunchVelocity(Vector3 from, Vector3? target, CharacterController body, float mass, bool lob = false, float gravity = 9.81f)
        {
            if (!target.HasValue) return body.Forward * (lob ? 6.5f : 14f) + new Vector3(0f, lob ? 4.2f : 5.5f, 0f) + body.Velocity;
            float arm = lob ? LobArmSpeed : SpeedFor(mass);
            float flat = new Vector2(target.Value.X - from.X, target.Value.Z - from.Z).Length();
            ThrowSolver.Solve(from, target.Value, body.Velocity, arm, lob ? LobSpeed : GroundSpeedFor(flat), gravity, out var velocity);
            return velocity;
        }

        static float AngleTo(CharacterController body, Vector3 target) =>
            MathHelper.WrapAngle(MathF.Atan2(target.X - body.Position.X, target.Z - body.Position.Z) - body.Yaw);

        /// <summary>When the target is further round than the torso can twist, a point to turn the body towards (for <see cref="CharacterMove.AimAt"/>).</summary>
        public bool TryFaceAt(CharacterController body, Vector3 target, out Vector3 face)
        {
            face = default;
            if (!Busy) return false;
            float angle = AngleTo(body, target);
            if (MathF.Abs(angle) <= TwistLimit) return false;
            float yaw = body.Yaw + angle - MathF.Sign(angle) * TwistLimit * 0.8f;
            face = body.Position + new Vector3(MathF.Sin(yaw), 0f, MathF.Cos(yaw)) * 4f;
            return true;
        }

        public ThrowEvent Update(float dt, CharacterController body, Vector3? target)
        {
            if (!Busy) return ThrowEvent.None;
            _t += dt;
            float envelope = Phase == ThrowPhase.WindUp ? Math.Min(1f, _t / (_windUp * CockShare)) : 1f - Ease(Math.Min(1f, _t / FollowSeconds));
            Twist = target.HasValue ? Math.Clamp(AngleTo(body, target.Value), -TwistLimit, TwistLimit) * envelope : 0f;
            if (Phase == ThrowPhase.WindUp && _t >= _windUp - 1e-5f) { Phase = ThrowPhase.FollowThrough; _t = 0f; StrideRate = 1f; return ThrowEvent.Release; }
            if (Phase == ThrowPhase.FollowThrough && _t >= FollowSeconds) Cancel();
            return ThrowEvent.None;
        }

        /// <summary>
        /// Where the throwing hand should be. <paramref name="rest"/> is where it would be without the throw; <paramref name="yaw"/> is the body's.
        /// </summary>
        public Vector3 HandPoint(Vector3 shoulder, float yaw, Vector3 rest)
        {
            if (!Busy) return rest;
            float y = yaw + Twist;
            var forward = new Vector3(MathF.Sin(y), 0f, MathF.Cos(y));
            var right = new Vector3(-MathF.Cos(y), 0f, MathF.Sin(y));            // as CharacterController.Right, with the twist
            Vector3 At(Vector3 p) => shoulder + right * (p.X * Side) + Vector3.Up * p.Y + forward * p.Z;
            if (Phase == ThrowPhase.WindUp)
            {
                float s = _t / _windUp;
                return s < CockShare ? Vector3.Lerp(rest, At(Cocked), Ease(s / CockShare))
                                     : Vector3.Lerp(At(Cocked), At(Released), Ease(Math.Min(1f, (s - CockShare) / (1f - CockShare))));
            }
            float f = Math.Min(1f, _t / FollowSeconds);
            return f < 0.4f ? Vector3.Lerp(At(Released), At(Followed), Ease(f / 0.4f)) : Vector3.Lerp(At(Followed), rest, Ease((f - 0.4f) / 0.6f));
        }

        /// <summary>
        /// Moves a held thing's frame so that the hand's grip on it goes back and over with the throw (the arm follows the thing). Does nothing outside the
        /// wind up. <paramref name="gripLocal"/> is the grip in the frame's own space.
        /// </summary>
        public Matrix Carry(Matrix held, Vector3 gripLocal, Vector3 shoulder, float yaw)
        {
            if (Phase != ThrowPhase.WindUp) return held;
            var grip = Vector3.Transform(gripLocal, held);
            held.Translation += HandPoint(shoulder, yaw, grip) - grip;
            return held;
        }

        static float Ease(float s) => s * s * (3f - 2f * s);

        /// <summary>The torso's twist, added to the walk or run. The legs are left alone.</summary>
        public void ApplyBody(Skeleton rig, Pose pose)
        {
            if (!Busy || MathF.Abs(Twist) < 0.001f) return;
            int j = rig.IndexOf("spine");
            pose.Rotations[j] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[j], Quaternion.CreateFromAxisAngle(Vector3.UnitY, Twist)));
        }

        /// <summary>0 to 1: how far the standing step is out.</summary>
        public float StepWeight => Phase == ThrowPhase.WindUp ? Ease(Math.Min(1f, _t / (_windUp * 0.8f)))
            : Phase == ThrowPhase.FollowThrough ? 1f - Ease(Math.Clamp((_t / FollowSeconds - 0.4f) / 0.6f, 0f, 1f)) : 0f;

        /// <summary>
        /// Throwing from a stand: a step forward with the foot opposite the arm, the weight going with it, the other foot staying put. Call after the feet are
        /// placed, and only when the character is not walking.
        /// </summary>
        public void ApplyStep(CharacterFigure figure, in Matrix root, CharacterController body, Func<float, float, float> heightAt)
        {
            float w = StepWeight;
            if (w <= 0.001f) return;
            var rig = figure.Rig; var pose = figure.Pose; var joints = figure.Scratch;
            var front = Side > 0f ? figure.LegL : figure.LegR; var back = Side > 0f ? figure.LegR : figure.LegL;
            rig.EvaluateJoints(pose, root, joints);
            var frontFoot = joints[front.End].Translation; var backFoot = joints[back.End].Translation;
            var forward = body.Forward;
            var step = frontFoot + forward * (StepLength * w);
            step.Y = heightAt(step.X, step.Z) + figure.AnkleRest * figure.Scale + (Phase == ThrowPhase.WindUp ? 0.14f * MathF.Sin(MathF.PI * w) : 0f);
            // The hips go forward and a little down (the pose's own space: +Z is forward).
            pose.RootTranslation += new Vector3(0f, -0.08f * w, StepLength * 0.4f * w) / figure.Scale;
            Plant(rig, pose, root, joints, front, step, forward);
            Plant(rig, pose, root, joints, back, backFoot, forward);
        }

        static void Plant(Skeleton rig, Pose pose, in Matrix root, Matrix[] joints, TwoBoneIk leg, Vector3 target, Vector3 forward)
        {
            rig.EvaluateJoints(pose, root, joints);
            leg.Solve(pose, root, target, joints[leg.Root].Translation + forward * 2f + new Vector3(0f, -0.3f, 0f), 1f, joints);
        }

        /// <summary>The empty hand's follow through (before the release the hand follows the held item instead).</summary>
        public void ApplyFollowArm(Skeleton rig, Pose pose, in Matrix root, Matrix[] joints, CharacterController body, TwoBoneIk arm)
        {
            if (Phase != ThrowPhase.FollowThrough) return;
            rig.EvaluateJoints(pose, root, joints);
            var point = HandPoint(joints[arm.Root].Translation, body.Yaw, joints[arm.End].Translation);
            float weight = 1f - Ease(Math.Clamp((_t / FollowSeconds - 0.6f) / 0.4f, 0f, 1f));
            ReachPose.ApplyArm(rig, pose, root, joints, body, arm, point, Side, weight);
        }
    }
}
