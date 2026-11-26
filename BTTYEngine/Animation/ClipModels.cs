using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BTTYEngine.Animation
{
    /// <summary>Raw JSON shape of a clip file (see <see cref="ClipDb"/>).</summary>
    public sealed class ClipFile
    {
        [JsonPropertyName("clips")] public List<ClipEntry> Clips { get; set; }
    }

    public sealed class ClipEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        /// <summary>Length in seconds.</summary>
        [JsonPropertyName("duration")] public float Duration { get; set; }
        [JsonPropertyName("loop")] public bool Loop { get; set; }
        /// <summary>An additive clip stores changes relative to the rest pose (rotation 0 = no change) and is laid over another animation.</summary>
        [JsonPropertyName("additive")] public bool Additive { get; set; }
        /// <summary>Joint name to keyframes. A joint with no track keeps its rest rotation (or no change, for an additive clip).</summary>
        [JsonPropertyName("tracks")] public Dictionary<string, List<RotationKey>> Tracks { get; set; }
        /// <summary>Movement of the root joint, in voxel cells.</summary>
        [JsonPropertyName("root")] public List<PositionKey> Root { get; set; }
        /// <summary>
        /// Optional foot contacts: joint name (an ankle) to the stretches of the cycle in which it carries weight, each [start, end] as a fraction of the clip
        /// (0 to 1). An end past 1 wraps round to the start (a stance from 0.7 to 1.2 runs to the end and on to 0.2 of the next cycle).
        /// </summary>
        [JsonPropertyName("contacts")] public Dictionary<string, List<float[]>> Contacts { get; set; }
    }

    public sealed class RotationKey
    {
        [JsonPropertyName("t")] public float T { get; set; }
        /// <summary>[pitch about X, yaw about Y, roll about Z] in degrees.</summary>
        [JsonPropertyName("euler")] public float[] Euler { get; set; }
    }

    public sealed class PositionKey
    {
        [JsonPropertyName("t")] public float T { get; set; }
        [JsonPropertyName("pos")] public float[] Pos { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
    [JsonSerializable(typeof(ClipFile))]
    internal sealed partial class ClipJsonContext : JsonSerializerContext { }
}
