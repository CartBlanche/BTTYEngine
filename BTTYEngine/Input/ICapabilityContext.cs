namespace BTTYEngine
{
    /// <summary>
    /// Anything that can say what the player may currently do. The input manager asks it whether an action's required capability is available, so a
    /// game never has to test "may I fire?" in its own input code. <see cref="Osmosis.OsmosisCapabilityContext"/> answers from what Osmosis resolved;
    /// a game without Osmosis can supply its own.
    /// </summary>
    public interface ICapabilityContext
    {
        bool Has(string capabilityId);
    }
}
