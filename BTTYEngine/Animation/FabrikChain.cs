using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// FABRIK (forward and backward reaching) for a chain of three or more joints that follow each other in the skeleton (spine to head, a tail, a tentacle).
    /// Bone lengths never change. The base joint stays where the pose puts it; the tip reaches for the target as far as the chain allows. The solved
    /// positions are turned back into local rotations by aiming each bone from its old direction to its new one, so twist about a bone is untouched.
    /// Joint limits are applied at the end, which can leave the tip short of the target.
    /// </summary>
    public sealed class FabrikChain
    {
        readonly Skeleton _rig;
        readonly int[] _chain;              // base first, tip last; each is the parent of the next
        readonly Vector3[] _pos;
        readonly float[] _len;
        public int Iterations { get; set; } = 12;
        public float Tolerance { get; set; } = 1e-3f;
        /// <summary>When true (the default) each joint is held inside its limits after aiming, which can leave the tip short of the target.</summary>
        public bool RespectLimits { get; set; } = true;

        public FabrikChain(Skeleton rig, params string[] joints)
        {
            if (joints == null || joints.Length < 3) throw new ArgumentException("A chain needs at least three joints (use TwoBoneIk for two bones).");
            _rig = rig; _chain = new int[joints.Length];
            for (int i = 0; i < joints.Length; i++)
            {
                _chain[i] = rig.IndexOf(joints[i]);
                if (_chain[i] < 0) throw new ArgumentException($"No joint '{joints[i]}'");
                if (i > 0 && rig.Joints[_chain[i]].Parent != _chain[i - 1]) throw new ArgumentException($"'{joints[i]}' is not a child of '{joints[i - 1]}'");
            }
            _pos = new Vector3[joints.Length]; _len = new float[joints.Length - 1];
        }

        /// <summary>Reaches for <paramref name="target"/> (world space), blended by <paramref name="weight"/>. Returns true when the tip got within tolerance.</summary>
        public bool Solve(Pose pose, in Matrix root, Vector3 target, float weight, Matrix[] joints)
        {
            if (weight <= 0f) return true;
            _rig.EvaluateJoints(pose, root, joints);
            int n = _chain.Length;
            for (int i = 0; i < n; i++) _pos[i] = joints[_chain[i]].Translation;
            for (int i = 0; i < n - 1; i++) _len[i] = Vector3.Distance(_pos[i], _pos[i + 1]);
            var oldDir = new Vector3[n - 1];
            for (int i = 0; i < n - 1; i++) oldDir[i] = _pos[i + 1] - _pos[i];

            Vector3 baseP = _pos[0];
            float total = 0f; for (int i = 0; i < n - 1; i++) total += _len[i];
            bool reachable = Vector3.Distance(baseP, target) <= total;
            if (!reachable)
            {
                var d = Vector3.Normalize(target - baseP);
                for (int i = 1; i < n; i++) _pos[i] = _pos[i - 1] + d * _len[i - 1];
            }
            else
            {
                for (int it = 0; it < Iterations && Vector3.Distance(_pos[n - 1], target) > Tolerance; it++)
                {
                    _pos[n - 1] = target;
                    for (int i = n - 2; i >= 0; i--) _pos[i] = _pos[i + 1] + Safe(_pos[i] - _pos[i + 1]) * _len[i];
                    _pos[0] = baseP;
                    for (int i = 1; i < n; i++) _pos[i] = _pos[i - 1] + Safe(_pos[i] - _pos[i - 1]) * _len[i - 1];
                }
            }

            // Turn each bone from its old direction to its new one, base first, so a parent's turn is already in place when its child is aimed.
            for (int i = 0; i < n - 1; i++)
            {
                _rig.EvaluateJoints(pose, root, joints);
                var from = Safe(joints[_chain[i + 1]].Translation - joints[_chain[i]].Translation);
                var to = Safe(_pos[i + 1] - _pos[i]);
                Aim(pose, joints, _chain[i], from, to, weight);
                var lim = _rig.Joints[_chain[i]].Limits;
                if (RespectLimits && lim != null) pose.Rotations[_chain[i]] = lim.Clamp(pose.Rotations[_chain[i]]);
            }
            _rig.EvaluateJoints(pose, root, joints);
            return Vector3.Distance(joints[_chain[n - 1]].Translation, target) <= Math.Max(Tolerance, 0.01f * total);
        }

        static Vector3 Safe(Vector3 v) { float l = v.Length(); return l < 1e-8f ? Vector3.UnitY : v / l; }

        void Aim(Pose pose, Matrix[] joints, int j, Vector3 from, Vector3 to, float weight)
        {
            float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
            if (dot > 0.999999f) return;
            Vector3 axis = dot < -0.999999f ? Vector3.Cross(from, Math.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY) : Vector3.Cross(from, to);
            axis.Normalize();
            var delta = Quaternion.CreateFromAxisAngle(axis, MathF.Acos(dot) * weight);
            var m = joints[j];
            var x = Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13)); var y = Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23)); var z = Vector3.Normalize(new Vector3(m.M31, m.M32, m.M33));
            var worldRot = Quaternion.CreateFromRotationMatrix(new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
            int parent = _rig.Joints[j].Parent;
            var parentRot = Quaternion.Identity;
            if (parent >= 0)
            {
                var p = joints[parent];
                var px = Vector3.Normalize(new Vector3(p.M11, p.M12, p.M13)); var py = Vector3.Normalize(new Vector3(p.M21, p.M22, p.M23)); var pz = Vector3.Normalize(new Vector3(p.M31, p.M32, p.M33));
                parentRot = Quaternion.CreateFromRotationMatrix(new Matrix(px.X, px.Y, px.Z, 0, py.X, py.Y, py.Z, 0, pz.X, pz.Y, pz.Z, 0, 0, 0, 0, 1));
            }
            var newWorld = Quaternion.Normalize(Quaternion.Concatenate(worldRot, delta));
            pose.Rotations[j] = Quaternion.Normalize(Quaternion.Concatenate(newWorld, Quaternion.Inverse(parentRot)));
        }
    }
}
