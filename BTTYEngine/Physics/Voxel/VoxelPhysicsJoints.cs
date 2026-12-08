using System;
using BepuPhysics;
using BepuPhysics.Constraints;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    /// <summary>Joints between bodies of the adapter. A joint goes when either of its bodies goes.</summary>
    public sealed partial class VoxelPhysics
    {
        struct Joint
        {
            public bool InUse;
            public int Generation, SlotA, SlotB, Count;
            public ConstraintHandle C0, C1, C2, C3;
        }

        Joint[] _joints = Array.Empty<Joint>();
        int _jointCount;

        /// <summary>Joints alive.</summary>
        public int JointCount => _jointCount;

        /// <summary>Whether this many more dynamic bodies and joints fit without recycling anything (so a group is built whole or not at all).</summary>
        public bool CanCreate(int bodies, int joints) => _dynamicCount + bodies <= _cfg.MaxBodies && _jointCount + joints <= _cfg.MaxJoints;

        /// <summary>Joins two dynamic bodies. <see cref="PhysicsJoint.None"/> when the joint cap is reached or a handle is stale.</summary>
        public PhysicsJoint Connect(PhysicsBody a, PhysicsBody b, in JointSpec spec)
        {
            if (_inStep) throw new InvalidOperationException("Joints cannot be made during a physics step.");
            if (_jointCount >= _cfg.MaxJoints || !TrySlot(a, out int ia) || !TrySlot(b, out int ib) || ia == ib) return PhysicsJoint.None;
            if (_joints.Length == 0) _joints = new Joint[_cfg.MaxJoints];
            int id = 0;
            while (_joints[id].InUse) id++;
            ref var joint = ref _joints[id];
            int generation = joint.Generation + 1;
            joint = default; joint.InUse = true; joint.Generation = generation; joint.SlotA = ia; joint.SlotB = ib;

            var ha = _slots[ia].Handle; var hb = _slots[ib].Handle;
            var firm = new SpringSettings(30f, 1f);
            var solver = Simulation.Solver;
            var axisA = Vector3.Normalize(spec.AxisA); var axisB = Vector3.Normalize(spec.AxisB);
            // The angle limit's frame: Z along the axis, X the reference.
            var basisA = ToNum(Basis(axisA, spec.ReferenceA)); var basisB = ToNum(Basis(axisB, spec.ReferenceB));
            if (spec.Kind == JointKind.Hinge)
            {
                joint.C0 = solver.Add(ha, hb, new Hinge { LocalOffsetA = ToNum(spec.AnchorA), LocalHingeAxisA = ToNum(axisA), LocalOffsetB = ToNum(spec.AnchorB), LocalHingeAxisB = ToNum(axisB), SpringSettings = firm });
                joint.Count = 1;
            }
            else
            {
                joint.C0 = solver.Add(ha, hb, new BallSocket { LocalOffsetA = ToNum(spec.AnchorA), LocalOffsetB = ToNum(spec.AnchorB), SpringSettings = firm });
                joint.C1 = solver.Add(ha, hb, new SwingLimit { AxisLocalA = ToNum(axisA), AxisLocalB = ToNum(axisB), MaximumSwingAngle = spec.Swing, SpringSettings = firm });
                joint.Count = 2;
            }
            var twist = new TwistLimit { LocalBasisA = basisA, LocalBasisB = basisB, MinimumAngle = spec.Min, MaximumAngle = spec.Max, SpringSettings = firm };
            if (joint.Count == 1) joint.C1 = solver.Add(ha, hb, twist); else joint.C2 = solver.Add(ha, hb, twist);
            joint.Count++;
            if (spec.Friction > 0f)
            {
                var drag = solver.Add(ha, hb, new AngularMotor { TargetVelocityLocalA = default, Settings = new MotorSettings(spec.Friction, 0.02f) });
                if (joint.Count == 2) joint.C2 = drag; else joint.C3 = drag;
                joint.Count++;
            }
            _jointCount++;
            return new PhysicsJoint(id, generation);
        }

        static Quaternion Basis(Vector3 axis, Vector3 reference)
        {
            var x = Vector3.Normalize(reference - axis * Vector3.Dot(reference, axis));
            var y = Vector3.Cross(axis, x);
            var m = Matrix.Identity;
            m.M11 = x.X; m.M12 = x.Y; m.M13 = x.Z;
            m.M21 = y.X; m.M22 = y.Y; m.M23 = y.Z;
            m.M31 = axis.X; m.M32 = axis.Y; m.M33 = axis.Z;
            return Quaternion.CreateFromRotationMatrix(m);
        }

        public bool IsConnected(PhysicsJoint joint) =>
            joint.Generation != 0 && (uint)joint.Id < (uint)_joints.Length && _joints[joint.Id].InUse && _joints[joint.Id].Generation == joint.Generation;

        public void Disconnect(PhysicsJoint joint)
        {
            if (_inStep) throw new InvalidOperationException("Joints cannot be removed during a physics step.");
            if (IsConnected(joint)) RemoveJoint(joint.Id);
        }

        void RemoveJoint(int id)
        {
            ref var joint = ref _joints[id];
            var solver = Simulation.Solver;
            if (joint.Count > 0) solver.Remove(joint.C0);
            if (joint.Count > 1) solver.Remove(joint.C1);
            if (joint.Count > 2) solver.Remove(joint.C2);
            if (joint.Count > 3) solver.Remove(joint.C3);
            joint.InUse = false; _jointCount--;
        }

        // Before a body goes: BEPU must not be left with constraints on a removed body.
        void RemoveJointsOf(int slot)
        {
            if (_jointCount == 0) return;
            for (int i = 0; i < _joints.Length; i++)
                if (_joints[i].InUse && (_joints[i].SlotA == slot || _joints[i].SlotB == slot)) RemoveJoint(i);
        }
    }
}
