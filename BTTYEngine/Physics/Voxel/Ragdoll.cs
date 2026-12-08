using System;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    public enum RagdollPart : byte { Pelvis, Torso, Head, UpperArmL, UpperArmR, ForeArmL, ForeArmR, ThighL, ThighR, ShinL, ShinR }

    /// <summary>Tuning for a <see cref="Ragdoll"/>.</summary>
    public sealed class RagdollSettings
    {
        public float Mass = 75f;
        /// <summary>The characters are about 1.6 world units to a metre, so at normal gravity a fall looks slow.</summary>
        public float GravityScale = 1.4f;
        /// <summary>Stiffness of the slack joints, newton metres at the big ones.</summary>
        public float JointFriction = 6f;
        public float AngularDamping = 0.6f;
        /// <summary>Any value above 0 that no other jointed group nearby uses.</summary>
        public int CollisionGroup = 1;
    }

    /// <summary>
    /// A character gone slack: eleven jointed bodies built from a rig in the pose it is in, and read back into that rig's pose so it is drawn as before.
    /// Feet go with the shins and hands with the forearms. Joint ranges approximate the rig's own: knees and elbows are hinges, the rest a swing cone and a
    /// twist. No allocation after it is made.
    /// </summary>
    public sealed class Ragdoll
    {
        public const int Parts = 11, Joints = 10;

        // joint of the rig each body follows, its parent body (-1 for the pelvis), mass share
        static readonly string[] Bone = { "hips", "spine", "neck", "shoulderL", "shoulderR", "elbowL", "elbowR", "hipL", "hipR", "kneeL", "kneeR" };
        static readonly int[] Parent = { -1, 0, 1, 1, 1, 3, 4, 0, 0, 7, 8 };
        static readonly float[] Share = { 0.15f, 0.31f, 0.08f, 0.03f, 0.03f, 0.025f, 0.025f, 0.11f, 0.11f, 0.065f, 0.065f };

        readonly VoxelPhysics _physics;
        readonly Skeleton _rig;
        readonly float _scale;
        readonly PhysicsBody[] _bodies = new PhysicsBody[Parts];
        readonly int[] _joint = new int[Parts];
        readonly Vector3[] _centre = new Vector3[Parts];       // a body's centre from its rig joint, in the joint's frame, world units
        readonly Quaternion[] _world;

        public PhysicsBody Body(RagdollPart part) => _bodies[(int)part];
        public bool Alive => _physics.IsAlive(_bodies[0]);

        Ragdoll(VoxelPhysics physics, Skeleton rig, float scale)
        {
            _physics = physics; _rig = rig; _scale = scale;
            _world = new Quaternion[rig.JointCount];
        }

        /// <summary>
        /// Builds the ragdoll where the rig is now. <paramref name="joints"/> are the joints' world matrices this step and <paramref name="before"/> those of
        /// the step before (or null), which give each part its speed. Null when it does not all fit under the caps: it is never half built.
        /// </summary>
        public static Ragdoll Create(VoxelPhysics physics, Skeleton rig, Matrix[] joints, Matrix[] before, float dt, float scale, RagdollSettings settings = null, object owner = null)
        {
            settings ??= new RagdollSettings();
            if (!physics.CanCreate(Parts, Joints)) return null;
            var doll = new Ragdoll(physics, rig, scale);
            uint[] ignore = new uint[Parts];
            void Apart(int a, int b) { ignore[a] |= 1u << b; ignore[b] |= 1u << a; }
            for (int i = 1; i < Parts; i++) Apart(i, Parent[i]);
            Apart((int)RagdollPart.ThighL, (int)RagdollPart.ThighR);        // these touch by construction
            Apart((int)RagdollPart.ThighL, (int)RagdollPart.Torso); Apart((int)RagdollPart.ThighR, (int)RagdollPart.Torso);
            Apart((int)RagdollPart.Head, (int)RagdollPart.UpperArmL); Apart((int)RagdollPart.Head, (int)RagdollPart.UpperArmR);

            for (int i = 0; i < Parts; i++)
            {
                int j = rig.IndexOf(Bone[i]); doll._joint[i] = j;
                if (j < 0) throw new ArgumentException("The rig has no joint " + Bone[i]);
                var spec = doll.Shape(i, j);
                joints[j].Decompose(out _, out var rotation, out var at);
                var position = at + Vector3.Transform(doll._centre[i], rotation);
                var velocity = Vector3.Zero; var spin = Vector3.Zero;
                if (before != null && dt > 0f)
                {
                    before[j].Decompose(out _, out var was, out var from);
                    velocity = (position - (from + Vector3.Transform(doll._centre[i], was))) / dt;
                    var turn = Quaternion.Concatenate(Quaternion.Inverse(was), rotation);
                    if (turn.W < 0f) turn = new Quaternion(-turn.X, -turn.Y, -turn.Z, -turn.W);
                    spin = new Vector3(turn.X, turn.Y, turn.Z) * (2f / dt);
                }
                doll._bodies[i] = physics.Create(spec with
                {
                    Position = position, Orientation = rotation, Velocity = velocity, AngularVelocity = spin, Mass = settings.Mass * Share[i],
                    GravityScale = settings.GravityScale, AngularDamping = settings.AngularDamping, DragArea = -1f, Continuous = true, Owner = owner,
                    CollisionGroup = settings.CollisionGroup, CollisionIndex = i, CollisionIgnore = ignore[i],
                });
            }
            for (int i = 1; i < Parts; i++) physics.Connect(doll._bodies[Parent[i]], doll._bodies[i], doll.Link(i, settings.JointFriction));
            return doll;
        }

        // The part's size in world units, from the rig.
        Vector3 Size(int joint)
        {
            var part = _rig.Parts[_rig.Joints[joint].Part];
            return new Vector3(part.SizeX, part.SizeY, part.SizeZ) * (Voxel.SIZE * _scale);
        }

        BodySpec Shape(int i, int joint)
        {
            var p = (RagdollPart)i;
            if (p is RagdollPart.Pelvis or RagdollPart.Torso or RagdollPart.Head)
            {
                var part = _rig.Parts[_rig.Joints[joint].Part];
                _centre[i] = (new Vector3(part.SizeX - 1, part.SizeY - 1, part.SizeZ - 1) * 0.5f - part.Pivot) * (Voxel.SIZE * _scale);
                return BodySpec.Box(Size(joint) * 0.5f, Vector3.Zero);
            }
            // A limb: a capsule from its joint to the next (a shin to the sole, taking the foot with it).
            var size = Size(joint);
            float radius = size.X * 0.5f;
            float length;
            if (p is RagdollPart.UpperArmL or RagdollPart.UpperArmR) length = -ChildOffset(joint, p == RagdollPart.UpperArmL ? "elbowL" : "elbowR").Y;
            else if (p is RagdollPart.ForeArmL or RagdollPart.ForeArmR) length = -ChildOffset(joint, p == RagdollPart.ForeArmL ? "handL" : "handR").Y;
            else if (p is RagdollPart.ThighL or RagdollPart.ThighR) length = -ChildOffset(joint, p == RagdollPart.ThighL ? "kneeL" : "kneeR").Y;
            else
            {
                int ankle = _rig.IndexOf(p == RagdollPart.ShinL ? "ankleL" : "ankleR");
                length = -_rig.Joints[ankle].Offset.Y * _scale + Size(ankle).Y;
            }
            _centre[i] = new Vector3(0f, -length * 0.5f, 0f);
            return BodySpec.Capsule(radius, Math.Max(0.01f, length * 0.5f - radius), Vector3.Zero);
        }

        Vector3 ChildOffset(int joint, string child) => _rig.Joints[_rig.IndexOf(child)].Offset * _scale;

        // The joint between body i and its parent, from where the rig puts the child and what range the rig allows it.
        JointSpec Link(int i, float friction)
        {
            var p = (RagdollPart)i;
            int parent = Parent[i], j = _joint[i];
            // The child joint's offset from the parent body's joint (they are not always parent and child in the rig).
            var offset = Vector3.Zero;
            for (int k = j; k != _joint[parent] && k >= 0; k = _rig.Joints[k].Parent) offset += _rig.Joints[k].Offset * _scale;
            var limits = _rig.Joints[j].Limits;
            var spec = new JointSpec { AnchorA = offset - _centre[parent], AnchorB = -_centre[i] };
            bool small = p is RagdollPart.ForeArmL or RagdollPart.ForeArmR or RagdollPart.Head;
            spec.Friction = small ? friction * 0.4f : friction;
            if (p is RagdollPart.ForeArmL or RagdollPart.ForeArmR or RagdollPart.ShinL or RagdollPart.ShinR)
            {
                spec.Kind = JointKind.Hinge;
                spec.AxisA = spec.AxisB = Vector3.UnitX;
                spec.ReferenceA = spec.ReferenceB = -Vector3.UnitY;
                spec.Min = limits?.Min.X ?? -MathHelper.Pi * 0.8f; spec.Max = limits?.Max.X ?? MathHelper.Pi * 0.8f;
                return spec;
            }
            // Ball: the cone is centred on the middle of the rig's pitch and roll ranges, as wide as their average half range.
            bool up = p is RagdollPart.Torso or RagdollPart.Head;
            var bone = up ? Vector3.UnitY : -Vector3.UnitY;
            var min = limits?.Min ?? new Vector3(-1f); var max = limits?.Max ?? new Vector3(1f);
            var neutral = Euler.XyzToQuaternion((min.X + max.X) * 0.5f, 0f, (min.Z + max.Z) * 0.5f);
            spec.Kind = JointKind.Ball;
            spec.AxisA = Vector3.Transform(bone, neutral); spec.AxisB = bone;
            spec.ReferenceA = Vector3.Transform(Vector3.UnitX, neutral); spec.ReferenceB = Vector3.UnitX;
            spec.Swing = Math.Min(MathHelper.ToRadians(110f), (max.X - min.X + max.Z - min.Z) * 0.25f);
            // About an axis pointing down, a turn is the opposite of the rig's twist about +Y; the ranges are the same both ways.
            spec.Min = Math.Max(-MathHelper.PiOver2, min.Y); spec.Max = Math.Min(MathHelper.PiOver2, max.Y);
            return spec;
        }

        /// <summary>A knock on one part, newton seconds.</summary>
        public void Push(RagdollPart part, Vector3 impulse)
        {
            if (Alive) _physics.ApplyImpulse(_bodies[(int)part], impulse);
        }

        /// <summary>True when every part has gone to sleep (or the ragdoll is gone).</summary>
        public bool Settled
        {
            get
            {
                if (!Alive) return true;
                for (int i = 0; i < Parts; i++) if (_physics.IsAlive(_bodies[i]) && _physics.IsAwake(_bodies[i])) return false;
                return true;
            }
        }

        /// <summary>
        /// Writes the ragdoll back as a pose of the rig and the transform to draw it with. Hands and ankles keep to their limbs. A part that has left the
        /// world leaves its joint as it last was.
        /// </summary>
        public void ReadPose(Pose pose, ref Matrix root)
        {
            if (!Alive) return;
            for (int j = 0; j < _rig.JointCount; j++) _world[j] = Quaternion.Identity;
            for (int i = 0; i < Parts; i++)
            {
                if (!_physics.IsAlive(_bodies[i])) return;
                _world[_joint[i]] = _physics.GetOrientation(_bodies[i]);
            }
            for (int j = 0; j < _rig.JointCount; j++)
            {
                int parent = _rig.Joints[j].Parent;
                bool has = Array.IndexOf(_joint, j) >= 0;
                if (!has) { pose.Rotations[j] = Quaternion.Identity; _world[j] = parent < 0 ? Quaternion.Identity : _world[parent]; continue; }
                pose.Rotations[j] = parent < 0 ? _world[j] : Quaternion.Normalize(Quaternion.Concatenate(_world[j], Quaternion.Inverse(_world[parent])));
            }
            pose.RootTranslation = Vector3.Zero;
            var hips = _physics.GetPosition(_bodies[0]) - Vector3.Transform(_centre[0], _physics.GetOrientation(_bodies[0]));
            root = Matrix.CreateScale(_scale) * Matrix.CreateTranslation(hips - _rig.Joints[_joint[0]].Offset * _scale);
        }

        /// <summary>Takes the bodies out of the world (the joints go with them).</summary>
        public void Remove()
        {
            for (int i = 0; i < Parts; i++) if (_physics.IsAlive(_bodies[i])) _physics.Remove(_bodies[i]);
        }
    }
}
