using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BTTYEngine.Diagnostics;

namespace BTTYEngine.Animation
{
    public sealed class TagBinding
    {
        public string Tag { get; init; }
        public AnimationClip Clip { get; init; }
        public LayerMode Mode { get; init; }
        public BoneMask Mask { get; init; }
        public float Weight { get; init; }
        public float BlendSeconds { get; init; }
    }

    public sealed class IkSlot
    {
        public string Slot { get; init; }
        public TwoBoneIk Chain { get; init; }
        public float BlendSeconds { get; init; }
    }

    /// <summary>
    /// Loads and validates animation bindings for one rig and its clips (codes ANM300 to ANM316). Bad data becomes coded diagnostics, never an
    /// exception or a half-built binding. A package tag with no binding is not an error here: a rig simply may not have art for every tag (the bridge
    /// reports it).
    /// </summary>
    public sealed class BindingDb
    {
        readonly Dictionary<string, TagBinding> _tags;
        readonly Dictionary<string, IkSlot> _slots;
        public IReadOnlyCollection<TagBinding> Tags => _tags.Values;
        public IReadOnlyCollection<IkSlot> Slots => _slots.Values;
        BindingDb(Dictionary<string, TagBinding> t, Dictionary<string, IkSlot> s) { _tags = t; _slots = s; }
        public bool TryTag(string tag, out TagBinding b) => _tags.TryGetValue(tag ?? "", out b);
        public bool TrySlot(string slot, out IkSlot s) => _slots.TryGetValue(slot ?? "", out s);

