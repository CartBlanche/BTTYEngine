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
        /// <summary>Standing height, 0 for a point or ball. A body with a height has <see cref="Position"/> at its centre and a <see cref="FireLevel"/>.</summary>
        public float Height;
        /// <summary>When true the owner sets <see cref="Wet"/> (it is a plain property for that) (a hero with wetness per part) and the simulation never drains it.</summary>
        public bool WetManaged;
        public byte Material;
        public object Tag;

        /// <summary>Element id that is burning on this body, 0 when it is not burning.</summary>
        public byte Fire { get; internal set; }
        public int BurnLeft { get; internal set; }
        /// <summary>0 to 1: how close a dry body is to catching fire from heat alone. Rises only while it is dry and in the heat.</summary>
        public float Heat { get; internal set; }
        /// <summary>The strongest radiant heat on the body at the last exposure, 0 to 1.</summary>
        public float Exposure { get; internal set; }
        /// <summary>How high the flames reach, 0 at the feet to 1 at the head. Starts where the heat reached the body and climbs while it burns. 0 when not burning or without a height.</summary>
        public float FireLevel { get; internal set; }
        public byte Wet { get; set; }
        /// <summary>True once the body has burnt out. Its Material has then been replaced by burnsInto (or 0).</summary>
        public bool Burnt { get; internal set; }

        public bool IsBurning => Fire != 0;

        public ChemistryBody(Vector3 position, float radius, byte material)
        {
            Position = position; Radius = radius; Material = material;
        }
    }
}
