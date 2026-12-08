using System;
using BTTYEngine.Animation;
using BTTYEngine.Defs;
using BTTYEngine.Physics;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    /// <summary>Where a blow landed on a standing character, and what a strike does there.</summary>
    public static class HitResponse
    {
        /// <summary>The region whose bone is nearest the point, in the current pose. The character has one capsule; this tells the parts of it apart.</summary>
        public static BodyRegion Region(Skeleton rig, Matrix[] joints, Vector3 point)
        {
            var neck = joints[rig.IndexOf("neck")];
            var hips = joints[rig.IndexOf("hips")].Translation;
            var spine = joints[rig.IndexOf("spine")].Translation;
            var up = Vector3.Normalize(neck.Up);
            var best = BodyRegion.Head;
            float nearest = Distance(point, neck.Translation, neck.Translation + up * (0.7f * Vector3.Distance(spine, neck.Translation)));
            Try(BodyRegion.Torso, hips, neck.Translation);
            Limb(BodyRegion.Arm, "shoulderL", "elbowL", "handL"); Limb(BodyRegion.Arm, "shoulderR", "elbowR", "handR");
            Limb(BodyRegion.Leg, "hipL", "kneeL", "ankleL"); Limb(BodyRegion.Leg, "hipR", "kneeR", "ankleR");
            return best;

            void Limb(BodyRegion region, string a, string b, string c)
            {
                var middle = joints[rig.IndexOf(b)].Translation;
                Try(region, joints[rig.IndexOf(a)].Translation, middle);
                Try(region, middle, joints[rig.IndexOf(c)].Translation);
            }
            void Try(BodyRegion region, Vector3 a, Vector3 b)
            {
                float d = Distance(point, a, b);
                if (d < nearest) { nearest = d; best = region; }
            }
        }

        /// <summary>The region of the part carried by a joint: for a hit whose part is known exactly (an arrow), not guessed from a point.</summary>
        public static BodyRegion RegionOfJoint(Skeleton rig, int joint)
        {
            var name = rig.Joints[joint].Name;
            if (name == "neck") return BodyRegion.Head;
            if (name.StartsWith("shoulder", StringComparison.Ordinal) || name.StartsWith("elbow", StringComparison.Ordinal) || name.StartsWith("hand", StringComparison.Ordinal)) return BodyRegion.Arm;
            if (name.StartsWith("knee", StringComparison.Ordinal) || name.StartsWith("ankle", StringComparison.Ordinal) || name.StartsWith("hip", StringComparison.Ordinal) && name != "hips") return BodyRegion.Leg;
            return BodyRegion.Torso;
        }

        static float Distance(Vector3 p, Vector3 a, Vector3 b)
        {
            var ab = b - a;
            float t = Math.Clamp(Vector3.Dot(p - a, ab) / Math.Max(1e-6f, ab.LengthSquared()), 0f, 1f);
            return Vector3.Distance(p, a + ab * t);
        }

        /// <summary>
        /// The knock (a velocity, level, the way the thing was going) and the stun a strike gives a character of this mass: the same terms a blast reports,
        /// so both are played by the same reaction. False when it was too weak or does nothing there.
        /// </summary>
        public static bool Resolve(StrikeDef strike, BodyRegion region, float momentum, Vector3 direction, float targetMass, out Vector3 knock, out float stun)
        {
            knock = Vector3.Zero; stun = 0f;
            if (strike == null || momentum < strike.MinMomentum || targetMass <= 0f) return false;
            var effect = strike.For(region);
            if (effect.IsNone) return false;
            direction.Y = 0f;
            if (direction.LengthSquared() > 1e-8f) knock = Vector3.Normalize(direction) * (effect.Knock * BlastCoupler.KnockScale(targetMass));
            stun = effect.Stun;
            return true;
        }
    }

    /// <summary>
    /// A standing character's answer to a blow or a blast: the stumble (<see cref="BlastStumble"/>), and, if stunned, a dazed stand after it with the head down,
    /// swaying, one hand to the head. The game moves the character by <see cref="Velocity"/>.
    /// </summary>
    public sealed class HitReaction
    {
        public BlastStumble Stumble { get; } = new BlastStumble();
        public float StunLeft { get; private set; }
        public bool Stunned => StunLeft > 0f;
        public bool Active => Stunned || Stumble.Active;
        public Vector3 Velocity => Stumble.Velocity;
        /// <summary>0 to 1: how much of the dazed stand is on.</summary>
        public float Daze => Stunned ? Math.Min(Math.Clamp(_time / 0.35f, 0f, 1f), Math.Clamp(StunLeft / 0.5f, 0f, 1f)) : 0f;

        float _time, _side = 1f;

        /// <summary><paramref name="side"/>: which hand goes to the head (+1 right, -1 left), usually the side that was struck.</summary>
        public void Hit(Vector3 knock, float stun, float side = 1f)
        {
            Stumble.Hit(knock);
            if (stun <= 0f) return;
            if (!Stunned) { _time = 0f; _side = side < 0f ? -1f : 1f; }
            StunLeft = Math.Max(StunLeft, stun);
        }

        public void Update(float dt)
        {
            Stumble.Update(dt);
            if (!Stunned) return;
            _time += dt;
            StunLeft = Math.Max(0f, StunLeft - dt);
        }

        public void Reset() { Stumble.Reset(); StunLeft = 0f; _time = 0f; }

        /// <summary>The trunk and head. Call before the feet are placed.</summary>
        public void ApplyBody(CharacterFigure f, float yaw)
        {
            int neck = f.Rig.IndexOf("neck");
            Stumble.ApplyBody(f.Pose, f.Spine, neck, yaw);
            float w = Daze;
            if (w <= 0.001f) return;
            float sway = MathF.Sin(_time * 2.7f);
            Turn(f.Pose, f.Spine, Vector3.UnitX, 0.24f * w);
            Turn(f.Pose, f.Spine, Vector3.UnitZ, 0.09f * sway * w);
            Turn(f.Pose, neck, Vector3.UnitX, 0.4f * w);
            Turn(f.Pose, neck, Vector3.UnitZ, 0.12f * MathF.Sin(_time * 2.7f - 0.8f) * w);
            f.Pose.RootTranslation.Y -= 0.3f * w;
        }

        static void Turn(Pose pose, int joint, Vector3 axis, float angle) =>
            pose.Rotations[joint] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[joint], Quaternion.CreateFromAxisAngle(axis, angle)));

        /// <summary>The catching steps of the stumble. Call after the feet are placed.</summary>
        public void ApplyLegs(CharacterFigure f, in Matrix root, Func<float, float, float> ground, float dt) =>
            Stumble.ApplyLegs(f.Rig, f.Pose, root, f.Scratch, f.LegL, f.LegR, ground, f.AnkleRest * f.Scale, f.Scale, dt);

        /// <summary>The arms. Call last.</summary>
        public void ApplyArms(CharacterFigure f, in Matrix root)
        {
            Stumble.ApplyArms(f.Rig, f.Pose, root, f.Scratch, f.ArmL, f.ArmR);
            float w = Daze * (1f - Stumble.Weight);
            if (w <= 0.001f) return;
            var arm = _side > 0f ? f.ArmR : f.ArmL;
            f.Rig.EvaluateJoints(f.Pose, root, f.Scratch);
            var neck = f.Scratch[f.Rig.IndexOf("neck")];
            var right = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitX, root)) * _side;         // the character's right is -X
            var forward = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, root));
            var temple = neck.Translation + Vector3.Normalize(neck.Up) * 0.3f + right * 0.3f + forward * 0.12f;
            var pole = f.Scratch[arm.Root].Translation + right * 1.2f + forward * 0.4f - Vector3.Up * 0.6f;
            arm.Solve(f.Pose, root, temple, pole, w, f.Scratch);
        }
    }
}
