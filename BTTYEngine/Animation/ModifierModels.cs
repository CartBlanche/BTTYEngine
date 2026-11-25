using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BTTYEngine.Animation
{
    /// <summary>Raw JSON shape of a modifier preset file (see <see cref="ModifierDb"/>).</summary>
    public sealed class ModifierFile
    {
        [JsonPropertyName("modifiers")] public List<ModifierEntry> Modifiers { get; set; }
    }

    /// <summary>One named additive condition: a tremor or sway on chosen joints, plus an optional held posture. Drunk, zombie, cold and palsy are all this.</summary>
    public sealed class ModifierEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        /// <summary>Main frequency of the movement, in cycles per second (0.05 to 30).</summary>
        [JsonPropertyName("hertz")] public float Hertz { get; set; } = 5f;
        /// <summary>Size of the movement in radians at weight 1.</summary>
        [JsonPropertyName("amplitude")] public float Amplitude { get; set; } = 0.03f;
        /// <summary>0 is a pure regular wave; 1 is mostly irregular (the size and speed wander).</summary>
        [JsonPropertyName("irregularity")] public float Irregularity { get; set; }
        /// <summary>Joints that move, each with a weight and an axis mix.</summary>
        [JsonPropertyName("joints")] public Dictionary<string, JointMotionEntry> Joints { get; set; }
        /// <summary>A constant posture added on top, as euler [pitch X, yaw Y, roll Z] degrees per joint (a zombie's stoop and reaching arms).</summary>
        [JsonPropertyName("bias")] public Dictionary<string, float[]> Bias { get; set; }
        /// <summary>Up and down movement of the whole body, in voxel cells, at the main frequency.</summary>
        [JsonPropertyName("rootBob")] public float RootBob { get; set; }
        /// <summary>Side to side movement of the whole body, in voxel cells, at the main frequency (a drunk's sway).</summary>
        [JsonPropertyName("rootSway")] public float RootSway { get; set; }
    }

    public sealed class JointMotionEntry
    {
        /// <summary>How strongly this joint takes part, 0 to 2 (1 = the preset's amplitude).</summary>
        [JsonPropertyName("weight")] public float Weight { get; set; } = 1f;
        /// <summary>[pitch X, yaw Y, roll Z] mix, each 0 to 2.</summary>
        [JsonPropertyName("axes")] public float[] Axes { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
    [JsonSerializable(typeof(ModifierFile))]
    internal sealed partial class ModifierJsonContext : JsonSerializerContext { }
}
