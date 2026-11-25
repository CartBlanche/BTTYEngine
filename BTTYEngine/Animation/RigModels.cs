using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BTTYEngine.Animation
{
    /// <summary>Raw JSON shape of a rig file (see <see cref="RigDb"/>). Sizes, pivots and offsets are in voxel cells.</summary>
    public sealed class RigFile
    {
        [JsonPropertyName("rigs")] public List<RigEntry> Rigs { get; set; }
    }

    public sealed class RigEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("parts")] public List<PartEntry> Parts { get; set; }
        [JsonPropertyName("joints")] public List<JointEntry> Joints { get; set; }
    }

    public sealed class PartEntry
    {
        [JsonPropertyName("name")] public string Name { get; set; }
        /// <summary>[x, y, z] voxel counts.</summary>
        [JsonPropertyName("size")] public int[] Size { get; set; }
        [JsonPropertyName("color")] public string Color { get; set; }
        /// <summary>Where the part turns, as [x, y, z] in voxel cell coordinates (may be fractional; 0 is the centre of the first cell).</summary>
        [JsonPropertyName("pivot")] public float[] Pivot { get; set; }
        /// <summary>Optional single voxels painted a different colour (eyes, hands, buttons).</summary>
        [JsonPropertyName("marks")] public List<MarkEntry> Marks { get; set; }
        /// <summary>Fraction (0 to 0.2) to shrink the part sideways about its pivot axis. Use about 0.04 on a part that tucks into the one above it, so the overlap does not flicker.</summary>
        [JsonPropertyName("inset")] public float Inset { get; set; }
        /// <summary>Take the part's voxels from a model in a MagicaVoxel file instead of a box (then leave out size, color and marks).</summary>
        [JsonPropertyName("vox")] public VoxRefEntry Vox { get; set; }
    }

    public sealed class VoxRefEntry
    {
        /// <summary>Path of the .vox file, relative to the rig file.</summary>
        [JsonPropertyName("file")] public string File { get; set; }
        /// <summary>Name of the model in that file (its scene-graph name).</summary>
        [JsonPropertyName("model")] public string Model { get; set; }
    }

    public sealed class MarkEntry
    {
        [JsonPropertyName("at")] public int[] At { get; set; }
        [JsonPropertyName("color")] public string Color { get; set; }
    }

    public sealed class JointEntry
    {
        [JsonPropertyName("name")] public string Name { get; set; }
        /// <summary>Name of the parent joint; empty for the root.</summary>
        [JsonPropertyName("parent")] public string Parent { get; set; }
        /// <summary>Position of this joint relative to its parent joint, [x, y, z] in voxel cells, when the parent is in its rest pose.</summary>
        [JsonPropertyName("offset")] public float[] Offset { get; set; }
        /// <summary>Name of the part drawn at this joint (optional: a joint may be a pure pivot).</summary>
        [JsonPropertyName("part")] public string Part { get; set; }
        /// <summary>Optional allowed range of the joint's local rotation, in degrees per axis: pitch about X, yaw about Y, roll about Z. An axis left out is unlimited.</summary>
        [JsonPropertyName("limits")] public LimitsEntry Limits { get; set; }
    }

    public sealed class LimitsEntry
    {
        [JsonPropertyName("x")] public float[] X { get; set; }
        [JsonPropertyName("y")] public float[] Y { get; set; }
        [JsonPropertyName("z")] public float[] Z { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
    [JsonSerializable(typeof(RigFile))]
    internal sealed partial class RigJsonContext : JsonSerializerContext { }
}
