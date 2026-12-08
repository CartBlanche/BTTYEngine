namespace BTTYEngine.Characters
{
    /// <summary>
    /// Which hand a character uses. Characters are ambidextrous unless a game says otherwise: the hand nearest a thing takes it, and throws it.
    /// </summary>
    public enum Handedness : byte { Either, Right, Left }

    public static class Hands
    {
        /// <summary>+1 for the right hand, -1 for the left. <paramref name="nearer"/> is how far the thing is to the character's right (negative: left).</summary>
        public static float Choose(Handedness handedness, float nearer) =>
            handedness == Handedness.Right ? 1f : handedness == Handedness.Left ? -1f : nearer >= 0f ? 1f : -1f;
    }
}
