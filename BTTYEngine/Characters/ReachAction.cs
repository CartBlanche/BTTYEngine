using System;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    public enum PickPhase : byte { None, Approach, Reach, Retract }
    public enum PlacePhase : byte { None, Lower, Retract }

    /// <summary>What happened in a step of <see cref="ReachAction"/>, for the game to act on.</summary>
    public enum ReachEvent : byte
    {
        None,
        /// <summary>The character has arrived and begun the reach.</summary>
        BeganReach,
        /// <summary>The hand has arrived: take the item now.</summary>
        Take,
        /// <summary>The item is at the bottom of the put-down: let go now.</summary>
        Release,
    }

    /// <summary>The thing being reached for, as it is this step.</summary>
    public struct ReachTarget
    {
        public Vector3 Position;
        /// <summary>How high its grip is above the character's feet.</summary>
        public float Height;
        public bool TwoHanded;
        /// <summary>The reaching body: its shoulder's height above its feet and an arm's length, world units.</summary>
        public float ShoulderHeight, ArmLength;
    }

    /// <summary>
    /// Picking up and putting down while standing. A pick-up is a reach, not a teleport: walk up to the item, turn to it, reach (the lean, the knee bend and the
    /// arm depend on how high it is), take it when the hand arrives, straighten up with it. Putting down is the same in reverse. The game owns the item and acts
    /// on the events; this owns the timing and the pose. No allocation.
    /// </summary>
    public sealed class ReachAction
    {
        public PickPhase Pick { get; private set; }
        public PlacePhase Place { get; private set; }
        /// <summary>0 upright, 1 fully reached.</summary>
        public float Weight { get; private set; }
        /// <summary>The spine's lean (radians) and the knee bend (0 to 1) at full weight.</summary>
        public float Lean { get; private set; }
        public float Crouch { get; private set; }

        /// <summary>Reaching or straightening up: the character stands still for it.</summary>
        public bool Picking => Pick >= PickPhase.Reach;
        public bool Placing => Place != PlacePhase.None;

        /// <summary>How close to walk before reaching.</summary>
        public float StandOff { get; set; } = 0.55f;
        public float TwoHandedStandOff { get; set; } = 0.8f;
        /// <summary>Give up an approach that takes longer than this.</summary>
        public float ApproachSeconds { get; set; } = 3f;
        public float TurnRate { get; set; } = 10f;
        public float ReachSeconds { get; set; } = 0.6f;
        public float RetractSeconds { get; set; } = 0.4f;

        float _pickT, _approach, _placeT, _placeSeconds;

        public void StartPick() { Pick = PickPhase.Approach; _approach = 0f; Side = 0f; }

        /// <summary>+1 or -1 when the hand was chosen at the start (the one nearest the thing); 0: whichever side it is on when reached.</summary>
        public float Side { get; private set; }

        /// <summary>Starts a pick-up choosing the hand now, before the character turns to face the item: the one nearest it.</summary>
        public void StartPick(CharacterController body, Vector3 item)
        {
            StartPick();
            float rightward = (item.X - body.Position.X) * MathF.Cos(body.Yaw) - (item.Z - body.Position.Z) * MathF.Sin(body.Yaw);
            Side = Hands.Choose(body.Handedness, rightward);
        }

        /// <summary>
        /// Takes over a reach already under way (a pick-up on the move whose walker stopped beside the item): it carries on from <paramref name="weight"/>.
        /// </summary>
        public void ResumeReach(in ReachTarget target, float weight, float side = 0f)
        {
            Side = side;
            SetPosture(target);
            weight = Math.Clamp(weight, 0f, 1f);
            Pick = PickPhase.Reach; Weight = weight;
            _pickT = 0.8f * (0.5f - MathF.Sin(MathF.Asin(1f - 2f * weight) / 3f));      // the time at which the ease reaches this weight
        }

        void SetPosture(in ReachTarget target) { ReachPose.Posture(target, out float lean, out float crouch); Lean = lean; Crouch = crouch; }

        public void StartPutDown(bool twoHanded)
        {
            Lean = twoHanded ? 0.85f : 0.75f; Crouch = 1f; Place = PlacePhase.Lower; _placeT = 0f; _placeSeconds = twoHanded ? 0.55f : 0.35f;
        }

        /// <summary>Drops a pick-up where it is.</summary>
        public void CancelPick() { Pick = PickPhase.None; Weight = 0f; }

        /// <summary>Drops both (knocked off balance).</summary>
        public void Cancel() { Pick = PickPhase.None; Place = PlacePhase.None; Weight = 0f; }

        /// <summary>
        /// One step of a pick-up. While approaching, <paramref name="move"/> is set to the way to walk; <paramref name="giveUp"/> ends the approach (the player
        /// took over, or the item is no longer there to take). Once reaching, the character turns to the item and the reach runs to its end.
        /// </summary>
        public ReachEvent UpdatePick(float dt, CharacterController body, in ReachTarget target, bool giveUp, ref Vector2 move)
        {
            switch (Pick)
            {
                case PickPhase.Approach:
                {
                    var to = new Vector3(target.Position.X - body.Position.X, 0f, target.Position.Z - body.Position.Z); float d = to.Length();
                    _approach += dt;
                    if (giveUp || _approach > ApproachSeconds) { Pick = PickPhase.None; return ReachEvent.None; }
                    if (d > (target.TwoHanded ? TwoHandedStandOff : StandOff)) { move = new Vector2(to.X, to.Z) / d; return ReachEvent.None; }
                    SetPosture(target);
                    Pick = PickPhase.Reach; _pickT = 0f;
                    return ReachEvent.BeganReach;
                }
                case PickPhase.Reach:
                    body.TurnTowards(MathF.Atan2(target.Position.X - body.Position.X, target.Position.Z - body.Position.Z), TurnRate, dt);
                    _pickT += dt / ReachSeconds; Weight = Ease(Math.Min(1f, _pickT / 0.8f));
                    if (_pickT < 1f) return ReachEvent.None;
                    Pick = PickPhase.Retract; _pickT = 0f;
                    return ReachEvent.Take;
                case PickPhase.Retract:
                    _pickT += dt / RetractSeconds; Weight = 1f - Ease(Math.Min(1f, _pickT));
                    if (_pickT >= 1f) { Pick = PickPhase.None; Weight = 0f; }
                    return ReachEvent.None;
                default:
                    return ReachEvent.None;
            }
        }

        /// <summary>One step of a put-down. <paramref name="holding"/> is whether there is still something in the hands.</summary>
        public ReachEvent UpdatePutDown(float dt, bool holding)
        {
            switch (Place)
            {
                case PlacePhase.Lower:
                    _placeT += dt / _placeSeconds; Weight = Ease(Math.Min(1f, _placeT));
                    if (!holding) { Place = PlacePhase.None; return ReachEvent.None; }
                    if (_placeT < 1f) return ReachEvent.None;
                    Place = PlacePhase.Retract; _placeT = 0f;
                    return ReachEvent.Release;
                case PlacePhase.Retract:
                    _placeT += dt / (_placeSeconds * 0.7f); Weight = 1f - Ease(Math.Min(1f, _placeT));
                    if (_placeT >= 1f) { Place = PlacePhase.None; Weight = 0f; }
                    return ReachEvent.None;
                default:
                    return ReachEvent.None;
            }
        }

        static float Ease(float s) => s * s * (3f - 2f * s);

        /// <summary>
        /// The spine leans in proportion to how far down the item is; the knees bend only when it is low; the head stays looking at the item; the body drops with
        /// the knees. Does nothing unless reaching or putting down.
        /// </summary>
        public void ApplyBody(Skeleton rig, Pose pose)
        {
            if (!(Picking || Placing) || Weight <= 0.001f) return;
            ReachPose.ApplyBody(rig, pose, Lean * Weight, Crouch * Weight);
        }

        /// <summary>
        /// Puts the hand on the item: both hands at their grips for a two handed item, otherwise the hand on the item's side at <paramref name="gripR"/>. Call
        /// after the legs are placed. <paramref name="joints"/> is scratch, one matrix per joint.
        /// </summary>
        public void ApplyArms(Skeleton rig, Pose pose, in Matrix root, Matrix[] joints, CharacterController body, TwoBoneIk armR, TwoBoneIk armL, in ReachTarget target, Vector3 gripR, Vector3 gripL)
        {
            if (!Picking || Weight <= 0.001f) return;
            var right = new Vector3(MathF.Cos(body.Yaw), 0f, -MathF.Sin(body.Yaw));
            float lateral = Vector3.Dot(new Vector3(target.Position.X - body.Position.X, 0f, target.Position.Z - body.Position.Z), right);
            if (target.TwoHanded)
            {
                ReachPose.ApplyArm(rig, pose, root, joints, body, armR, gripR, 1f, Weight);
                ReachPose.ApplyArm(rig, pose, root, joints, body, armL, gripL, -1f, Weight);
            }
            else if (Side > 0f || (Side == 0f && lateral >= 0f)) ReachPose.ApplyArm(rig, pose, root, joints, body, armR, gripR, 1f, Weight);
            else ReachPose.ApplyArm(rig, pose, root, joints, body, armL, gripR, -1f, Weight);
        }
    }
}
