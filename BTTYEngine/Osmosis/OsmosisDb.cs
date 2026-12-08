using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using BTTYEngine.Diagnostics;

namespace BTTYEngine.Osmosis
{
    /// <summary>
    /// Loads, validates and holds knowledge packages. Never throws for bad data: every problem becomes a coded diagnostic
    /// (spec rule 7, "fail loudly"), and a package with any error is left out of the database.
    /// </summary>
    public sealed class OsmosisDb
    {
        /// <summary>Dotted, lowercase, at least two segments: movement.stairs.up</summary>
        static readonly Regex IdPattern = new Regex(@"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        readonly Dictionary<string, KnowledgePackage> _byId;
        public IReadOnlyList<KnowledgePackage> Packages { get; }
        public IReadOnlyCollection<string> CapabilityRegistry { get; }
        public IReadOnlyCollection<string> FlagRegistry { get; }

        OsmosisDb(List<KnowledgePackage> packages, SortedSet<string> capabilities, SortedSet<string> flags)
        {
            Packages = packages;
            _byId = packages.ToDictionary(p => p.Id, StringComparer.Ordinal);
            CapabilityRegistry = capabilities; FlagRegistry = flags;
        }

        public static readonly OsmosisDb Empty = new OsmosisDb(new List<KnowledgePackage>(), new SortedSet<string>(StringComparer.Ordinal), new SortedSet<string>(StringComparer.Ordinal));

        public bool TryPackage(string id, out KnowledgePackage package) => _byId.TryGetValue(id ?? "", out package);

        public static bool IsValidId(string id) => id != null && IdPattern.IsMatch(id);

        /// <summary>Loads and merges streams. The result is Ok only when no package had an error.</summary>
        public static LoadResult<OsmosisDb> Load(params (string name, Stream stream)[] sources)
        {
            var diags = new List<Diagnostic>();
            var entries = new List<(PackageEntry p, string src)>();
            var capReg = new SortedSet<string>(StringComparer.Ordinal);
            var flagReg = new SortedSet<string>(StringComparer.Ordinal);

            foreach (var (name, stream) in sources)
            {
                OsmosisFile file;
                try { file = JsonSerializer.Deserialize(stream, OsmosisJsonContext.Default.OsmosisFile); }
                catch (JsonException ex)
                {
                    diags.Add(new Diagnostic(Severity.Error, "OSM001", "Invalid JSON: " + ex.Message, $"{name} line {ex.LineNumber + 1}"));
                    continue;
                }
                if (file == null) { diags.Add(new Diagnostic(Severity.Error, "OSM001", "File is empty or null.", name)); continue; }
                if (file.Packages != null) entries.AddRange(file.Packages.Select(p => (p, name)));
                if (file.CapabilityRegistry != null) foreach (var c in file.CapabilityRegistry) if (!string.IsNullOrWhiteSpace(c)) capReg.Add(c);
                if (file.FlagRegistry != null) foreach (var f in file.FlagRegistry) if (!string.IsNullOrWhiteSpace(f)) flagReg.Add(f);
            }

            foreach (var c in capReg) if (!IsValidId(c)) diags.Add(new Diagnostic(Severity.Error, "OSM026", $"Registry capability id '{c}' is not dotted lowercase (like movement.stairs.up).", "capabilityRegistry"));

            var packages = new List<KnowledgePackage>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (p, src) in entries.OrderBy(e => e.p?.Id, StringComparer.Ordinal))
            {
                var pkg = BuildPackage(p, src, capReg, flagReg, seen, diags);
                if (pkg != null) packages.Add(pkg);
            }

            bool failed = diags.Any(d => d.Severity == Severity.Error);
            // A package with an error is dropped so a half-valid one can never be granted; the errors are still reported.
            return new LoadResult<OsmosisDb>(failed ? null : new OsmosisDb(packages, capReg, flagReg), diags);
        }

