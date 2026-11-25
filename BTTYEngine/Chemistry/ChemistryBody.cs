using Microsoft.Xna.Framework;

namespace BTTYEngine.Chemistry
{
    /// <summary>
    /// A non-voxel thing (crate, asteroid, arrow) that takes part in chemistry: it has a material, a position and a radius,
    /// and the same rules apply to it as to voxels. The simulation finds what it touches with overlap queries against the
    /// voxel world, so it does not need physics contacts (BEPU reports none for static terrain). Position is in world units.
    /// The owner moves it; chemistry only changes its element state and, on burn-out, its material.
    /// </summary>
    public sealed class ChemistryBody
    {
        public Vector3 Position;
        public float Radius = 0.5f;
        public byte Material;
        public object Tag;

        /// <summary>Element id that is burning on this body, 0 when it is not burning.</summary>
        public byte Fire { get; internal set; }
        public int BurnLeft { get; internal set; }
        public byte Wet { get; internal set; }
        /// <summary>True once the body has burnt out. Its Material has then been replaced by burnsInto (or 0).</summary>
        public bool Burnt { get; internal set; }

        public bool IsBurning => Fire != 0;

        public ChemistryBody(Vector3 position, float radius, byte material)
        {
            Position = position; Radius = radius; Material = material;
        }
    }
}
