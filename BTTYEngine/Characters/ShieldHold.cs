using System;
using System.Collections.Generic;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    public enum ShieldState : byte { Idle, Closing, Held }

    /// <summary>
    /// One character taking a stunned one as a shield (Design_HumanShield.md). The holder steps in, the captive is turned to face away, and from then on the
    /// captive follows the holder: the holder's free arm locks across their chest, the gun hand goes beside their head, and the captive hangs on to the arm and
    /// struggles. Who may be taken is the captive's package (capability "interact.shield"), and what a release does is the game's; this places and poses the pair. No allocation after construction.
    /// </summary>
    public sealed class ShieldHold
    {
        /// <summary>How near the captive must be to be taken.</summary>
        public float Reach { get; set; } = 2.4f;
        public float CloseSeconds { get; set; } = 0.45f;
        /// <summary>Where the captive's feet are from the holder's: forward, and to the side away from the gun.</summary>
        public float Ahead { get; set; } = 0.52f;
        public float Aside { get; set; } = 0.16f;
        /// <summary>0 hangs still; 1 fights.</summary>
        public float Struggle { get; set; } = 1f;

        /// <summary>Walking speed with a captive, as a share of normal, and how fast the pair turns (radians per second).</summary>
        public float Pace { get; set; } = 0.5f;
        public float TurnRate { get; set; } = 3f;

        /// <summary>The captive has died in the grip, and how far they have sagged into it, 0 to 1.</summary>
        public bool CaptiveDead { get; private set; }
        public float Limp => CaptiveDead ? Ease(Math.Clamp((Time - _diedAt) / 0.55f, 0f, 1f)) : 0f;

        public ShieldState State { get; private set; }
        public bool Busy => State != ShieldState.Idle;
        /// <summary>0 to 1: how far the hold has closed.</summary>
        public float Weight { get; private set; }
        /// <summary>Which hand has the gun: +1 right, -1 left. The other goes across the captive's chest.</summary>
        public float GunSide { get; private set; } = -1f;
        /// <summary>How the pair actually moved over the last step while held (a wall may have stopped what was asked), and whether that is walking.</summary>
        public Vector3 Velocity { get; private set; }
        public bool Moving => Velocity.X * Velocity.X + Velocity.Z * Velocity.Z > 0.04f;
        /// <summary>Seconds since the grab began.</summary>
        public float Time { get; private set; }

        float _fromYaw, _goodYaw, _diedAt;
        readonly DraggedFeet _feet = new DraggedFeet();
        Vector3 _fromPosition, _good;

        /// <summary>Takes the tuning from the captive's package ("hold.reach" and the rest); anything not given keeps its value.</summary>
        public void Configure(IReadOnlyDictionary<string, float> tuning)
        {
            if (tuning.TryGetValue("hold.reach", out float v)) Reach = v;
            if (tuning.TryGetValue("hold.closeSeconds", out v)) CloseSeconds = v;
            if (tuning.TryGetValue("hold.ahead", out v)) Ahead = v;
            if (tuning.TryGetValue("hold.aside", out v)) Aside = v;
            if (tuning.TryGetValue("hold.struggle", out v)) Struggle = v;
            if (tuning.TryGetValue("hold.pace", out v)) Pace = v;
            if (tuning.TryGetValue("hold.turnRate", out v)) TurnRate = v;
        }

        public bool CanStart(CharacterController holder, CharacterController captive) =>
            !Busy && Vector2.Distance(new Vector2(holder.Position.X, holder.Position.Z), new Vector2(captive.Position.X, captive.Position.Z)) <= Reach;

        public bool Start(CharacterController holder, CharacterController captive, float gunSide = -1f)
        {
            if (!CanStart(holder, captive)) return false;
            State = ShieldState.Closing; Weight = 0f; Time = 0f; GunSide = gunSide < 0f ? -1f : 1f;
            _fromYaw = captive.Yaw; _fromPosition = captive.Position;
            return true;
        }

        /// <summary>Lets go at once. What happens to the captive (a shove, a fall) is the game's.</summary>
        public void Release() { State = ShieldState.Idle; Weight = 0f; Time = 0f; Velocity = Vector3.Zero; CaptiveDead = false; _feet.Reset(); }

        /// <summary>The captive dies where they are held: a jerk, then dead weight. The holder keeps them up until the game lets go.</summary>
        public void Kill() { if (Busy && !CaptiveDead) { CaptiveDead = true; _diedAt = Time; } }

        /// <summary>Where the captive belongs, from where the holder is and faces.</summary>
        public Vector3 CaptivePlace(CharacterController holder) => holder.Position + holder.Forward * Ahead - holder.Right * (GunSide * Aside);

        /// <summary>One step: the holder steps in while the captive is turned and drawn back against them; afterwards the captive follows. Walls count for both.</summary>
        public void Update(float dt, CharacterController holder, CharacterController captive)
        {
            if (!Busy) return;
            Time += dt;
            if (State == ShieldState.Closing)
            {
                float yaw = MathF.Atan2(captive.Position.X - holder.Position.X, captive.Position.Z - holder.Position.Z);
                Weight = Ease(Math.Min(1f, Time / CloseSeconds));
                if (Weight < 0.5f) holder.TurnTowards(yaw, 12f, dt);
                // The holder closes the gap; what is left of it the captive is drawn back over.
                var gap = captive.Position - CaptivePlace(holder); gap.Y = 0f;
                holder.Carry(gap * Math.Min(1f, dt / Math.Max(dt, CloseSeconds - Time)) * 0.6f, Voxel.SIZE);
                var to = CaptivePlace(holder);
                var at = Vector3.Lerp(_fromPosition, to, Weight);
                captive.Position = new Vector3(at.X, captive.Position.Y, at.Z);
                captive.Yaw = _fromYaw + MathHelper.WrapAngle(holder.Yaw - _fromYaw) * Weight;
                if (Time >= CloseSeconds) { State = ShieldState.Held; Weight = 1f; _good = holder.Position; _goodYaw = holder.Yaw; }
                return;
            }
            var before = _good;
            KeepClear(holder);
            Velocity = dt > 0f ? new Vector3((holder.Position.X - before.X) / dt, 0f, (holder.Position.Z - before.Z) / dt) : Vector3.Zero;
            var place = CaptivePlace(holder);
            captive.Position = new Vector3(place.X, captive.Position.Y, place.Z);
            captive.Yaw = holder.Yaw;
        }

        /// <summary>
        /// The holder's walk while holding: slow, never running, and facing apart from the way they go. Turns them (<paramref name="faceAt"/> if given;
        /// otherwise the way of travel, except that walking backwards keeps the facing) and returns the move to give <see cref="CharacterController.Walk"/>.
        /// </summary>
        public CharacterMove Steer(CharacterController holder, Vector2 direction, Vector3? faceAt, float dt)
        {
            if (State != ShieldState.Held) return new CharacterMove();
            if (faceAt.HasValue)
            {
                var to = faceAt.Value - holder.Position;
                if (to.X * to.X + to.Z * to.Z > 0.04f) holder.TurnTowards(MathF.Atan2(to.X, to.Z), TurnRate, dt);
            }
            else if (direction != Vector2.Zero && Vector2.Dot(Vector2.Normalize(direction), new Vector2(holder.Forward.X, holder.Forward.Z)) > -0.25f)
                holder.TurnTowards(MathF.Atan2(direction.X, direction.Y), TurnRate, dt);
            // An aim straight ahead tells the walk not to turn the body towards where it is going.
            return new CharacterMove { Direction = direction, Pace = Pace, AimAt = holder.Position + holder.Forward * 1000f };      // far, so a side step does not swing it
        }

        // The captive goes where the holder's step or turn puts them, so that has to be somewhere to stand: each axis of the step alone, else none of it.
        void KeepClear(CharacterController holder)
        {
            if (!holder.CanStand(CaptivePlace(holder)))
            {
                var wanted = holder.Position;
                holder.Position = new Vector3(wanted.X, wanted.Y, _good.Z);
                if (!holder.CanStand(CaptivePlace(holder)))
                {
                    holder.Position = new Vector3(_good.X, wanted.Y, wanted.Z);
                    if (!holder.CanStand(CaptivePlace(holder))) { holder.Position = new Vector3(_good.X, wanted.Y, _good.Z); holder.Yaw = _goodYaw; }
                }
            }
            _good = holder.Position; _goodYaw = holder.Yaw;
        }

        static float Ease(float s) => s * s * (3f - 2f * s);

        // Two waves that do not line up, so the fight does not look like a clock.
        float Fight(float speed, float offset) =>
            Struggle * Weight * (1f - Limp) * Math.Clamp((Time - CloseSeconds) / 0.4f, 0f, 1f) * (0.65f * MathF.Sin(Time * speed + offset) + 0.35f * MathF.Sin(Time * speed * 1.7f + offset * 2f));

        /// <summary>The captive's trunk and head: pulled back off balance, twisting. Call before their feet are placed.</summary>
        public void ApplyCaptiveBody(CharacterFigure f)
        {
            if (!Busy) return;
            int neck = f.Rig.IndexOf("neck");
            Turn(f.Pose, f.Spine, Vector3.UnitX, -0.2f * Weight);
            Turn(f.Pose, f.Spine, Vector3.UnitY, 0.16f * Fight(7.3f, 0f));
            Turn(f.Pose, f.Spine, Vector3.UnitZ, 0.08f * Fight(5.1f, 1.7f));
            Turn(f.Pose, neck, Vector3.UnitY, 0.22f * Fight(9.4f, 2.6f));
            Turn(f.Pose, neck, Vector3.UnitZ, 0.12f * GunSide * Weight);        // the head tipped away from the gun
            Turn(f.Pose, f.Rig.IndexOf("hipL"), Vector3.UnitX, -0.25f * Math.Max(0f, Fight(6.2f, 0.4f)));
            Turn(f.Pose, f.Rig.IndexOf("kneeL"), Vector3.UnitX, 0.5f * Math.Max(0f, Fight(6.2f, 0.4f)));
            f.Pose.RootTranslation.Y -= 0.35f * Weight;
            if (!CaptiveDead) return;
            // The blow jerks them, then the head drops, the trunk folds and the weight sags. The legs are left to the dragged feet.
            float jerk = MathF.Sin(MathF.PI * Math.Clamp((Time - _diedAt) / 0.18f, 0f, 1f)), limp = Limp;
            Turn(f.Pose, f.Spine, Vector3.UnitX, -0.3f * jerk + 0.45f * limp);
            Turn(f.Pose, neck, Vector3.UnitX, -0.35f * jerk + 0.85f * limp);
            f.Pose.RootTranslation.Y -= 0.65f * limp;
        }

        /// <summary>Once the captive is dead their feet lie where they are on the floor and drag. Call after their feet are otherwise placed.</summary>
        public void ApplyCaptiveFeet(CharacterFigure captive, in Matrix root, Func<float, float, float> heightAt)
        {
            if (CaptiveDead) _feet.Apply(captive, root, heightAt, Limp);
            else _feet.Reset();
        }

        static void Turn(Pose pose, int joint, Vector3 axis, float angle) =>
            pose.Rotations[joint] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[joint], Quaternion.CreateFromAxisAngle(axis, angle)));

        /// <summary>Where the holder's free hand locks on: across the front of the captive's chest. Needs the captive's joints for this step.</summary>
        public Vector3 ChestPoint(CharacterController holder, CharacterFigure captive, Matrix[] captiveJoints)
        {
            var spine = captiveJoints[captive.Spine].Translation; var neck = captiveJoints[captive.Rig.IndexOf("neck")].Translation;
            return Vector3.Lerp(spine, neck, 0.7f) + holder.Forward * 0.3f + holder.Right * (GunSide * 0.14f);
        }

        /// <summary>Where the gun hand goes, beside the captive's head, and the way the barrel points (at the head).</summary>
        public Vector3 GunPoint(CharacterController holder, CharacterFigure captive, Matrix[] captiveJoints, out Vector3 aim)
        {
            var neck = captiveJoints[captive.Rig.IndexOf("neck")];
            var head = neck.Translation + Vector3.Normalize(neck.Up) * 0.3f;
            // Forward of the captive's head, so the back of the gun stays clear of the holder's own.
            var at = head + holder.Right * (GunSide * 0.72f) + holder.Forward * 0.32f - Vector3.Up * 0.08f;
            aim = Vector3.Normalize(head + holder.Forward * 0.16f + Vector3.Up * 0.05f - at);
            return at;
        }

        /// <summary>The holder's two arms. Call after the holder's pose is otherwise final.</summary>
        public void ApplyHolderArms(CharacterFigure holder, in Matrix root, CharacterController body, CharacterFigure captive, Matrix[] captiveJoints)
        {
            if (!Busy) return;
            float free = -GunSide;
            ReachPose.ApplyArm(holder.Rig, holder.Pose, root, holder.Scratch, body, free > 0f ? holder.ArmR : holder.ArmL, ChestPoint(body, captive, captiveJoints), free, Weight);
            var gun = GunPoint(body, captive, captiveJoints, out _);
            ReachPose.ApplyArm(holder.Rig, holder.Pose, root, holder.Scratch, body, GunSide > 0f ? holder.ArmR : holder.ArmL, gun, GunSide, Weight);
        }

        /// <summary>The captive's hands, hanging on to the arm across them and tugging at it. Call after their feet are placed.</summary>
        public void ApplyCaptiveArms(CharacterFigure captive, in Matrix root, CharacterController body, CharacterController holder)
        {
            if (!Busy) return;
            float grip = Weight * (1f - Limp);        // dead hands let go and hang
            if (grip <= 0.001f) return;
            captive.Rig.EvaluateJoints(captive.Pose, root, captive.Scratch);
            var spine = captive.Scratch[captive.Spine].Translation; var neck = captive.Scratch[captive.Rig.IndexOf("neck")].Translation;
            var arm = Vector3.Lerp(spine, neck, 0.68f) + holder.Forward * 0.36f;
            float tug = 0.07f * Fight(11f, 0.9f);
            var down = Vector3.Up * tug;
            ReachPose.ApplyArm(captive.Rig, captive.Pose, root, captive.Scratch, body, captive.ArmR, arm + holder.Right * 0.22f + down, 1f, grip);
            ReachPose.ApplyArm(captive.Rig, captive.Pose, root, captive.Scratch, body, captive.ArmL, arm - holder.Right * 0.1f - down, -1f, grip);
        }
    }
}
