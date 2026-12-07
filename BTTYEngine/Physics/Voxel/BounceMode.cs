namespace BTTYEngine.Physics
{
    /// <summary>How the voxel physics makes bodies with a <see cref="BodySpec.Restitution"/> bounce.</summary>
    public enum BounceMode : byte
    {
        /// <summary>After a hard hit (terrain or body) the two sides are given restitution x the approach speed along the normal, shared by mass (the default).</summary>
        Impulse,
        /// <summary>The contact spring is made softer and lightly damped (BEPU's own recipe): works body against body, but is approximate and sinks in a little.</summary>
        Spring,
    }
}
