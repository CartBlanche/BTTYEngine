using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    /// <summary>
    /// The feet of a body that is being held up and moved but cannot use its legs. Friction keeps each foot where it lies on the floor until the leg is
    /// stretched, then it is pulled along behind; the leg takes whatever shape reaches from the hip to there. No allocation.
    /// </summary>
    public sealed class DraggedFeet
    {
        Vector3 _left, _right;
        bool _down;

        /// <summary>Forgets where the feet lie; the next call takes them from the pose it is given.</summary>
        public void Reset() => _down = false;

        /// <param name="weight">0 leaves the pose, 1 puts the legs wholly to the dragged feet.</param>
        public void Apply(CharacterFigure f, in Matrix root, Func<float, float, float> heightAt, float weight)
        {
            f.Rig.EvaluateJoints(f.Pose, root, f.Scratch);
            if (!_down)
            {
                _left = f.Scratch[f.Rig.IndexOf("ankleL")].Translation;
                _right = f.Scratch[f.Rig.IndexOf("ankleR")].Translation;
                _down = true;
            }
            Drag(f, root, heightAt, weight, "L", ref _left);
            Drag(f, root, heightAt, weight, "R", ref _right);
        }

        static void Drag(CharacterFigure f, in Matrix root, Func<float, float, float> heightAt, float weight, string side, ref Vector3 foot)
        {
            bool left = side == "L";
            int hip = f.Rig.IndexOf(left ? "hipL" : "hipR"), knee = f.Rig.IndexOf(left ? "kneeL" : "kneeR"), ankle = f.Rig.IndexOf(left ? "ankleL" : "ankleR");
            f.Rig.EvaluateJoints(f.Pose, root, f.Scratch);
            var top = f.Scratch[hip].Translation;
            float length = (f.Rig.Joints[knee].Offset.Length() + f.Rig.Joints[ankle].Offset.Length()) * f.Scale * 0.998f;
            foot.Y = heightAt(foot.X, foot.Z) + f.AnkleRest * f.Scale;
            // As far along the floor as a straight leg allows from the hip; past that the foot slides.
            float drop = top.Y - foot.Y, reach = MathF.Sqrt(Math.Max(0f, length * length - drop * drop));
            float x = foot.X - top.X, z = foot.Z - top.Z, away = MathF.Sqrt(x * x + z * z);
            if (away > reach) { float k = reach / away; foot.X = top.X + x * k; foot.Z = top.Z + z * k; }
            var ahead = Vector3.Normalize(root.Backward);
            (left ? f.LegL : f.LegR).Solve(f.Pose, root, foot, top + ahead * 1.5f - Vector3.Up * 0.2f, weight, f.Scratch);
        }
    }
}