        public static LoadResult<OsmosisDb> LoadFromFiles(params string[] paths)
        {
            var streams = new List<(string, Stream)>();
            var diags = new List<Diagnostic>();
            try
            {
                foreach (var p in paths)
                {
                    try { streams.Add((p, File.OpenRead(p))); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { diags.Add(new Diagnostic(Severity.Error, "OSM000", ex.Message, p)); }
                }
                var r = Load(streams.ToArray());
                diags.AddRange(r.Diagnostics);
                return new LoadResult<OsmosisDb>(diags.Any(d => d.Severity == Severity.Error) ? null : r.Value, diags);
            }
            finally { foreach (var (_, s) in streams) s.Dispose(); }
        }

        static KnowledgePackage BuildPackage(PackageEntry p, string src, SortedSet<string> capReg, SortedSet<string> flagReg, HashSet<string> seen, List<Diagnostic> diags)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.Id)) { diags.Add(new Diagnostic(Severity.Error, "OSM002", "A package has no id.", src)); return null; }
            string where = $"{src}: package '{p.Id}'";
            int errorsBefore = diags.Count(d => d.Severity == Severity.Error);

            if (!seen.Add(p.Id)) diags.Add(new Diagnostic(Severity.Error, "OSM003", "Duplicate package id.", where));
            if (!IsValidId(p.Id)) diags.Add(new Diagnostic(Severity.Error, "OSM004", "Package id must be dotted lowercase, like weapon.pistol.basic.", where));

            SourceKind kind = SourceKind.Item;
            switch ((p.SourceKind ?? "").ToLowerInvariant())
            {
                case "item": kind = SourceKind.Item; break;
                case "environment": kind = SourceKind.Environment; break;
                case "character": kind = SourceKind.Character; break;
                default: diags.Add(new Diagnostic(Severity.Error, "OSM005", $"sourceKind '{p.SourceKind}' must be item, environment or character.", where)); break;
            }

            StackMode mode = StackMode.Exclusive;
            switch ((p.StackMode ?? "").ToLowerInvariant())
            {
                case "exclusive": mode = StackMode.Exclusive; break;
                case "additive": mode = StackMode.Additive; break;
                case "override": mode = StackMode.Override; break;
                default: diags.Add(new Diagnostic(Severity.Error, "OSM006", $"stackMode '{p.StackMode}' must be exclusive, additive or override.", where)); break;
            }

            if (!string.IsNullOrEmpty(p.ConflictGroup) && !IsValidId(p.ConflictGroup))
                diags.Add(new Diagnostic(Severity.Error, "OSM030", $"conflictGroup '{p.ConflictGroup}' must be dotted lowercase.", where));
            if (p.Slots < 0) diags.Add(new Diagnostic(Severity.Error, "OSM014", "slots must be 0 or more.", where));

            var act = p.ActivationRules;
            if (act == null) diags.Add(new Diagnostic(Severity.Error, "OSM010", "activationRules are required.", where));
            else
            {
                if (!(act.EnterRadius > 0f)) diags.Add(new Diagnostic(Severity.Error, "OSM010", "enterRadius must be greater than 0.", where));
                if (act.ExitRadius < act.EnterRadius || float.IsNaN(act.ExitRadius))
                    diags.Add(new Diagnostic(Severity.Error, "OSM011", "exitRadius must be at least enterRadius (the gap is the hysteresis that stops flicker).", where));
            }
            var ev = p.EvictionRules ?? new EvictionRulesEntry();
            if (ev.LingerSeconds < 0f || float.IsNaN(ev.LingerSeconds)) diags.Add(new Diagnostic(Severity.Error, "OSM012", "lingerSeconds must be 0 or more.", where));
            if (ev.HardEvictDistance < 0f || (ev.HardEvictDistance > 0f && act != null && ev.HardEvictDistance < act.ExitRadius))
                diags.Add(new Diagnostic(Severity.Error, "OSM013", "hardEvictDistance must be 0 (none) or at least exitRadius.", where));

