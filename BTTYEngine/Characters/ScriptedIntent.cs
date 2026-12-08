using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    /// <summary>
    /// A script asking things of a character, in the same <see cref="CharacterIntent"/> a player's keys give, so the actions cannot tell the two apart.
    /// The script decides; what comes of it is simulated.
    /// </summary>
    public sealed class ScriptedIntent
    {
        Vector2? _goal;
        bool _run, _interact, _throw, _drop;

        /// <summary>How close counts as there.</summary>
        public float Arrive { get; set; } = 0.25f;
        public bool Walking => _goal.HasValue;

        public void WalkTo(float x, float z, bool run = false) { _goal = new Vector2(x, z); _run = run; }
        public void Stop() { _goal = null; _run = false; }
        public void PressInteract() => _interact = true;
        public void PressThrow() => _throw = true;
        public void PressDrop() => _drop = true;
        public void Reset() { Stop(); _interact = _throw = _drop = false; }

        /// <summary>This step's intent for a character standing at <paramref name="position"/>. A press is reported once.</summary>
        public CharacterIntent Read(Vector3 position)
        {
            var intent = new CharacterIntent();
            if (_goal.HasValue)
            {
                var to = _goal.Value - new Vector2(position.X, position.Z);
                if (to.Length() <= Arrive) Stop();
                else { intent.Move = Vector2.Normalize(to); intent.Run = _run; }
            }
            intent.InteractPressed = _interact;
            intent.ThrowPressed = _throw;
            intent.DropPressed = _drop;
            _interact = _throw = _drop = false;
            return intent;
        }
    }
}
