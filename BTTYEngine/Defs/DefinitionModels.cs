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
    }

    public sealed class ElementEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("tags")] public List<string> Tags { get; set; }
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
        /// <summary>Optional "#RRGGBB" top colour used when painting this material.</summary>
        [JsonPropertyName("color")] public string Color { get; set; }
    }

    /// <summary>
    /// "source acts on target". Source must be an element (rule 3: materials never act on materials).
    /// Target may be a material (rule 1) or an element (rule 2).
    /// </summary>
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