            var caps = new List<PackageCapability>();
            if (p.Capabilities == null || p.Capabilities.Count == 0) diags.Add(new Diagnostic(Severity.Error, "OSM020", "A package needs at least one capability.", where));
            else
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var c in p.Capabilities)
                {
                    if (c == null || string.IsNullOrWhiteSpace(c.CapabilityId)) { diags.Add(new Diagnostic(Severity.Error, "OSM021", "A capability has no capabilityId.", where)); continue; }
                    string cw = $"{where}, capability '{c.CapabilityId}'";
                    if (!IsValidId(c.CapabilityId)) diags.Add(new Diagnostic(Severity.Error, "OSM021", "capabilityId must be dotted lowercase, like movement.stairs.up.", cw));
                    else if (capReg.Count > 0 && !capReg.Contains(c.CapabilityId)) diags.Add(new Diagnostic(Severity.Error, "OSM023", "capabilityId is not in the capability registry.", cw));
                    if (!ids.Add(c.CapabilityId)) diags.Add(new Diagnostic(Severity.Error, "OSM022", "Duplicate capabilityId in this package.", cw));
                    if (c.CooldownSeconds < 0f || float.IsNaN(c.CooldownSeconds)) diags.Add(new Diagnostic(Severity.Error, "OSM025", "cooldownSeconds must be 0 or more.", cw));
                    if (!string.IsNullOrEmpty(c.ConflictGroup) && !IsValidId(c.ConflictGroup)) diags.Add(new Diagnostic(Severity.Error, "OSM030", $"conflictGroup '{c.ConflictGroup}' must be dotted lowercase.", cw));
                    foreach (var f in c.Conditions ?? new List<string>())
                    {
                        string flag = ParsedCondition.From(f).Flag;     // "!seated" must not be set; "target.stunned" is the source's flag "stunned"
                        if (string.IsNullOrWhiteSpace(flag) || flag == "!") diags.Add(new Diagnostic(Severity.Error, "OSM024", $"condition '{f}' names no flag.", cw));
                        else if (flagReg.Count > 0 && !flagReg.Contains(flag)) diags.Add(new Diagnostic(Severity.Error, "OSM024", $"condition '{f}' is not in the flag registry.", cw));
                    }
                    caps.Add(new PackageCapability
                    {
                        CapabilityId = c.CapabilityId,
                        InputHints = (c.InputHints ?? new List<string>()).ToArray(),
                        Conditions = (c.Conditions ?? new List<string>()).OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                        AnimationTags = (c.AnimationTags ?? new List<string>()).ToArray(),
                        IkHints = c.IkHints ?? new Dictionary<string, string>(),
                        CooldownSeconds = c.CooldownSeconds,
                        ConflictGroup = string.IsNullOrEmpty(c.ConflictGroup) ? null : c.ConflictGroup,
                    });
                }
                // A package-level conflict group is shared by every capability that does not name its own, and only one capability can win a group, so a
                // package that puts two capabilities in one group silently loses one of them (a pistol whose reload never appeared). Say so.
                if (!string.IsNullOrEmpty(p.ConflictGroup) && p.Capabilities.Count(c => c != null && string.IsNullOrEmpty(c.ConflictGroup)) > 1)
                    diags.Add(new Diagnostic(Severity.Warning, "OSM031", $"conflictGroup '{p.ConflictGroup}' is shared by several capabilities, and only one of them can win it. Give the others their own conflictGroup, or drop the package-level one.", where));
            }

            foreach (var kv in p.Params ?? new Dictionary<string, float>())
                if (float.IsNaN(kv.Value) || float.IsInfinity(kv.Value)) diags.Add(new Diagnostic(Severity.Error, "OSM040", $"params value '{kv.Key}' must be a finite number.", where));

            if (diags.Count(d => d.Severity == Severity.Error) > errorsBefore) return null;

            return new KnowledgePackage
            {
                Id = p.Id, DisplayName = p.DisplayName ?? p.Id, Kind = kind, Priority = p.Priority,
                ConflictGroup = string.IsNullOrEmpty(p.ConflictGroup) ? null : p.ConflictGroup,
                Stack = mode, Slots = p.Slots,
                EnterRadius = act.EnterRadius, ExitRadius = act.ExitRadius,
                RequiresLineOfSight = act.RequiresLineOfSight, RequiresContact = act.RequiresContact,
                LingerSeconds = ev.LingerSeconds, HardEvictDistance = ev.HardEvictDistance,
                Params = new Dictionary<string, float>(p.Params ?? new Dictionary<string, float>()),
                Capabilities = caps.OrderBy(c => c.CapabilityId, StringComparer.Ordinal).ToArray(),
            };
        }
    }
}
