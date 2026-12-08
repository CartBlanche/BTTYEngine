using System;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    /// <summary>The pose of reaching for something, shared by the standing reach and the pick-up on the move. No allocation.</summary>
    public static class ReachPose
    {
        /// <summary>
        /// How far to lean and bend the knees, from how high the item is against the shoulder: a table-height item needs the arm and a lean but no knee bend, a
        /// floor item needs both. <paramref name="lean"/> is radians, <paramref name="crouch"/> 0 to 1.
        /// </summary>
        public static void Posture(in ReachTarget target, out float lean, out float crouch)
        {
            float extra = Math.Max(0f, (target.ShoulderHeight - target.Height) - target.ArmLength * 0.8f);       // how much lower than a comfortable reach
            lean = Math.Clamp(extra / 0.9f, 0f, 1f) * (target.TwoHanded ? 0.85f : 0.75f);
            crouch = Math.Clamp((extra - 0.5f) / 0.8f, 0f, 1f);
        }

        /// <summary>
        /// Adds a lean of the spine and a bend of the knees (both already scaled by how far the reach has got) to whatever the pose is doing. The head stays
        /// looking at the item and the body drops with the knees.
        /// </summary>
        public static void ApplyBody(Skeleton rig, Pose pose, float lean, float crouch)
        {
            Bend(rig, pose, "spine", lean); Bend(rig, pose, "neck", -lean * 0.55f);
            if (crouch <= 0.001f) return;
            Bend(rig, pose, "hipL", -0.80f * crouch); Bend(rig, pose, "kneeL", 1.55f * crouch); Bend(rig, pose, "ankleL", -0.75f * crouch);
            Bend(rig, pose, "hipR", -0.80f * crouch); Bend(rig, pose, "kneeR", 1.55f * crouch); Bend(rig, pose, "ankleR", -0.75f * crouch);
            pose.RootTranslation += new Vector3(0, -1.2f * crouch, 0);
        }

        static void Bend(Skeleton rig, Pose pose, string joint, float angle)
        {
            int j = rig.IndexOf(joint);
            pose.Rotations[j] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[j], Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle)));
        }

        /// <summary>Puts a hand on <paramref name="grip"/>. <paramref name="side"/> is +1 for the right arm, -1 for the left.</summary>
        public static void ApplyArm(Skeleton rig, Pose pose, in Matrix root, Matrix[] joints, CharacterController body, TwoBoneIk arm, Vector3 grip, float side, float weight)
        {
            var right = new Vector3(MathF.Cos(body.Yaw), 0f, -MathF.Sin(body.Yaw));
            rig.EvaluateJoints(pose, root, joints);
            var shoulder = joints[arm.Root].Translation;
            arm.Solve(pose, root, grip, shoulder + right * side * 0.45f + new Vector3(0f, -0.3f, 0f) - body.Forward * 0.15f, weight, joints);
        }
    }
}
