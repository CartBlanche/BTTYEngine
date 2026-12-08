using System;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    /// <summary>
    /// One step's walking request, after the game has settled what the character is committed to. The multipliers slow (or hurry) the walk independently of each
    /// other. Make one with <c>new CharacterMove()</c> so they start at 1.
    /// </summary>
    public struct CharacterMove
    {
        /// <summary>World x and z; only the direction counts.</summary>
        public Vector2 Direction;
        /// <summary>A run is asked for and nothing the game knows of forbids it.</summary>
        public bool Run;
        /// <summary>Held where it is (seated): no walking, drifting or settling onto the ground.</summary>
        public bool Anchored;
        /// <summary>A point to face while walking; the body then steps whichever way it is asked without turning to it.</summary>
        public Vector3? AimAt;
        public float Pace;
        /// <summary>Carrying something heavy.</summary>
        public float Burden;
        /// <summary>Slow down on stairs, by what <see cref="CharacterController.Grade"/> reads.</summary>
        public bool SlowOnGrade;
        /// <summary>How much say the character has (less while reeling from a blow).</summary>
        public float Control;
        /// <summary>Something heavy is being pushed: the way to it (x, z) and the share of speed left in that direction (1 is no resistance).</summary>
        public Vector2 PushDirection;
        public float PushScale;
        /// <summary>Ease the speed down towards <see cref="SlowTo"/> by this much, 0 to 1 (stooping on the move). It never speeds anything up.</summary>
        public float SlowWeight;
        public float SlowTo;

        public CharacterMove() { SlowWeight = 0f; SlowTo = 0f; Direction = default; Run = false; Anchored = false; AimAt = null; Pace = 1f; Burden = 1f; SlowOnGrade = false; Control = 1f; PushDirection = default; PushScale = 1f; }
    }

    /// <summary>
    /// A character on its feet: where it is, which way it faces and how it gets about (turning, walking and running, walls and ledges, wading and the current,
    /// easing up and down steps). It reads no input and draws nothing. Each step call <see cref="Walk"/> and then <see cref="Settle"/>; a game may change the
    /// state between them or set it outright (to sit, to reset). No allocation after construction.
    /// </summary>
    public sealed class CharacterController
    {
        readonly ICharacterTerrain _terrain;

        public CharacterController(ICharacterTerrain terrain) { _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain)); }

        public ICharacterTerrain Terrain => _terrain;

        // State. Fields, so a game can hold a reference to them.
        public Vector3 Position;
        /// <summary>Facing, radians about +Y; 0 faces +Z.</summary>
        public float Yaw;
        /// <summary>The height of the ground underfoot. <see cref="Position"/>.Y eases towards it.</summary>
        public float Ground;
        /// <summary>Water depth where the character is, world units.</summary>
        public float WaterDepth;
        /// <summary>The walking speed last used (kept while standing).</summary>
        public float Speed;
        /// <summary>The level velocity the character walked at in the last <see cref="Walk"/>.</summary>
        public Vector3 Velocity;
        public bool Moving;
        /// <summary>The share of the speed left by <see cref="CharacterMove.SlowWeight"/> in the last <see cref="Walk"/> (for the walk's playing rate); 1 when nothing slowed it.</summary>
        public float SlowFactor { get; private set; } = 1f;

        /// <summary>Which hand this character takes and throws with.</summary>
        public Handedness Handedness { get; set; } = Handedness.Either;

        public RunPosture Run { get; } = new RunPosture();
        public TerrainGrade Grade { get; } = new TerrainGrade();

        public float WalkSpeed { get; set; } = 2.4f;
        /// <summary>Radians a second: turning to the way walked, and to an aim.</summary>
        public float TurnRate { get; set; } = 9f;
        public float AimTurnRate { get; set; } = 14f;
        /// <summary>The character does not step off until it has turned to within this of the way asked.</summary>
        public float StepOffAngle { get; set; } = 1.2f;
        /// <summary>The share of speed lost at <see cref="WadeFullDepth"/>.</summary>
        public float WadeSlow { get; set; } = 0.45f;
        public float WadeFullDepth { get; set; } = 1.2f;
        /// <summary>No running in water this deep or deeper.</summary>
        public float NoRunDepth { get; set; } = 0.5f;
        /// <summary>The current carries the character in water deeper than this, at this share of its speed.</summary>
        public float DriftDepth { get; set; } = 0.4f;
        public float DriftScale { get; set; } = 0.35f;
        /// <summary>How quickly the body eases up or down to the ground.</summary>
        public float GroundEase { get; set; } = 14f;

        public Vector3 Forward => new Vector3(MathF.Sin(Yaw), 0f, MathF.Cos(Yaw));
        /// <summary>The character's own right (what a player sees as right from behind). Facing +Z that is -X.</summary>
        public Vector3 Right => new Vector3(-MathF.Cos(Yaw), 0f, MathF.Sin(Yaw));

        /// <summary>Stands the character on the ground at x, z.</summary>
        public void Place(float x, float z, float yaw)
        {
            Position = new Vector3(x, _terrain.HeightAt(x, z), z); Yaw = yaw; Ground = Position.Y; Velocity = Vector3.Zero; Moving = false;
        }

        /// <summary>Turns towards a facing, no faster than <paramref name="rate"/>. Returns how far there was to turn before this step.</summary>
        public float TurnTowards(float yaw, float rate, float dt)
        {
            float diff = MathHelper.WrapAngle(yaw - Yaw);
            Yaw += Math.Clamp(diff, -rate * dt, rate * dt);
            return diff;
        }

        public void Walk(in CharacterMove move, float dt)
        {
            var direction = move.Direction;
            Run.Update(dt, move.Run && direction != Vector2.Zero && !move.Anchored && WaterDepth < NoRunDepth);
            Moving = false; SlowFactor = 1f; var before = Position;
            Grade.Update(_terrain, Position, Forward, dt);
            bool aiming = move.AimAt.HasValue;
            if (!move.Anchored && direction != Vector2.Zero)
            {
                direction.Normalize();
                float diff = MathHelper.WrapAngle(MathF.Atan2(direction.X, direction.Y) - Yaw);
                if (!aiming) Yaw += Math.Clamp(diff, -TurnRate * dt, TurnRate * dt);
                if (aiming || MathF.Abs(diff) < StepOffAngle)
                {
                    Moving = true;
                    float surface = _terrain.WaterSurfaceAt(Position.X, Position.Z);
                    WaterDepth = surface < 0 ? 0f : Math.Max(0f, surface - Ground);
                    Speed = WalkSpeed * move.Pace * Run.Scale * (1f - WadeSlow * Math.Min(1f, WaterDepth / WadeFullDepth)) * move.Burden * (move.SlowOnGrade ? Grade.SpeedFactor : 1f) * move.Control;
                    if (move.SlowWeight > 0f && Speed > move.SlowTo)
                    {
                        float slowed = MathHelper.Lerp(Speed, move.SlowTo, Math.Min(1f, move.SlowWeight));
                        SlowFactor = slowed / Speed; Speed = slowed;
                    }
                    var step = direction * Speed * dt;
                    // Only the part of the step that goes into the thing being pushed is slowed, so the character can always step back or past it.
                    float into = Vector2.Dot(step, move.PushDirection);
                    if (move.PushScale < 1f && into > 0f) { step -= move.PushDirection * (into * (1f - move.PushScale)); Speed = step.Length() / Math.Max(1e-5f, dt); }
                    if (!Slide(step.X, step.Y, Ground)) Moving = false;
                }
            }
            Velocity = dt > 0f ? new Vector3((Position.X - before.X) / dt, 0f, (Position.Z - before.Z) / dt) : Vector3.Zero;
            if (move.AimAt.HasValue && !move.Anchored)
            {
                var to = move.AimAt.Value - Position;
                TurnTowards(MathF.Atan2(to.X, to.Z), AimTurnRate, dt);
            }
        }

        /// <summary>The current's pull and the ground underfoot, after <see cref="Walk"/>.</summary>
        public void Settle(bool anchored, float dt)
        {
            float surface = _terrain.WaterSurfaceAt(Position.X, Position.Z);
            WaterDepth = surface < 0 ? 0f : Math.Max(0f, surface - _terrain.HeightAt(Position.X, Position.Z));
            if (anchored) return;
            if (WaterDepth > DriftDepth)
            {
                var current = _terrain.CurrentAt(Position);
                var drift = new Vector2(current.X, current.Z) * DriftScale * dt;
                if (_terrain.Walkable(Position.X + drift.X, Position.Z + drift.Y, Ground)) { Position.X += drift.X; Position.Z += drift.Y; }
            }
            float ground = _terrain.HeightAt(Position.X, Position.Z);
            Ground = ground;
            Position.Y += (ground - Position.Y) * Math.Min(1f, GroundEase * dt);
        }

        /// <summary>Carries the body along (a blow, not a walk), but not through walls. <paramref name="extraClimb"/> lets it be thrown up a taller ledge than it walks.</summary>
        /// <summary>Whether the ground allows standing at a point, from the height stood on now (for something this character holds in front of them).</summary>
        public bool CanStand(Vector3 at) => _terrain.Walkable(at.X, at.Z, Ground);

        public void Carry(Vector3 step, float extraClimb = 0f) => Slide(step.X, step.Z, Ground + extraClimb);

        // The whole step, else each axis alone, so the character slides along walls.
        bool Slide(float dx, float dz, float from)
        {
            if (_terrain.Walkable(Position.X + dx, Position.Z + dz, from)) { Position.X += dx; Position.Z += dz; }
            else if (_terrain.Walkable(Position.X + dx, Position.Z, from)) Position.X += dx;
            else if (_terrain.Walkable(Position.X, Position.Z + dz, from)) Position.Z += dz;
            else return false;
            return true;
        }
    }
}
