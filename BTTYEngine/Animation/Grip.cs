using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Answers "how much grip is there under this point?" for the feet. Separate from <see cref="IGroundProbe"/> so no ground probe changes.
    /// A voxel world with chemistry reads the material, wetness and any slippery coating; the harness uses a fixed value. Must not allocate.
    /// </summary>
    public interface IGripProbe
    {
        /// <summary>Friction coefficient at the surface point. False when there is no data (nothing slips there).</summary>
        bool TryGrip(float x, float z, float surfaceY, out float mu);
    }

    /// <summary>The same grip everywhere (the control case for every measurement).</summary>
    public sealed class UniformGrip : IGripProbe
    {
        public float Mu;
        public UniformGrip(float mu) { Mu = mu; }
        public bool TryGrip(float x, float z, float surfaceY, out float mu) { mu = Mu; return Mu > 0f; }
    }

    /// <summary>Slope of the ground along the heading.</summary>
    public static class GroundSlope
    {
        /// <summary>Drop per unit of horizontal distance looking <paramref name="distance"/> ahead: positive going down, negative going up, 0 when unknown.</summary>
        public static float Down(IGroundProbe ground, Vector3 position, Vector3 heading, float distance)
        {
            if (ground == null || distance <= 0f) return 0f;
            var h = new Vector3(heading.X, 0f, heading.Z);
            if (h.LengthSquared() < 1e-6f) return 0f;
            h.Normalize();
            float top = position.Y + 1f, bottom = position.Y - 1.5f;
            if (!ground.TryGround(position.X, position.Z, top, bottom, out var here)) return 0f;
            if (!ground.TryGround(position.X + h.X * distance, position.Z + h.Z * distance, top, bottom, out var ahead)) return 0f;
            return (here.Height - ahead.Height) / distance;
        }
    }

    /// <summary>
    /// How much grip a footfall needs: a base, plus speed, plus turning, plus the slope (more going down, less going up). Every constant is
    /// data (package params) and is a first guess to tune by feel. The hero slips when the grip needed is more than the grip there is.
    /// </summary>
    public sealed class SlipModel
    {
        /// <summary>Grip needed standing or creeping on the flat.</summary>
        public float Base { get; set; } = 0.10f;
        /// <summary>Extra grip needed per multiple of <see cref="ReferenceSpeed"/>.</summary>
        public float KSpeed { get; set; } = 0.07f;
        /// <summary>Extra grip needed per radian per second of turning, per multiple of <see cref="ReferenceSpeed"/>.</summary>
        public float KTurn { get; set; } = 0.04f;
        /// <summary>The turn rate (radians per second) beyond which turning harder asks for no more grip. A game that snaps the heading round would otherwise slip on every turn.</summary>
        public float MaxTurnRate { get; set; } = 3f;
        /// <summary>Extra grip needed per unit of downward gradient (a negative gradient, going up, reduces it).</summary>
        public float SlopeK { get; set; } = 0.20f;
        /// <summary>The walking speed (world units per second) that counts as 1.</summary>
        public float ReferenceSpeed { get; set; } = 2.4f;

        public float Needed(float speed, float turnRate, float gradientDown)
        {
            float r = Math.Max(0f, speed) / Math.Max(0.01f, ReferenceSpeed);
            return Math.Max(0f, Base + KSpeed * r + KTurn * Math.Min(Math.Abs(turnRate), MaxTurnRate) * r + SlopeK * gradientDown);
        }

        /// <summary>The speed at which the grip needed equals <paramref name="mu"/>. 0 when even creeping slips; infinity when nothing speeds it up.</summary>
        public float SlipSpeed(float mu, float turnRate, float gradientDown)
        {
            float room = mu - Base - SlopeK * gradientDown;
            if (room <= 0f) return 0f;
            float perUnit = (KSpeed + KTurn * Math.Min(Math.Abs(turnRate), MaxTurnRate)) / Math.Max(0.01f, ReferenceSpeed);
            return perUnit <= 0f ? float.PositiveInfinity : room / perUnit;
        }
    }

    /// <summary>What one footfall's check found.</summary>
    public readonly struct SlipEvent
    {
        public readonly float Time, Speed, Needed, Grip, Margin;
        public readonly bool Descending;
        public SlipEvent(float time, float speed, float needed, float grip, bool descending)
        { Time = time; Speed = speed; Needed = needed; Grip = grip; Margin = grip - needed; Descending = descending; }
        public bool Slipped => Margin < 0f;
    }

    /// <summary>
    /// Checks each footfall against the grip there and reports. The engine reports, the game decides: nothing here moves the hero.
    /// <see cref="Slipped"/> is raised once per episode (not on every step while grip stays low): it re-arms after a safe footfall or the cooldown.
    /// </summary>
    public sealed class SlipMonitor
    {
        public SlipModel Model { get; set; } = new SlipModel();
        /// <summary>Margin a footfall needs before a new episode may start again.</summary>
        public float Hysteresis { get; set; } = 0.03f;
        /// <summary>Seconds before the event may be raised again even without a safe footfall in between.</summary>
        public float Cooldown { get; set; } = 1.0f;

        public SlipEvent Last { get; private set; }
        public bool HasLast { get; private set; }
        public int Episodes { get; private set; }

        /// <summary>Raised once per slipping episode.</summary>
        public event Action<SlipEvent> Slipped;

        bool _inEpisode; float _lastRaise = float.NegativeInfinity;

        public void Reset() { HasLast = false; _inEpisode = false; _lastRaise = float.NegativeInfinity; Episodes = 0; }

        /// <summary>One footfall: the time, ground speed, turn rate, downward gradient there and the grip. Pass mu 0 or less for "no data".</summary>
        public SlipEvent Footfall(float time, float speed, float turnRate, float gradientDown, float mu)
        {
            if (mu <= 0f) { _inEpisode = false; return default; }
            var e = new SlipEvent(time, speed, Model.Needed(speed, turnRate, gradientDown), mu, gradientDown > 0f);
            Last = e; HasLast = true;
            if (e.Slipped)
            {
                if (!_inEpisode || time - _lastRaise >= Cooldown)
                {
                    _inEpisode = true; _lastRaise = time; Episodes++;
                    Slipped?.Invoke(e);
                }
            }
            else if (e.Margin > Hysteresis) _inEpisode = false;
            return e;
        }
    }

    /// <summary>Finds the moments a foot touches down in a clip's contact data (a foot that was in the air is planted now).</summary>
    public sealed class FootfallDetector
    {
        bool _l, _r, _init;
        public void Reset() { _init = false; }

        /// <summary>Call once a frame. Returns true when either foot touched down since the last call; the flags say which.</summary>
        public bool Update(IContactSource contacts, float clipTime, out bool left, out bool right)
        {
            bool l = contacts.Planted(true, clipTime), r = contacts.Planted(false, clipTime);
            left = _init && l && !_l; right = _init && r && !_r;
            _l = l; _r = r; _init = true;
            return left || right;
        }
    }
}
