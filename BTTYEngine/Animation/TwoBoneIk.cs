using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Analytic two-bone inverse kinematics for a limb: a root joint (hip, shoulder), a middle joint (knee, elbow) and an end joint (ankle, wrist).
    /// Given a world-space target it bends the limb so the end joint lands on it, choosing the bend direction from a pole point (where the knee or elbow
    /// should point). If the target is out of reach the limb straightens towards it. Bone lengths never change. It writes the root and middle joints'
    /// local rotations into the pose and allocates nothing (pass in reusable matrices).
    /// </summary>
    public sealed class TwoBoneIk
    {
        public int Root { get; }
        public int Mid { get; }
        public int End { get; }
        readonly Skeleton _rig;

        public TwoBoneIk(Skeleton rig, string root, string mid, string end)
        {
            _rig = rig; Root = rig.IndexOf(root); Mid = rig.IndexOf(mid); End = rig.IndexOf(end);
            if (Root < 0 || Mid < 0 || End < 0) throw new ArgumentException($"A joint of the chain {root}, {mid}, {end} is missing");
            if (rig.Joints[Mid].Parent != Root || rig.Joints[End].Parent != Mid) throw new ArgumentException($"{root} > {mid} > {end} is not a parent-child chain");
        }

        /// <summary>
        /// Moves the end joint to <paramref name="target"/> (world space) with the bend towards <paramref name="pole"/>, blended in by <paramref name="weight"/>
        /// (0 leaves the pose alone, 1 solves fully). Returns false if the limb was already out of reach or the target equals the root joint.
        /// <paramref name="joints"/> is scratch space with one matrix per joint.
        /// </summary>
        public bool Solve(Pose pose, in Matrix root, Vector3 target, Vector3? pole, float weight, Matrix[] joints, bool respectLimits = true)
        {
            if (weight <= 0f) return true;
            _rig.EvaluateJoints(pose, root, joints);
            Vector3 a = joints[Root].Translation, b = joints[Mid].Translation, c = joints[End].Translation;
            float l1 = Vector3.Distance(a, b), l2 = Vector3.Distance(b, c);
            if (l1 < 1e-5f || l2 < 1e-5f) return false;

            var toTarget = target - a;
            float dist = toTarget.Length();
            if (dist < 1e-5f) return false;
            var dir = toTarget / dist;
            bool reachable = dist <= l1 + l2 - 1e-4f && dist >= MathF.Abs(l1 - l2) + 1e-4f;
            float d = Math.Clamp(dist, MathF.Abs(l1 - l2) + 1e-4f, l1 + l2 - 1e-4f);

            // The bend direction: perpendicular to the reach line, towards the pole (or where the limb already bends).
            Vector3 bend = (pole.HasValue ? pole.Value - a : b - a);
            bend -= dir * Vector3.Dot(bend, dir);
            if (bend.LengthSquared() < 1e-8f)
            {
                bend = (b - a) - dir * Vector3.Dot(b - a, dir);
                if (bend.LengthSquared() < 1e-8f) bend = Math.Abs(dir.Y) < 0.9f ? Vector3.Cross(dir, Vector3.UnitY) : Vector3.Cross(dir, Vector3.UnitX);
            }
            bend.Normalize();

            float cosA = Math.Clamp((l1 * l1 + d * d - l2 * l2) / (2f * l1 * d), -1f, 1f);
            float sinA = MathF.Sqrt(1f - cosA * cosA);
            Vector3 newB = a + dir * (l1 * cosA) + bend * (l1 * sinA);

            var origR = pose.Rotations[Root]; var origM = pose.Rotations[Mid];
            Quaternion bestR = origR, bestM = origM; float bestErr = float.MaxValue;
            var lr = _rig.Joints[Root].Limits; var lm = _rig.Joints[Mid].Limits;
            // Candidate 0 turns the upper bone by the shortest arc. A real elbow or knee only bends about one axis, so the upper bone usually also has
            // to twist until that axis lines up with the plane the limb bends in; candidates 1 and 2 add that twist, either way round. The best
            // result inside the joint limits wins, and the plain version is kept whenever it already reaches the target.
            for (int cand = 0; cand < 3; cand++)
            {
                pose.Rotations[Root] = origR; pose.Rotations[Mid] = origM;
                _rig.EvaluateJoints(pose, root, joints);
                Rotate(pose, joints, Root, a, b, newB);
                _rig.EvaluateJoints(pose, root, joints);
                Vector3 midNow = joints[Mid].Translation;
                var lowerDir = Vector3.Normalize(target - midNow);
                if (cand > 0)
                {
                    var upper = Vector3.Normalize(midNow - joints[Root].Translation);
                    var n = Vector3.Cross(upper, lowerDir);
                    if (n.LengthSquared() < 1e-8f) continue;                          // limb is straight: no bend plane to align to
                    n.Normalize(); if (cand == 2) n = -n;
                    var xw = Vector3.TransformNormal(Vector3.UnitX, joints[Root]);       // the middle joint bends about the root joint's X axis
                    xw -= upper * Vector3.Dot(xw, upper);
                    if (xw.LengthSquared() > 1e-8f)
                    {
                        xw.Normalize();
                        float phi = MathF.Atan2(Vector3.Dot(upper, Vector3.Cross(xw, n)), Vector3.Dot(xw, n));
                        ApplyWorldDelta(pose, joints, Root, Quaternion.CreateFromAxisAngle(upper, phi));
                        _rig.EvaluateJoints(pose, root, joints);
                    }
                }
                midNow = joints[Mid].Translation;
                Rotate(pose, joints, Mid, midNow, joints[End].Translation, midNow + Vector3.Normalize(target - midNow) * l2);
                if (respectLimits)
                {
                    // The analytic answer can bend a joint the wrong way (a knee backwards). Hold both joints inside their ranges; the foot may then miss
                    // the target slightly, which is the right trade: a plausible pose beats an exact but broken one.
                    if (lr != null) pose.Rotations[Root] = lr.Clamp(pose.Rotations[Root]);
                    if (lm != null) pose.Rotations[Mid] = lm.Clamp(pose.Rotations[Mid]);
                }
                _rig.EvaluateJoints(pose, root, joints);
                float err = Vector3.Distance(joints[End].Translation, target);
                if (err < bestErr - 1e-4f) { bestErr = err; bestR = pose.Rotations[Root]; bestM = pose.Rotations[Mid]; }
                if (cand == 0 && err < 1e-3f) break;
            }
            pose.Rotations[Root] = bestR; pose.Rotations[Mid] = bestM;
            if (weight < 1f)
            {
                pose.Rotations[Root] = Quaternion.Slerp(origR, bestR, weight);
                pose.Rotations[Mid] = Quaternion.Slerp(origM, bestM, weight);
            }
            return reachable;
        }

        /// <summary>
        /// How far the root joint must drop (world units, downwards, in the root's own scale) for the end joint to reach <paramref name="target"/>.
        /// Zero when it is already within reach. Apply the result to the whole body (for instance <c>pose.RootTranslation</c>), then solve.
        /// </summary>
        public float DropNeeded(Pose pose, in Matrix root, Vector3 target, Matrix[] joints)
        {
            _rig.EvaluateJoints(pose, root, joints);
            Vector3 a = joints[Root].Translation, b = joints[Mid].Translation, c = joints[End].Translation;
            float reach = (Vector3.Distance(a, b) + Vector3.Distance(b, c)) * 0.999f;     // a hair short of straight so the knee never locks
            if (Vector3.Distance(a, target) <= reach) return 0f;
            float h2 = (target.X - a.X) * (target.X - a.X) + (target.Z - a.Z) * (target.Z - a.Z);
            float have = a.Y - target.Y;                                                // how far the target is below the hip now
            float span = h2 >= reach * reach ? 0f : MathF.Sqrt(reach * reach - h2);      // the vertical gap the leg can span at this sideways distance
            return Math.Max(0f, have - span);
        }

        // Turns joint j (whose world position is pivot) so the direction pivot->from becomes pivot->to. The turn is applied in world space and then
        // converted back to the joint's local rotation under its parent.
        void Rotate(Pose pose, Matrix[] joints, int j, Vector3 pivot, Vector3 from, Vector3 to)
        {
            var u = from - pivot; var v = to - pivot;
            if (u.LengthSquared() < 1e-10f || v.LengthSquared() < 1e-10f) return;
            u.Normalize(); v.Normalize();
            ApplyWorldDelta(pose, joints, j, FromTo(u, v));
        }

        // Applies a world-space turn to joint j and stores the result as its local rotation under the parent.
        void ApplyWorldDelta(Pose pose, Matrix[] joints, int j, Quaternion delta)
        {
            var worldRot = RotationOf(joints[j]);
            var newWorld = Quaternion.Normalize(Quaternion.Concatenate(worldRot, delta));      // first the old orientation, then the extra world turn
            int parent = _rig.Joints[j].Parent;
            var parentRot = parent < 0 ? Quaternion.Identity : RotationOf(joints[parent]);
            pose.Rotations[j] = Quaternion.Normalize(Quaternion.Concatenate(newWorld, Quaternion.Inverse(parentRot)));
        }

        static Quaternion RotationOf(Matrix m)
        {
            var x = new Vector3(m.M11, m.M12, m.M13); var y = new Vector3(m.M21, m.M22, m.M23); var z = new Vector3(m.M31, m.M32, m.M33);
            x.Normalize(); y.Normalize(); z.Normalize();               // removes any uniform scale
            var r = new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(r));
        }

        static Quaternion FromTo(Vector3 u, Vector3 v)
        {
            float dot = Math.Clamp(Vector3.Dot(u, v), -1f, 1f);
            if (dot > 0.999999f) return Quaternion.Identity;
            Vector3 axis;
            if (dot < -0.999999f) { axis = Vector3.Cross(u, Math.Abs(u.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY); axis.Normalize(); return Quaternion.CreateFromAxisAngle(axis, MathF.PI); }
            axis = Vector3.Normalize(Vector3.Cross(u, v));
            return Quaternion.CreateFromAxisAngle(axis, MathF.Acos(dot));
        }
    }
}
