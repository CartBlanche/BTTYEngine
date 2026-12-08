using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    public enum StumbleKind : byte { None, Light, Hard }

    /// <summary>
    /// A character knocked by a blast who stays on their feet. <see cref="Hit"/> takes the knock the blast reports and picks nothing, a light stagger or a hard stumble.
    /// While it lasts the body is carried by <see cref="Velocity"/> (the game moves the character, so walls and ledges still count), the trunk leans the way it is
    /// thrown, the free arms fly out and the feet take catching steps: a planted foot stays where it is until the other has landed. <see cref="Control"/> is how much
    /// say the player has. Nothing happens to the pose when it is not active. The tuning comes from the reaction package's numbers (<see cref="Apply"/>).
    /// </summary>
    public sealed class BlastStumble
    {
        /// <summary>Knock speed (world units a second) that starts a stagger, and that makes it a hard stumble.</summary>
        public float LightSpeed { get; set; } = 0.6f;
        public float HardSpeed { get; set; } = 3f;
        public float LightSeconds { get; set; } = 0.55f;
        public float HardSeconds { get; set; } = 1.1f;
        /// <summary>The player's say during a light stagger (a hard stumble gives none until it eases off).</summary>
        public float LightControl { get; set; } = 0.5f;
        /// <summary>Lean of the trunk in a hard stumble, radians.</summary>
        public float Lean { get; set; } = 0.42f;
        /// <summary>How far the knees give in a hard stumble, rig units.</summary>
        public float Crouch { get; set; } = 0.35f;
        /// <summary>A catching step: how far a foot may be left behind before it moves, how long the step takes and how high it lifts (world units, seconds).</summary>
        public float StepTrigger { get; set; } = 0.25f;
        public float StepSeconds { get; set; } = 0.15f;
        public float StepLift { get; set; } = 0.18f;

        public StumbleKind Kind { get; private set; }
        public bool Active => Kind != StumbleKind.None;

        Vector3 _knock;                 // level, as given
        float _time, _duration;
        bool _feetSet;
        Vector3 _footL, _footR, _from, _to;
        int _swing = -1;                // which foot is in the air: 0 left, 1 right
        float _swingTime;

        /// <summary>Takes the tuning from a package's numbers; keys that are missing keep their value.</summary>
        public void Apply(IReadOnlyDictionary<string, float> p)
        {
            if (p == null) return;
            if (p.TryGetValue("lightSpeed", out var v)) LightSpeed = v;
            if (p.TryGetValue("hardSpeed", out v)) HardSpeed = v;
            if (p.TryGetValue("lightSeconds", out v)) LightSeconds = v;
            if (p.TryGetValue("hardSeconds", out v)) HardSeconds = v;
            if (p.TryGetValue("lightControl", out v)) LightControl = v;
            if (p.TryGetValue("lean", out v)) Lean = v;
            if (p.TryGetValue("crouch", out v)) Crouch = v;
            if (p.TryGetValue("stepTrigger", out v)) StepTrigger = v;
            if (p.TryGetValue("stepSeconds", out v)) StepSeconds = v;
            if (p.TryGetValue("stepLift", out v)) StepLift = v;
        }

        /// <summary>A knock has arrived. Returns what it started: nothing if it is too weak, or weaker than the one still playing.</summary>
        public StumbleKind Hit(Vector3 knock)
        {
            knock.Y = 0f;
            float speed = knock.Length();
            var kind = speed >= HardSpeed ? StumbleKind.Hard : speed >= LightSpeed ? StumbleKind.Light : StumbleKind.None;
            if (kind == StumbleKind.None || (Active && speed <= Velocity.Length())) return StumbleKind.None;
            if (!Active) { _feetSet = false; _swing = -1; }       // a new hit during one keeps the feet where they are
            Kind = kind; _knock = knock; _time = 0f;
            _duration = kind == StumbleKind.Hard ? HardSeconds : LightSeconds;
            return kind;
        }

        public void Update(float dt)
        {
            if (!Active) return;
            _time += dt;
            if (_time >= _duration) Reset();
        }

        public void Reset() { Kind = StumbleKind.None; _knock = Vector3.Zero; _time = _duration = 0f; _feetSet = false; _swing = -1; }

        float Progress => _duration > 0f ? Math.Clamp(_time / _duration, 0f, 1f) : 1f;

        /// <summary>The level velocity the stumble carries the body at: the knock, slowing to a stop (it travels knock speed x seconds / 3 in all).</summary>
        public Vector3 Velocity
        {
            get
            {
                if (!Active) return Vector3.Zero;
                float left = 1f - Progress;
                return _knock * (left * left);
            }
        }

        /// <summary>0 to 1: quickly in, held, then eased out over the last part.</summary>
        public float Weight
        {
            get
            {
                if (!Active) return 0f;
                float w = Math.Min(Math.Clamp(_time / 0.08f, 0f, 1f), Math.Clamp((1f - Progress) / 0.45f, 0f, 1f));
                return w * w * (3f - 2f * w);
            }
        }

        // The lean and the arms are smaller in a light stagger.
        float Amount => Weight * (Kind == StumbleKind.Hard ? 1f : 0.45f);

        /// <summary>1 is full control. It comes back over the last third.</summary>
        public float Control
        {
            get
            {
                if (!Active) return 1f;
                float held = Kind == StumbleKind.Hard ? 0f : LightControl;
                return MathHelper.Lerp(held, 1f, Math.Clamp((Progress - 0.67f) / 0.33f, 0f, 1f));
            }
        }

        /// <summary>Leans the trunk the way the body is thrown, the head a little the other way, and gives at the knees. Call before the legs are placed.</summary>
        public void ApplyBody(Pose pose, int spine, int neck, float yaw)
        {
            float a = Amount; if (a <= 0.001f) return;
            var dir = Vector3.Normalize(_knock);
            float ahead = dir.X * MathF.Sin(yaw) + dir.Z * MathF.Cos(yaw), side = dir.X * MathF.Cos(yaw) - dir.Z * MathF.Sin(yaw);
            var lean = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, Lean * ahead * a), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.65f * Lean * side * a));
            if (spine >= 0) pose.Rotations[spine] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[spine], lean));
            if (neck >= 0) pose.Rotations[neck] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[neck], Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.5f * Lean * ahead * a)));
            pose.RootTranslation.Y -= Crouch * a;
        }

        /// <summary>
        /// Where the feet are, given where they would be under the body now. A planted foot does not move; when one is left more than <see cref="StepTrigger"/> behind
        /// (the worse of the two) it steps to where the body is heading. One foot steps at a time.
        /// </summary>
        public void UpdateFeet(float dt, Vector3 homeL, Vector3 homeR, out Vector3 footL, out Vector3 footR)
        {
            if (!_feetSet) { _footL = homeL; _footR = homeR; _feetSet = true; _swing = -1; }
            if (_swing < 0)
            {
                float l = Behind(_footL, homeL), r = Behind(_footR, homeR);
                if (Math.Max(l, r) > StepTrigger)
                {
                    _swing = l >= r ? 0 : 1;
                    _from = _swing == 0 ? _footL : _footR;
                    _swingTime = 0f;
                }
            }
            footL = _footL; footR = _footR;
            if (_swing < 0) return;
            _swingTime += dt;
            float t = StepSeconds > 0f ? Math.Min(1f, _swingTime / StepSeconds) : 1f;
            _to = (_swing == 0 ? homeL : homeR) + Velocity * (StepSeconds * (1f - t));       // aim where the body will be when it lands
            var at = Vector3.Lerp(_from, _to, t * t * (3f - 2f * t));
            var shown = at + new Vector3(0f, StepLift * MathF.Sin(MathF.PI * t), 0f);
            if (_swing == 0) { footL = shown; if (t >= 1f) { _footL = at; _swing = -1; } }
            else { footR = shown; if (t >= 1f) { _footR = at; _swing = -1; } }
        }

        static float Behind(Vector3 foot, Vector3 home) => MathF.Sqrt((foot.X - home.X) * (foot.X - home.X) + (foot.Z - home.Z) * (foot.Z - home.Z));

        /// <summary>
        /// Places the feet with the leg solvers, on the ground the game reports, dropping the body if a foot is out of reach. <paramref name="ground"/> gives the
        /// height at x, z (pass a cached delegate); <paramref name="ankleHeight"/> is the ankle above the sole in world units and <paramref name="scale"/> the
        /// root's rig-to-world scale. <paramref name="joints"/> is scratch, one matrix per joint.
        /// </summary>
        public void ApplyLegs(Skeleton rig, Pose pose, in Matrix root, Matrix[] joints, TwoBoneIk legL, TwoBoneIk legR, Func<float, float, float> ground, float ankleHeight, float scale, float dt)
        {
            if (!Active) return;
            rig.EvaluateJoints(pose, root, joints);
            Vector3 homeL = joints[legL.End].Translation, homeR = joints[legR.End].Translation;
            // The home is under the hip, whatever the walk or idle was doing with the foot.
            homeL.Y = ground(homeL.X, homeL.Z) + ankleHeight; homeR.Y = ground(homeR.X, homeR.Z) + ankleHeight;
            UpdateFeet(dt, homeL, homeR, out var footL, out var footR);
            footL.Y = Math.Max(footL.Y, ground(footL.X, footL.Z) + ankleHeight);
            footR.Y = Math.Max(footR.Y, ground(footR.X, footR.Z) + ankleHeight);
            float w = Math.Clamp((1f - Progress) / 0.2f, 0f, 1f);          // full while it lasts, handed back to the pose at the very end
            float drop = Math.Max(legL.DropNeeded(pose, root, footL, joints), legR.DropNeeded(pose, root, footR, joints));
            pose.RootTranslation.Y -= Math.Min(drop * w / scale, 1.2f);
            Solve(legL, pose, root, footL, w, joints);
            Solve(legR, pose, root, footR, w, joints);
        }

        static void Solve(TwoBoneIk leg, Pose pose, in Matrix root, Vector3 foot, float weight, Matrix[] joints)
        {
            var forward = Vector3.TransformNormal(Vector3.UnitZ, root); forward.Y = 0f;
            if (forward.LengthSquared() > 1e-8f) forward.Normalize();
            var pole = (joints[leg.Root].Translation + foot) * 0.5f + forward;          // knees point forwards
            leg.Solve(pose, root, foot, pole, weight, joints);
        }

        /// <summary>Flings the free hands out to the sides and up, trailing behind the way the body goes. Call after the rest of the pose is final.</summary>
        public void ApplyArms(Skeleton rig, Pose pose, in Matrix root, Matrix[] joints, TwoBoneIk armL, TwoBoneIk armR, bool leftFree = true, bool rightFree = true)
        {
            float a = Amount; if (a <= 0.001f) return;
            var right = Vector3.TransformNormal(-Vector3.UnitX, root); right.Y = 0f;       // the character's right is -X
            if (right.LengthSquared() < 1e-8f) return;
            right.Normalize();
            var dir = Vector3.Normalize(_knock);
            for (int s = 0; s < 2; s++)
            {
                bool left = s == 0;
                if (left ? !leftFree : !rightFree) continue;
                var arm = left ? armL : armR;
                rig.EvaluateJoints(pose, root, joints);
                var shoulder = joints[arm.Root].Translation;
                float length = Vector3.Distance(shoulder, joints[arm.Mid].Translation) + Vector3.Distance(joints[arm.Mid].Translation, joints[arm.End].Translation);
                float sign = left ? -1f : 1f, wave = MathF.Sin(_time * 14f + (left ? 0f : MathF.PI)) * 0.12f;
                var target = shoulder + (right * (sign * 0.65f) + new Vector3(0f, 0.25f + wave, 0f) - dir * 0.45f) * length;
                var pole = shoulder + right * (sign * length) - new Vector3(0f, length * 0.5f, 0f);
                arm.Solve(pose, root, target, pole, a, joints);
            }
        }
    }
}
