using System;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    public enum MovingPickupState : byte { Idle, Closing, CarryingOut, Aborting }

    public enum MovingPickupEvent : byte
    {
        None,
        /// <summary>The hand is at the item: take it now.</summary>
        Grab,
        /// <summary>The character stopped before getting there: carry on as a standing reach, or give up.</summary>
        Stopped,
    }

    /// <summary>
    /// Picking something up without stopping. The reach is timed by distance, not by a clock, so it fits a walk and a run: it grows as the item comes closer,
    /// the item is taken as it passes the hand, and the body straightens as it is left behind. How much the knees bend comes from the item's height, and the
    /// character slows only as much as it has to bend: a floor item is taken at half walking speed in a moving crouch, a waist-high one at full run. The
    /// player keeps steering throughout; steering away drops the reach. The game owns the item and the speed. No allocation.
    /// </summary>
    public sealed class MovingPickup
    {
        /// <summary>The item may be this far ahead along the way travelled, and this far to the side of it.</summary>
        public float MaxAhead { get; set; } = 2.8f;
        public float MaxAside { get; set; } = 1.25f;
        /// <summary>A press that comes a little late still counts while the item is no further behind than this.</summary>
        public float LateBehind { get; set; } = 0.35f;
        /// <summary>The hand takes the item when it is this far ahead of the body.</summary>
        public float GrabAhead { get; set; } = 0.45f;
        /// <summary>The reach gives up once the item is this far behind.</summary>
        public float PassSlack { get; set; } = 1.35f;
        /// <summary>The distance over which the reach grows, and the shortest time it may take (so a late press cannot snap).</summary>
        public float RampDistance { get; set; } = 1.2f;
        public float MinRiseSeconds { get; set; } = 0.2f;
        /// <summary>The body straightens over this distance, and never takes longer than this.</summary>
        public float FallDistance { get; set; } = 1.2f;
        public float MaxFallSeconds { get; set; } = 0.6f;
        public float AbortSeconds { get; set; } = 0.25f;
        /// <summary>The speed in a full crouch, as a share of walking speed, and how long the slowing takes to come and go.</summary>
        public float CrouchSpeedShare { get; set; } = 0.5f;
        public float SlowEaseSeconds { get; set; } = 0.25f;
        /// <summary>A crouch this deep or deeper (any floor item) slows all the way; shallower ones in proportion.</summary>
        public float FullSlowCrouch { get; set; } = 0.7f;
        /// <summary>Slower than this for <see cref="StopSeconds"/> counts as stopped.</summary>
        public float MinSpeed { get; set; } = 0.5f;
        public float StopSeconds { get; set; } = 0.15f;

        public MovingPickupState State { get; private set; }
        /// <summary>Reaching or straightening: another pick-up or a throw must wait.</summary>
        public bool Busy => State == MovingPickupState.Closing || State == MovingPickupState.CarryingOut;
        /// <summary>0 upright, 1 fully reached.</summary>
        public float Weight { get; private set; }
        public float Lean { get; private set; }
        public float Crouch { get; private set; }
        /// <summary>+1: the right hand reaches; -1: the left.</summary>
        public float Side { get; private set; } = 1f;
        /// <summary>0 to 1: how far to slow towards <see cref="CrouchSpeedShare"/> of walking speed (for <see cref="CharacterMove.SlowWeight"/>).</summary>
        public float Slow => _slow * Math.Min(1f, Crouch / FullSlowCrouch);

        float _raw, _ramp, _slow, _fall, _stopped;
        Vector2 _heading;

        // Where the item is against the way the character is going: distance along it and, signed, to its right.
        static void Measure(CharacterController body, Vector2 heading, Vector3 item, out float ahead, out float rightward)
        {
            var to = new Vector2(item.X - body.Position.X, item.Z - body.Position.Z);
            ahead = Vector2.Dot(to, heading);
            // Facing +Z (yaw 0) the right hand side is +X.
            rightward = to.X * heading.Y - to.Y * heading.X;
        }

        bool Travelling(CharacterController body, out Vector2 heading, out float speed)
        {
            heading = new Vector2(body.Velocity.X, body.Velocity.Z); speed = heading.Length();
            if (speed < MinSpeed) return false;
            heading /= speed;
            return true;
        }

        /// <summary>Whether the item can be taken without stopping. <paramref name="ahead"/> is how far along the way it is (to choose between several).</summary>
        public bool CanStart(CharacterController body, in ReachTarget target, out float ahead)
        {
            ahead = 0f;
            if (State == MovingPickupState.Closing || State == MovingPickupState.CarryingOut || target.TwoHanded || !body.Moving) return false;
            if (!Travelling(body, out var heading, out _)) return false;
            Measure(body, heading, target.Position, out ahead, out float rightward);
            return ahead >= -LateBehind && ahead <= MaxAhead && MathF.Abs(rightward) <= MaxAside;
        }

        public bool Start(CharacterController body, in ReachTarget target)
        {
            if (!CanStart(body, target, out float ahead)) return false;
            Travelling(body, out _heading, out _);
            Measure(body, _heading, target.Position, out _, out float rightward);
            Side = Hands.Choose(body.Handedness, rightward);
            ReachPose.Posture(target, out float lean, out float crouch); Lean = lean; Crouch = crouch;
            _ramp = Math.Clamp(ahead - GrabAhead, 0.05f, RampDistance);
            _raw = 0f; Weight = 0f; _stopped = 0f; _fall = 0f;
            State = MovingPickupState.Closing;
            return true;
        }

        /// <summary>Lets go of the reach, easing out.</summary>
        public void Abort() { if (State != MovingPickupState.Idle) State = MovingPickupState.Aborting; }

        /// <summary>Back to nothing at once (a reset, or the standing reach is taking over).</summary>
        public void Reset() { State = MovingPickupState.Idle; Weight = _raw = _slow = 0f; }

        /// <summary>
        /// One step. <paramref name="wantsToMove"/> is whether a direction is still asked for; <paramref name="gone"/> says the item can no longer be taken.
        /// </summary>
        public MovingPickupEvent Update(float dt, CharacterController body, in ReachTarget target, bool wantsToMove, bool gone)
        {
            float slowStep = SlowEaseSeconds > 0f ? dt / SlowEaseSeconds : 1f;
            _slow = Math.Clamp(_slow + (State == MovingPickupState.Closing ? slowStep : -slowStep), 0f, 1f);
            bool travelling = Travelling(body, out var heading, out float speed);
            switch (State)
            {
                case MovingPickupState.Closing:
                {
                    if (gone) { State = MovingPickupState.Aborting; return MovingPickupEvent.None; }
                    _stopped = travelling && wantsToMove ? 0f : _stopped + dt;
                    if (!wantsToMove || _stopped >= StopSeconds) return MovingPickupEvent.Stopped;
                    if (travelling) _heading = heading;
                    Measure(body, _heading, target.Position, out float ahead, out float rightward);
                    if (ahead < -PassSlack || ahead > MaxAhead + 0.5f || MathF.Abs(rightward) > MaxAside + 0.25f) { State = MovingPickupState.Aborting; return MovingPickupEvent.None; }
                    ReachPose.Posture(target, out float lean, out float crouch); Lean = lean; Crouch = crouch;
                    float want = Math.Clamp((GrabAhead + _ramp - ahead) / _ramp, 0f, 1f);
                    float rate = dt / MinRiseSeconds;
                    _raw += Math.Clamp(want - _raw, -rate, rate);
                    Weight = Ease(_raw);
                    if (ahead > GrabAhead || _raw < 0.999f) return MovingPickupEvent.None;
                    if (MathF.Abs(rightward) > MaxAside) { State = MovingPickupState.Aborting; return MovingPickupEvent.None; }      // steered wide of it
                    State = MovingPickupState.CarryingOut; _fall = 0f; Weight = 1f;
                    return MovingPickupEvent.Grab;
                }
                case MovingPickupState.CarryingOut:
                    _fall = Math.Min(1f, _fall + Math.Max(speed * dt / FallDistance, dt / MaxFallSeconds));
                    Weight = 1f - Ease(_fall);
                    if (_fall >= 1f) { State = MovingPickupState.Idle; Weight = 0f; }
                    return MovingPickupEvent.None;
                case MovingPickupState.Aborting:
                    Weight = Math.Max(0f, Weight - dt / AbortSeconds);
                    if (Weight <= 0f && _slow <= 0f) State = MovingPickupState.Idle;
                    return MovingPickupEvent.None;
                default:
                    return MovingPickupEvent.None;
            }
        }

        static float Ease(float s) => s * s * (3f - 2f * s);

        /// <summary>
        /// A taken thing's frame on its way up: from where it lay (kept relative to the character, so it travels with them) into the carried position, by
        /// 1 - <see cref="Weight"/>.
        /// </summary>
        public static Matrix Between(in Matrix from, in Matrix to, float t)
        {
            if (!from.Decompose(out var s0, out var r0, out var p0) || !to.Decompose(out var s1, out var r1, out var p1)) return to;
            return Matrix.CreateScale(Vector3.Lerp(s0, s1, t)) * Matrix.CreateFromQuaternion(Quaternion.Slerp(r0, r1, t)) * Matrix.CreateTranslation(Vector3.Lerp(p0, p1, t));
        }

        /// <summary>The lean and crouch, added to the walk or run. Call before the feet are placed.</summary>
        public void ApplyBody(Skeleton rig, Pose pose)
        {
            if (State == MovingPickupState.Idle || Weight <= 0.001f) return;
            ReachPose.ApplyBody(rig, pose, Lean * Weight, Crouch * Weight);
        }

        /// <summary>The reaching hand on <paramref name="grip"/> (the item, wherever it is now). Call after the feet are placed.</summary>
        public void ApplyArm(Skeleton rig, Pose pose, in Matrix root, Matrix[] joints, CharacterController body, TwoBoneIk armR, TwoBoneIk armL, Vector3 grip)
        {
            if (State == MovingPickupState.Idle || Weight <= 0.001f) return;
            ReachPose.ApplyArm(rig, pose, root, joints, body, Side > 0f ? armR : armL, grip, Side, Weight);
        }
    }
}
