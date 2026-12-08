using System;
using System.Collections.Generic;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    public enum BowState : byte { Idle, Drawing, Aimed, Loosed }

    /// <summary>
    /// Drawing and loosing a bow, held in the left hand: the arms rise, the right pulls the string to the cheek, a moment's aim, the release, the arms drop.
    /// The timing and arrow speed come from the bow's package; the game aims and makes the arrow. No allocation.
    /// </summary>
    public sealed class BowAction
    {
        public float DrawSeconds { get; set; } = 0.9f;
        public float HoldSeconds { get; set; } = 0.35f;
        public float ArrowSpeed { get; set; } = 30f;
        /// <summary>How far the body stands turned from the line of the shot, radians (the left shoulder leads).</summary>
        public float Stance { get; set; } = 0.9f;
        const float AfterSeconds = 0.5f;

        /// <summary>While set, a drawn bow is kept drawn; clearing it lets the string go.</summary>
        public bool Hold { get; set; }
        public BowState State { get; private set; }
        public bool Busy => State != BowState.Idle;
        float _time;

        /// <summary>0 to 1: how far the arms are up, and how far the string is pulled.</summary>
        public float Raise => State == BowState.Idle ? 0f : State == BowState.Drawing ? Ease(_time / (DrawSeconds * 0.4f))
            : State == BowState.Aimed ? 1f : 1f - Ease((_time - AfterSeconds * 0.5f) / (AfterSeconds * 0.5f));
        public float Draw => State == BowState.Drawing ? Ease((_time - DrawSeconds * 0.3f) / (DrawSeconds * 0.7f)) : State == BowState.Idle ? 0f : 1f;

        public void Configure(IReadOnlyDictionary<string, float> tuning)
        {
            if (tuning.TryGetValue("bow.drawSeconds", out float v)) DrawSeconds = v;
            if (tuning.TryGetValue("bow.holdSeconds", out v)) HoldSeconds = v;
            if (tuning.TryGetValue("arrow.speed", out v)) ArrowSpeed = v;
        }

        public bool Start()
        {
            if (Busy) return false;
            State = BowState.Drawing; _time = 0f;
            return true;
        }

        public void Reset() { State = BowState.Idle; _time = 0f; Hold = false; }

        /// <summary>One step; true on the step the string is let go.</summary>
        public bool Update(float dt)
        {
            if (!Busy) return false;
            _time += dt;
            if (State == BowState.Drawing && _time >= DrawSeconds) { State = BowState.Aimed; _time = 0f; }
            else if (State == BowState.Aimed && !Hold && _time >= HoldSeconds) { State = BowState.Loosed; _time = 0f; return true; }
            else if (State == BowState.Loosed && _time >= AfterSeconds) { State = BowState.Idle; _time = 0f; }
            return false;
        }

        /// <summary>The yaw to stand at to shoot at a point.</summary>
        public float StandYaw(Vector3 from, Vector3 mark) => MathF.Atan2(mark.X - from.X, mark.Z - from.Z) - Stance;

        /// <summary>The head turned back over the leading shoulder, to look along the arrow.</summary>
        public void ApplyBody(CharacterFigure f)
        {
            if (!Busy) return;
            int neck = f.Rig.IndexOf("neck");
            f.Pose.Rotations[neck] = Quaternion.Normalize(Quaternion.Concatenate(f.Pose.Rotations[neck], Quaternion.CreateFromAxisAngle(Vector3.UnitY, Stance * Raise)));
        }

        public void ApplyArms(CharacterFigure f, in Matrix root, CharacterController body, Vector3 mark)
        {
            if (!Busy) return;
            f.Rig.EvaluateJoints(f.Pose, root, f.Scratch);
            var shoulder = f.Scratch[f.ArmL.Root].Translation;
            var neck = f.Scratch[f.Rig.IndexOf("neck")].Translation;
            var along = Vector3.Normalize(mark - shoulder);
            var bow = shoulder + along * (f.ArmLength * 0.96f);
            var cheek = neck + along * 0.12f + Vector3.Up * 0.12f + body.Right * 0.08f;
            var pull = Vector3.Lerp(bow - along * 0.18f, cheek, Draw);
            if (State == BowState.Loosed) pull = cheek - along * (0.2f * Ease(_time / 0.12f));
            ReachPose.ApplyArm(f.Rig, f.Pose, root, f.Scratch, body, f.ArmL, bow, -1f, Raise);
            ReachPose.ApplyArm(f.Rig, f.Pose, root, f.Scratch, body, f.ArmR, pull, 1f, Raise);
        }

        static float Ease(float s) { s = Math.Clamp(s, 0f, 1f); return s * s * (3f - 2f * s); }
    }
}
