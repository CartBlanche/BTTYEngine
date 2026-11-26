using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BTTYEngine.Osmosis
{
    /// <summary>Raw JSON shape of an Osmosis file. Several files merge. The two registries are optional: when present they restrict the ids packages may use.</summary>
    public sealed class OsmosisFile
    {
        [JsonPropertyName("packages")] public List<PackageEntry> Packages { get; set; }
        /// <summary>Allowed capability ids. When any file lists some, a package using an id outside the registry is rejected.</summary>
        [JsonPropertyName("capabilityRegistry")] public List<string> CapabilityRegistry { get; set; }
        /// <summary>Allowed character condition flags (for example "grounded", "handsFree").</summary>
        [JsonPropertyName("flagRegistry")] public List<string> FlagRegistry { get; set; }
    }

    public sealed class PackageEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("displayName")] public string DisplayName { get; set; }
        [JsonPropertyName("sourceKind")] public string SourceKind { get; set; } = "item";
        [JsonPropertyName("priority")] public int Priority { get; set; }
        [JsonPropertyName("conflictGroup")] public string ConflictGroup { get; set; }
        [JsonPropertyName("stackMode")] public string StackMode { get; set; } = "exclusive";
        /// <summary>Reserved for occupancy (a chair seat, a door). Validated, not yet used.</summary>
        [JsonPropertyName("slots")] public int Slots { get; set; }
        [JsonPropertyName("activationRules")] public ActivationRulesEntry ActivationRules { get; set; }
        [JsonPropertyName("evictionRules")] public EvictionRulesEntry EvictionRules { get; set; }
        [JsonPropertyName("capabilities")] public List<CapabilityEntry> Capabilities { get; set; }
        /// <summary>Free numeric tuning data the game or an engine system reads from the package (for example the entry mark of a staircase). Values must be finite.</summary>
        [JsonPropertyName("params")] public Dictionary<string, float> Params { get; set; }
    }

    public sealed class ActivationRulesEntry
    {
        [JsonPropertyName("enterRadius")] public float EnterRadius { get; set; }
        [JsonPropertyName("exitRadius")] public float ExitRadius { get; set; }
        [JsonPropertyName("requiresLineOfSight")] public bool RequiresLineOfSight { get; set; }
        [JsonPropertyName("requiresContact")] public bool RequiresContact { get; set; }
    }

    public sealed class EvictionRulesEntry
    {
        [JsonPropertyName("lingerSeconds")] public float LingerSeconds { get; set; }
        /// <summary>0 means no hard limit: only the exit radius and linger apply.</summary>
        [JsonPropertyName("hardEvictDistance")] public float HardEvictDistance { get; set; }
    }

    public sealed class CapabilityEntry
    {
        [JsonPropertyName("capabilityId")] public string CapabilityId { get; set; }
        [JsonPropertyName("inputHints")] public List<string> InputHints { get; set; }
        [JsonPropertyName("conditions")] public List<string> Conditions { get; set; }
        [JsonPropertyName("animationTags")] public List<string> AnimationTags { get; set; }
        [JsonPropertyName("ikHints")] public Dictionary<string, string> IkHints { get; set; }
        [JsonPropertyName("cooldownSeconds")] public float CooldownSeconds { get; set; }
        /// <summary>Optional: this capability competes in this group instead of the package's own. Lets a package grant several capabilities that must not block one another.</summary>
        [JsonPropertyName("conflictGroup")] public string ConflictGroup { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
    [JsonSerializable(typeof(OsmosisFile))]
    internal sealed partial class OsmosisJsonContext : JsonSerializerContext { }
}