        public static LoadResult<BindingDb> Load(Skeleton rig, ClipDb clips, params (string name, Stream stream)[] sources)
        {
            var diags = new List<Diagnostic>();
            var tags = new Dictionary<string, TagBinding>(StringComparer.Ordinal); var slots = new Dictionary<string, IkSlot>(StringComparer.Ordinal);
            foreach (var (name, stream) in sources)
            {
                BindingFile file;
                try { file = JsonSerializer.Deserialize(stream, BindingJsonContext.Default.BindingFile); }
                catch (JsonException ex) { diags.Add(new Diagnostic(Severity.Error, "ANM300", "Invalid JSON: " + ex.Message, $"{name} line {ex.LineNumber + 1}")); continue; }
                if (file == null) { diags.Add(new Diagnostic(Severity.Error, "ANM300", "File is empty.", name)); continue; }

                foreach (var t in file.Tags ?? new List<TagBindingEntry>())
                {
                    if (t == null || string.IsNullOrWhiteSpace(t.Tag)) { diags.Add(new Diagnostic(Severity.Error, "ANM301", "A tag binding has no tag.", name)); continue; }
                    string where = $"{name}: tag '{t.Tag}'";
                    if (tags.ContainsKey(t.Tag)) { diags.Add(new Diagnostic(Severity.Error, "ANM302", "Duplicate tag binding.", where)); continue; }
                    if (string.IsNullOrWhiteSpace(t.Clip) || !clips.TryClip(t.Clip, out var clip)) { diags.Add(new Diagnostic(Severity.Error, "ANM303", $"Unknown clip '{t.Clip}'.", where)); continue; }
                    string mode = (t.Mode ?? "override").ToLowerInvariant();
                    if (mode != "override" && mode != "additive") { diags.Add(new Diagnostic(Severity.Error, "ANM304", "mode must be 'override' or 'additive'.", where)); continue; }
                    if (mode == "additive" != clip.Additive) { diags.Add(new Diagnostic(Severity.Error, "ANM305", $"mode '{mode}' does not match the clip '{t.Clip}' (additive: {clip.Additive}).", where)); continue; }
                    if (!(t.Weight >= 0f && t.Weight <= 2f)) { diags.Add(new Diagnostic(Severity.Error, "ANM306", "weight must be within 0 to 2.", where)); continue; }
                    if (!(t.BlendSeconds >= 0f && t.BlendSeconds <= 10f)) { diags.Add(new Diagnostic(Severity.Error, "ANM307", "blendSeconds must be within 0 to 10.", where)); continue; }
                    BoneMask mask = null;
                    if (t.Mask != null && t.Mask.Count > 0)
                    {
                        var missing = t.Mask.FirstOrDefault(j => rig.IndexOf(j) < 0);
                        if (missing != null) { diags.Add(new Diagnostic(Severity.Error, "ANM308", $"Unknown mask joint '{missing}'.", where)); continue; }
                        mask = BoneMask.Subtree(rig, t.Mask.ToArray());
                    }
                    else if (mode == "override") diags.Add(new Diagnostic(Severity.Warning, "ANM309", "An override layer without a mask replaces the whole body (legs and all).", where));
                    tags.Add(t.Tag, new TagBinding { Tag = t.Tag, Clip = clip, Mode = mode == "additive" ? LayerMode.Additive : LayerMode.Override, Mask = mask, Weight = t.Weight, BlendSeconds = t.BlendSeconds });
                }

                foreach (var s in file.IkSlots ?? new List<IkSlotEntry>())
                {
                    if (s == null || string.IsNullOrWhiteSpace(s.Slot)) { diags.Add(new Diagnostic(Severity.Error, "ANM310", "An IK slot has no name.", name)); continue; }
                    string where = $"{name}: ikSlot '{s.Slot}'";
                    if (slots.ContainsKey(s.Slot)) { diags.Add(new Diagnostic(Severity.Error, "ANM311", "Duplicate IK slot.", where)); continue; }
                    if (s.Chain == null || s.Chain.Count != 3) { diags.Add(new Diagnostic(Severity.Error, "ANM312", "chain must name exactly three joints, root to tip.", where)); continue; }
                    var missing = s.Chain.FirstOrDefault(j => rig.IndexOf(j) < 0);
                    if (missing != null) { diags.Add(new Diagnostic(Severity.Error, "ANM313", $"Unknown joint '{missing}'.", where)); continue; }
                    if (rig.Joints[rig.IndexOf(s.Chain[1])].Parent != rig.IndexOf(s.Chain[0]) || rig.Joints[rig.IndexOf(s.Chain[2])].Parent != rig.IndexOf(s.Chain[1]))
                    { diags.Add(new Diagnostic(Severity.Error, "ANM314", "chain joints must each be the parent of the next.", where)); continue; }
                    if (!(s.BlendSeconds >= 0f && s.BlendSeconds <= 10f)) { diags.Add(new Diagnostic(Severity.Error, "ANM315", "blendSeconds must be within 0 to 10.", where)); continue; }
                    slots.Add(s.Slot, new IkSlot { Slot = s.Slot, Chain = new TwoBoneIk(rig, s.Chain[0], s.Chain[1], s.Chain[2]), BlendSeconds = s.BlendSeconds });
                }
            }
            if (tags.Count == 0 && slots.Count == 0 && !diags.Any(d => d.Severity == Severity.Error)) diags.Add(new Diagnostic(Severity.Warning, "ANM316", "The bindings define nothing.", ""));
            return new LoadResult<BindingDb>(diags.Any(d => d.Severity == Severity.Error) ? null : new BindingDb(tags, slots), diags);
        }

        public static LoadResult<BindingDb> LoadFromFiles(Skeleton rig, ClipDb clips, params string[] paths)
        {
            var streams = new List<(string, Stream)>(); var diags = new List<Diagnostic>();
            try
            {
                foreach (var p in paths)
                    try { streams.Add((p, File.OpenRead(p))); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { diags.Add(new Diagnostic(Severity.Error, "ANM300", ex.Message, p)); }
                var r = Load(rig, clips, streams.ToArray());
                diags.AddRange(r.Diagnostics);
                return new LoadResult<BindingDb>(diags.Any(d => d.Severity == Severity.Error) ? null : r.Value, diags);
            }
            finally { foreach (var (_, s) in streams) s.Dispose(); }
        }
    }
}
