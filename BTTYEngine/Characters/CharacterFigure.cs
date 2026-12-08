using System;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    /// <summary>
    /// A character's body as it is posed: the rig, its animation layers (idle, walk, breathing and the Osmosis item poses), the arm and leg chains, the pose
    /// buffers, the measurements the actions need and the placing of the feet on the ground. It draws nothing. A game adds layers of its own by deriving, or
    /// through the <c>addLayers</c> argument, which runs after idle and walk so that breathing and held items still go on top.
    /// </summary>
    public class CharacterFigure
    {
        public Skeleton Rig;
        public Animator Anim;
        public AnimLayer Idle, Walk;
        public OsmosisAnimationBridge Bridge;
        public TwoBoneIk LegL, LegR, ArmR, ArmL;
        public Pose Pose;
        public Matrix[] Joints, Parts, Scratch;
        public ClipContacts WalkContacts;
        public AnimationClip WalkClip;
        public LandingPredictor Predictor;
        public readonly ApproachPacer Pacer = new ApproachPacer();
        public IFootSolver FootSolver;
        public int Spine;
        /// <summary>Ankle height above the sole, rig units.</summary>
        public float AnkleRest;
        /// <summary>The right shoulder's offset and the arm's length, in rig cells.</summary>
        public Vector3 ShoulderRCells;
        public float ArmCells;
        /// <summary>World units at <see cref="Scale"/>: the shoulder's height above the root, an arm's length, a thigh's length and how far the pelvis part's underside is below the hip joint.</summary>
        public float ShoulderHeight, ArmLength, ThighLength, PelvisDrop;
        /// <summary>World units per rig unit.</summary>
        public readonly float Scale;

        readonly int _ankleL, _ankleR, _kneeL, _kneeR, _hipL, _hipR;
        readonly float[] _toes = new float[2];
        /// <summary>How far each foot's toes are pointed at a step below, degrees (left, right).</summary>
        public ReadOnlySpan<float> ToesPitch => _toes;

        public CharacterFigure(Skeleton rig, ClipDb clips, BindingDb bindings, float scale, Action<Animator> addLayers = null)
        {
            Rig = rig; Scale = scale; Anim = new Animator(rig);
            if (!clips.TryClip("idle", out var idle) || !clips.TryClip("walk", out var walk)) throw new ArgumentException("A figure needs idle and walk clips");
            Idle = Anim.Add(new AnimLayer("idle", new ClipSource(idle), LayerMode.Override, null, true) { BlendSeconds = 0.25f });
            Walk = Anim.Add(new AnimLayer("walk", new ClipSource(walk), LayerMode.Override, null, false) { BlendSeconds = 0.25f, DrivesPhase = true });
            addLayers?.Invoke(Anim);
            Anim.Add(new AnimLayer("breathing", new BreathingModifier(rig), LayerMode.Additive, null, true) { BlendSeconds = 0.25f });
            Bridge = new OsmosisAnimationBridge(Anim, bindings);     // adds its layers above the base motion
            _ankleL = rig.IndexOf("ankleL"); _ankleR = rig.IndexOf("ankleR"); _kneeL = rig.IndexOf("kneeL"); _kneeR = rig.IndexOf("kneeR");
            _hipL = rig.IndexOf("hipL"); _hipR = rig.IndexOf("hipR");
            int shoulder = rig.IndexOf("shoulderR"); Spine = rig.IndexOf("spine");
            ShoulderRCells = rig.Joints[shoulder].Offset / Voxel.SIZE;
            ArmCells = (Math.Abs(rig.Joints[rig.IndexOf("elbowR")].Offset.Y) + Math.Abs(rig.Joints[rig.IndexOf("handR")].Offset.Y)) / Voxel.SIZE;
            LegL = new TwoBoneIk(rig, "hipL", "kneeL", "ankleL"); LegR = new TwoBoneIk(rig, "hipR", "kneeR", "ankleR");
            ArmR = new TwoBoneIk(rig, "shoulderR", "elbowR", "handR"); ArmL = new TwoBoneIk(rig, "shoulderL", "elbowL", "handL");
            WalkContacts = ClipContacts.Analyse(rig, walk, scale); WalkClip = walk; Predictor = new LandingPredictor(rig, walk, WalkContacts);
            FootSolver = new FootStepSolver(rig) { ApproachAdjust = true };
            ThighLength = Math.Abs(rig.Joints[_kneeL].Offset.Y) * scale;
            PelvisDrop = (rig.Parts[rig.Joints[rig.IndexOf("hips")].Part].Pivot.Y + 0.5f) * Voxel.SIZE * scale;
            Joints = new Matrix[rig.JointCount]; Parts = new Matrix[rig.Parts.Count]; Scratch = new Matrix[rig.JointCount]; Pose = rig.NewPose();
            rig.EvaluateJoints(rig.NewPose(), Matrix.Identity, Scratch);
            AnkleRest = Scratch[_ankleL].Translation.Y;
            ShoulderHeight = Scratch[shoulder].Translation.Y * scale; ArmLength = ArmCells * Voxel.SIZE * scale;
        }

        /// <summary>The figure's world transform for a position and a facing.</summary>
        public Matrix Root(Vector3 position, float yaw) => Matrix.CreateScale(Scale) * Matrix.CreateRotationY(yaw) * Matrix.CreateTranslation(position);

        /// <summary>
        /// The frame of a thing held ready in front of the chest, riding on the spine: <paramref name="originCells"/> from the spine joint (see
        /// <see cref="ReadyCells"/>), tipped by <paramref name="pitch"/>. Leaves the joints of the current pose in <see cref="Scratch"/>.
        /// </summary>
        public Matrix HeldFrame(in Matrix root, Vector3 originCells, float pitch)
        {
            Rig.EvaluateJoints(Pose, root, Scratch);
            return Matrix.CreateRotationX(pitch) * Matrix.CreateTranslation(originCells * Voxel.SIZE) * Scratch[Spine];
        }

        /// <summary>The ready position, in cells from the spine: the one given for an item (made for an arm of 10 cells), or the usual one.</summary>
        public Vector3 ReadyCells(Vector3? itemCells, float side = 1f)
        {
            float f = ArmCells / 10f;
            var cells = itemCells.HasValue ? itemCells.Value * f : new Vector3(ShoulderRCells.X * 0.35f, ShoulderRCells.Y - 2f * f, 5f * f);
            if (side < 0f) cells.X = -cells.X;
            return cells;
        }

        /// <summary>
        /// Lifts a foot that would sink onto the ground beneath it, dropping the body first if the leg cannot reach. <paramref name="heightAt"/> is the
        /// ground's height at x and z.
        /// </summary>
        public void PlantFeet(in Matrix root, Func<float, float, float> heightAt)
        {
            Vector3? left = Sunk(root, _ankleL, heightAt), right = null;
            float drop = left.HasValue ? Math.Max(0f, LegL.DropNeeded(Pose, root, left.Value, Scratch)) : 0f;
            right = Sunk(root, _ankleR, heightAt);
            if (right.HasValue) drop = Math.Max(drop, LegR.DropNeeded(Pose, root, right.Value, Scratch));
            if (drop > 0f) Pose.RootTranslation += new Vector3(0, -drop / Scale, 0);
            var inverse = Matrix.Invert(root);
            if (left.HasValue) Reach(root, inverse, LegL, _hipL, left.Value);
            if (right.HasValue) Reach(root, inverse, LegR, _hipR, right.Value);
        }

        Vector3? Sunk(in Matrix root, int ankle, Func<float, float, float> heightAt)
        {
            Rig.EvaluateJoints(Pose, root, Scratch);
            var a = Scratch[ankle].Translation;
            float ground = heightAt(a.X, a.Z) + AnkleRest * Scale;
            return a.Y >= ground ? null : new Vector3(a.X, ground, a.Z);
        }

        void Reach(in Matrix root, in Matrix inverse, TwoBoneIk leg, int hip, Vector3 target)
        {
            Rig.EvaluateJoints(Pose, root, Scratch);
            var hipLocal = Vector3.Transform(Scratch[hip].Translation, inverse);
            var pole = Vector3.Transform(hipLocal + new Vector3(0, -0.3f, 3f), root);
            leg.Solve(Pose, root, target, pole, 1f, Scratch);
        }

        /// <summary>
        /// Stepping down, the foot about to land on a lower step points its toes at it and lands on them, the heel rolling down after. Call while walking,
        /// after <see cref="PlantFeet"/>.
        /// </summary>
        public void ToesFirstLanding(in Matrix root, Func<float, float, float> heightAt, Vector3 velocity)
        {
            var c = WalkContacts; if (c == null || c.CycleSeconds < 0.1f) return;
            float rate = Math.Max(0.1f, Walk.TimeScale);
            Rig.EvaluateJoints(Pose, root, Scratch);
            var ankleL = Scratch[_ankleL].Translation; var ankleR = Scratch[_ankleR].Translation;
            for (int f = 0; f < 2; f++)
            {
                _toes[f] = 0f; bool left = f == 0; float to = c.SecondsToPlanted(left, Walk.Time) / rate;
                if (float.IsInfinity(to) || to <= 0f) to = c.Planted(left, Walk.Time) ? -c.SecondsSincePlanted(left, Walk.Time) / rate : to;
                if (float.IsInfinity(to)) continue;
                var a = left ? ankleL : ankleR; var o = left ? ankleR : ankleL;
                float mine = heightAt(a.X + velocity.X * Math.Max(0f, to), a.Z + velocity.Z * Math.Max(0f, to)), other = heightAt(o.X, o.Z);       // the step this foot will land on, and the step the other foot stands on
                _toes[f] = FootPitch.DescentDegrees(other - mine, to);
            }
            for (int f = 0; f < 2; f++)
            {
                if (_toes[f] < 0.5f) continue;
                int ankle = f == 0 ? _ankleL : _ankleR, knee = f == 0 ? _kneeL : _kneeR;
                // Never so far that the toe goes into the step: back off until it clears (the ankle is not moved).
                float degrees = _toes[f];
                for (int tries = 0; tries < 8; tries++)
                {
                    FootPitch.Set(Rig, Pose, root, Scratch, knee, ankle, MathHelper.ToRadians(degrees), 1f);
                    Rig.EvaluateJoints(Pose, root, Scratch);
                    var j = Scratch[ankle]; var toe = Vector3.Transform(new Vector3(0f, -AnkleRest, FootPitch.ToeRig), j); var heel = Vector3.Transform(new Vector3(0f, -AnkleRest, FootPitch.HeelRig), j);
                    if (toe.Y >= heightAt(toe.X, toe.Z) - 0.005f && heel.Y >= heightAt(heel.X, heel.Z) - 0.005f) break;
                    degrees *= 0.7f;
                }
            }
        }
    }
}
