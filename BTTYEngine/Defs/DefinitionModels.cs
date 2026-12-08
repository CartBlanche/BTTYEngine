using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace BTTYEngine.Defs
{
    /// <summary>Raw JSON shape of a definitions file. Any of the three lists may be absent; several files merge.</summary>
    public sealed class DefinitionFile
    {
        [JsonPropertyName("elements")] public List<ElementEntry> Elements { get; set; }
        [JsonPropertyName("materials")] public List<MaterialEntry> Materials { get; set; }
        [JsonPropertyName("rules")] public List<RuleEntry> Rules { get; set; }
        [JsonPropertyName("fluids")] public List<FluidEntry> Fluids { get; set; }
        [JsonPropertyName("impacts")] public List<ImpactEntry> Impacts { get; set; }
        [JsonPropertyName("blasts")] public List<BlastEntry> Blasts { get; set; }
        [JsonPropertyName("strikes")] public List<StrikeEntry> Strikes { get; set; }
    }

    public sealed class ElementEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("tags")] public List<string> Tags { get; set; }
        [JsonPropertyName("plume")] public PlumeEntry Plume { get; set; }
        [JsonPropertyName("radiant")] public RadiantEntry Radiant { get; set; }
    }

    /// <summary>How hot air rises above something burning (optional, on an element such as fire). Absent or speed 0 means no updraft.</summary>
    public sealed class PlumeEntry
    {
        /// <summary>Upward air speed in world units per second at full strength.</summary>
        [JsonPropertyName("speed")] public float Speed { get; set; }
        /// <summary>How far the plume reaches above one burning cell, in world units (it grows with the square root of the burning cells in a column).</summary>
        [JsonPropertyName("height")] public float Height { get; set; } = 1f;
        /// <summary>Width of the plume at its base, in world units; it widens with height.</summary>
        [JsonPropertyName("radius")] public float Radius { get; set; } = 0.5f;
        /// <summary>Burning cells in one column that give full strength.</summary>
        [JsonPropertyName("countFull")] public float CountFull { get; set; } = 4f;
        /// <summary>Gust strength inside the plume as a fraction of speed: it wobbles what it carries and lets things fall out at the top. 0 (default) is a smooth steady updraft.</summary>
        [JsonPropertyName("turbulence")] public float Turbulence { get; set; }
    }

    /// <summary>How far a burning thing warms what stands near it (optional, on an element such as fire). Absent or radius 0 means no radiant heat.</summary>
    public sealed class RadiantEntry
    {
        /// <summary>Distance in world units beyond which the heat is gone (for one burning cell; it is the same for a group).</summary>
        [JsonPropertyName("radius")] public float Radius { get; set; }
        /// <summary>How strongly the heat adds up: the reading is 1 - exp(-scale * the sum), so a bigger scale saturates sooner.</summary>
        [JsonPropertyName("scale")] public float Scale { get; set; } = 0.35f;
    }

    public sealed class MaterialEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("tags")] public List<string> Tags { get; set; }
        /// <summary>0..1, chance multiplier when an element tries to ignite this material.</summary>
        [JsonPropertyName("flammability")] public float Flammability { get; set; }
        [JsonPropertyName("burnTicks")] public int BurnTicks { get; set; }
        /// <summary>Material id left behind after burning (optional).</summary>
        [JsonPropertyName("burnsInto")] public string BurnsInto { get; set; }
        /// <summary>0..1, how readily the material takes up liquids (wetness and accelerants). 1 = fully, 0 = not at all. Default 1.</summary>
        [JsonPropertyName("absorbency")] public float Absorbency { get; set; } = 1f;
        /// <summary>0..1, how easily liquid seeps through the material (used by Fluids). Default 0.</summary>
        [JsonPropertyName("porosity")] public float Porosity { get; set; }
        /// <summary>Kilograms per cubic metre. Decides whether a body made of it floats (below the fluid's density) or sinks. Default 1000.</summary>
        [JsonPropertyName("density")] public float Density { get; set; } = 1000f;
        /// <summary>Dry friction coefficient of the surface (stone about 0.6). 0 or absent means no data: nothing slips on it and grip logic ignores it.</summary>
        [JsonPropertyName("friction")] public float Friction { get; set; }
        /// <summary>0..1, how much of the approach speed comes back on a hard hit (stone about 0.2, rubber 0.8). Two surfaces use the higher value.</summary>
        [JsonPropertyName("restitution")] public float Restitution { get; set; }
        /// <summary>0..1, how strongly a rolling ball is slowed: it loses this fraction of g every second while on the ground (grass about 0.2, stone 0.05). The higher of ball and ground wins.</summary>
        [JsonPropertyName("rollingResistance")] public float RollingResistance { get; set; }
        /// <summary>Hits a cutting tool needs to remove one voxel (0 = cannot be cut).</summary>
        [JsonPropertyName("chopHits")] public int ChopHits { get; set; }
        /// <summary>How much of a blast a voxel of it soaks up, and what must arrive to destroy it.</summary>
        [JsonPropertyName("blastResistance")] public float BlastResistance { get; set; }
        /// <summary>0..1, fraction of friction lost when fully wet (wet stone is slicker than wet grass). Default 0.5.</summary>
        [JsonPropertyName("slipWet")] public float SlipWet { get; set; } = 0.5f;
        /// <summary>Seconds of full heat a dry body of this material takes to catch fire from heat alone. 0 or absent: it does not heat-ignite.</summary>
        [JsonPropertyName("ignitionHeat")] public float IgnitionHeat { get; set; }
        /// <summary>How many times faster full heat dries a wet body of this material than it dries on its own. Default 8.</summary>
        [JsonPropertyName("dryBoost")] public float DryBoost { get; set; } = 8f;
        /// <summary>A hit closing faster than this (m/s) breaks a thing made of it. 0 or absent: it does not break.</summary>
        [JsonPropertyName("shatterSpeed")] public float ShatterSpeed { get; set; }
        /// <summary>Optional "#RRGGBB" top colour used when painting this material.</summary>
        [JsonPropertyName("color")] public string Color { get; set; }
    }

    /// <summary>
    /// "source acts on target". Source must be an element (rule 3: materials never act on materials).
    /// Target may be a material (rule 1) or an element (rule 2).
    /// </summary>
    /// <summary>A kind of liquid and how its simulation and body coupling are tuned.</summary>
    public sealed class FluidEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        /// <summary>Element that acts on materials and fire when this liquid touches them (optional, for example "water").</summary>
        [JsonPropertyName("element")] public string Element { get; set; }
        [JsonPropertyName("density")] public float Density { get; set; } = 1000f;
        /// <summary>Sideways passes per step; more spreads faster and costs more. 1 to 8.</summary>
        [JsonPropertyName("spreadIterations")] public int SpreadIterations { get; set; } = 3;
        /// <summary>Cells holding this level or less that cannot spread dry up (of 1024 per full cell). 0 keeps every drop.</summary>
        [JsonPropertyName("filmEvaporation")] public int FilmEvaporation { get; set; }
        /// <summary>Resistance to a body moving through it, per second. Higher settles floating bodies sooner.</summary>
        [JsonPropertyName("linearDrag")] public float LinearDrag { get; set; } = 2.5f;
        [JsonPropertyName("angularDrag")] public float AngularDrag { get; set; } = 1.5f;
    }

    /// <summary>A hard hit between two materials throws off an element (steel on stone throws a spark). The materials are not changed; ordinary rules say what the element then does.</summary>
    public sealed class ImpactEntry
    {
        [JsonPropertyName("between")] public List<string> Between { get; set; }
        [JsonPropertyName("emits")] public string Emits { get; set; }
        /// <summary>Closing speed (m/s) the hit needs. The physics reports no hit below its own threshold.</summary>
        [JsonPropertyName("minSpeed")] public float MinSpeed { get; set; }
        [JsonPropertyName("chance")] public float Chance { get; set; } = 1f;
        /// <summary>How many voxels from the contact the element scatters (0 to 4).</summary>
        [JsonPropertyName("reach")] public int Reach { get; set; } = 1;
    }

    /// <summary>An explosion, as data on whatever explodes: see BlastCoupler.</summary>
    public sealed class BlastEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        /// <summary>World units the push, the knock and the shielding reach.</summary>
        [JsonPropertyName("radius")] public float Radius { get; set; }
        /// <summary>Strength at the centre, in the units of a material's blastResistance.</summary>
        [JsonPropertyName("power")] public float Power { get; set; }
        /// <summary>Newton seconds per square metre at the centre: what a body gets grows with the area it shows the blast, and its mass resists it.</summary>
        [JsonPropertyName("impulse")] public float Impulse { get; set; }
        [JsonPropertyName("upward")] public float Upward { get; set; } = 0.4f;
        [JsonPropertyName("maxSpeed")] public float MaxSpeed { get; set; } = 12f;
        /// <summary>A push that would give less speed than this does not stir the body at all.</summary>
        [JsonPropertyName("minSpeed")] public float MinSpeed { get; set; } = 0.3f;
        /// <summary>How fast the front is taken to travel, world units a second. Only reported (a hit's Delay): everything still happens at once.</summary>
        [JsonPropertyName("waveSpeed")] public float WaveSpeed { get; set; } = 340f;
        /// <summary>Speed an adult at the centre is knocked back at.</summary>
        [JsonPropertyName("knock")] public float Knock { get; set; }
        [JsonPropertyName("fireRadius")] public float FireRadius { get; set; }
        [JsonPropertyName("igniteChance")] public float IgniteChance { get; set; }
        /// <summary>Strength of the short burst of heat, as a number of burning cells.</summary>
        [JsonPropertyName("heat")] public float Heat { get; set; }
        [JsonPropertyName("craterRadius")] public int CraterRadius { get; set; }
        [JsonPropertyName("craterDepth")] public int CraterDepth { get; set; }
        /// <summary>Most pieces of the destroyed voxels thrown out as bodies.</summary>
        [JsonPropertyName("debris")] public int Debris { get; set; }
    }

    /// <summary>What a thrown thing does to a character it hits, by where it hits. The counterpart of a blast for a single blow.</summary>
    public sealed class StrikeEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        /// <summary>Mass times closing speed the hit needs to do anything.</summary>
        [JsonPropertyName("minMomentum")] public float MinMomentum { get; set; }
        [JsonPropertyName("head")] public StrikeRegionEntry Head { get; set; }
        [JsonPropertyName("torso")] public StrikeRegionEntry Torso { get; set; }
        [JsonPropertyName("arm")] public StrikeRegionEntry Arm { get; set; }
        [JsonPropertyName("leg")] public StrikeRegionEntry Leg { get; set; }
    }

    public sealed class StrikeRegionEntry
    {
        /// <summary>Speed an adult is knocked back at, as a blast's knock.</summary>
        [JsonPropertyName("knock")] public float Knock { get; set; }
        /// <summary>Seconds they stay dazed on their feet.</summary>
        [JsonPropertyName("stun")] public float Stun { get; set; }
        /// <summary>Whether a hit here that counts is the end of them.</summary>
        [JsonPropertyName("kill")] public bool Kill { get; set; }
    }

    public sealed class RuleEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("source")] public string Source { get; set; }
        [JsonPropertyName("target")] public string Target { get; set; }
        /// <summary>Free-form effect name interpreted by the system that owns the rule (for example "ignite", "extinguish").</summary>
        [JsonPropertyName("effect")] public string Effect { get; set; }
        [JsonPropertyName("chance")] public float Chance { get; set; } = 1f;
        /// <summary>Effect strength for effects that have one (for example how much "soak" multiplies ignition chance). Default 1.</summary>
        [JsonPropertyName("factor")] public float Factor { get; set; } = 1f;
    }

    [JsonSourceGenerationOptions(
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
        AllowTrailingCommas = true)]
    [JsonSerializable(typeof(DefinitionFile))]
    internal sealed partial class DefinitionJsonContext : JsonSerializerContext { }
}
