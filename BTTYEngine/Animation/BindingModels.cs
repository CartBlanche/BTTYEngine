using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Raw JSON shape of an animation bindings file: how the intent a knowledge package carries (its <c>animationTags</c> and <c>ikHints</c>) turns into
    /// layers and limb targets on one rig. Osmosis only says what the character can do; this file says what that looks like on this body.
    /// </summary>
    public sealed class BindingFile
    {
        [JsonPropertyName("tags")] public List<TagBindingEntry> Tags { get; set; }
        [JsonPropertyName("ikSlots")] public List<IkSlotEntry> IkSlots { get; set; }
    }

    /// <summary>An animation tag such as "aim_pistol": while any granted capability carries it, a clip layer is switched on.</summary>
    public sealed class TagBindingEntry
    {
        [JsonPropertyName("tag")] public string Tag { get; set; }
        [JsonPropertyName("clip")] public string Clip { get; set; }
        /// <summary>"override" (the default) or "additive".</summary>
        [JsonPropertyName("mode")] public string Mode { get; set; } = "override";
        /// <summary>Joints whose subtrees the layer touches (for example the right shoulder). Leave out for the whole body, which suits additive clips.</summary>
        [JsonPropertyName("mask")] public List<string> Mask { get; set; }
        [JsonPropertyName("weight")] public float Weight { get; set; } = 1f;
        [JsonPropertyName("blendSeconds")] public float BlendSeconds { get; set; } = 0.25f;
    }

    /// <summary>An IK hint key such as "rightHand" or "feet": which chain of joints reaches for the socket the hint names.</summary>
    public sealed class IkSlotEntry
    {
        [JsonPropertyName("slot")] public string Slot { get; set; }
        /// <summary>Three joints from root to tip, each the parent of the next (shoulder, elbow, hand).</summary>
        [JsonPropertyName("chain")] public List<string> Chain { get; set; }
        [JsonPropertyName("blendSeconds")] public float BlendSeconds { get; set; } = 0.2f;
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
    [JsonSerializable(typeof(BindingFile))]
    internal sealed partial class BindingJsonContext : JsonSerializerContext { }
}
