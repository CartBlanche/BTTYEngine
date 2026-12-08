using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    /// <summary>Where a character's aim comes from.</summary>
    public enum AimKind : byte
    {
        /// <summary>No aim: act straight ahead.</summary>
        None,
        /// <summary>The point under the mouse pointer; whoever draws the screen works it out.</summary>
        Pointer,
        /// <summary>A direction and reach on the ground (<see cref="CharacterIntent.AimStick"/>), as from a right stick.</summary>
        Stick,
        /// <summary>A world position (<see cref="CharacterIntent.AimPoint"/>), as from a script.</summary>
        Point,
    }

    /// <summary>
    /// What a character is being asked to do this step, whoever is asking: a player's keys or pad, or a script. It names no keys and decides nothing; the actions
    /// that read it decide what is possible. <c>Pressed</c> fields are true only on the step the request is first made.
    /// </summary>
    public struct CharacterIntent
    {
        /// <summary>The way to walk, world x and z. Only the direction counts; zero is stand still.</summary>
        public Vector2 Move;
        /// <summary>The player is holding a direction themselves: this takes the character back from an automatic walk (to a chair, to an item).</summary>
        public bool Steering;
        public bool Run;
        public bool InteractPressed;
        public bool DropPressed;
        public bool ReloadPressed;
        /// <summary>Fire, swing or use what is held.</summary>
        public bool Use;
        public bool UsePressed;
        public bool Throw;
        public bool ThrowPressed;
        public AimKind Aim;
        /// <summary>World x and z, length 0 to 1: the way to aim and how far.</summary>
        public Vector2 AimStick;
        public Vector3 AimPoint;
    }
}
