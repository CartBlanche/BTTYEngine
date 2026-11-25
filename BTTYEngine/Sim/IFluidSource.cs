namespace BTTYEngine.Sim
{
    /// <summary>
    /// What other systems (chemistry) need to know about a liquid, without depending on how it is simulated. Cells use voxel coordinates.
    /// Levels run from 0 (dry) to <c>FluidSim.MaxLevel</c> (a full cell).
    /// </summary>
    public interface IFluidSource
    {
        /// <summary>How much liquid is in the cell, 0 when dry.</summary>
        int WaterLevel(int x, int y, int z);

        /// <summary>Takes up to <paramref name="amount"/> out of the cell (evaporation, drinking, scooping). Returns what was actually taken.</summary>
        int TakeWater(int x, int y, int z, int amount);
    }
}
