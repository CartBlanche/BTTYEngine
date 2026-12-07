namespace BTTYEngine.Physics
{
    /// <summary>How the voxel physics makes bodies with a <see cref="BodySpec.Restitution"/> bounce.</summary>
    public enum BounceMode : byte
    {
        /// <summary>After a hard terrain hit the body's normal velocity is set to restitution x the approach speed (exact, terrain only).</summary>
        Impulse,
        /// <summary>The contact spring is made softer and lightly damped (BEPU's own recipe): works body against body, but is approximate and sinks in a little.</summary>
        Spring,
    }
}
