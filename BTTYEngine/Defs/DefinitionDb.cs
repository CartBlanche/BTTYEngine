using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BTTYEngine.Diagnostics;

namespace BTTYEngine.Defs
{
    public sealed class MaterialDef
    {
        public byte Id { get; init; }
        public string Name { get; init; }
        public ulong Tags { get; init; }
        public float Flammability { get; init; }
        public int BurnTicks { get; init; }
        /// <summary>0 when nothing is left behind.</summary>
        public byte BurnsInto { get; init; }
        /// <summary>0xRRGGBB, valid when HasColor.</summary>
        public uint ColorRgb { get; init; }
        public bool HasColor { get; init; }
        public float Absorbency { get; init; }
        public float Porosity { get; init; }
        public float Density { get; init; }
        /// <summary>Dry friction coefficient; 0 means no data.</summary>
        public float Friction { get; init; }
        /// <summary>0..1, bounce: the fraction of the approach speed given back on a hard hit.</summary>
        public float Restitution { get; init; }
        /// <summary>0..1, rolling resistance: deceleration of a rolling ball as a fraction of g.</summary>
        public float RollingResistance { get; init; }
        /// <summary>Hits a cutting tool needs to remove one voxel (0 = cannot be cut).</summary>
        public int ChopHits { get; init; }
        /// <summary>How much of a blast a voxel of it soaks up, and what must arrive to destroy it.</summary>
        public float BlastResistance { get; init; }
        /// <summary>Closing speed that breaks a thing made of it; 0: it does not break.</summary>
        public float ShatterSpeed { get; init; }
        /// <summary>0..1, fraction of friction lost when fully wet.</summary>
        public float SlipWet { get; init; }
        /// <summary>Seconds of full heat a dry body takes to catch fire from heat alone; 0 means it does not.</summary>
        public float IgnitionHeat { get; init; }
        public float DryBoost { get; init; }
    }

    public sealed class FluidDef
    {
        public string Name { get; init; }
        /// <summary>0 when the fluid has no element.</summary>
        public byte Element { get; init; }
        public float Density { get; init; }
        public int SpreadIterations { get; init; }
        public int FilmEvaporation { get; init; }
        public float LinearDrag { get; init; }
        public float AngularDrag { get; init; }
    }

    public sealed class ElementDef
    {
        public byte Id { get; init; }
        public string Name { get; init; }
        public ulong Tags { get; init; }
        /// <summary>The updraft above this element when it burns: all zero when it has none.</summary>
        public float PlumeSpeed { get; init; }
        public float PlumeHeight { get; init; }
        public float PlumeRadius { get; init; }
        public float PlumeCountFull { get; init; }
        public float PlumeTurbulence { get; init; }
        /// <summary>How far this element's heat reaches and how strongly it adds up: both zero when it gives no radiant heat.</summary>
        public float RadiantRadius { get; init; }
        public float RadiantScale { get; init; }
    }

    /// <summary>A pair of materials that throw off an element when they strike each other (either way round).</summary>
    public sealed class ImpactDef
    {
        public byte MaterialA { get; init; }
        public byte MaterialB { get; init; }
        public byte Element { get; init; }
        public float MinSpeed { get; init; }
        public float Chance { get; init; }
        public int Reach { get; init; }
    }

    public enum BodyRegion : byte { Head, Torso, Arm, Leg }

    /// <summary>The knock-back speed and the seconds dazed that a strike gives one region.</summary>
    public readonly struct StrikeEffect
    {
        public readonly float Knock, Stun;
        public readonly bool Kill;
        public StrikeEffect(float knock, float stun, bool kill = false) { Knock = knock; Stun = stun; Kill = kill; }
        public bool IsNone => Knock <= 0f && Stun <= 0f && !Kill;
    }

    /// <summary>A thrown thing's blow (see <see cref="StrikeEntry"/>).</summary>
    public sealed class StrikeDef
    {
        public string Name { get; init; }
        public float MinMomentum { get; init; }
        public StrikeEffect Head { get; init; }
        public StrikeEffect Torso { get; init; }
        public StrikeEffect Arm { get; init; }
        public StrikeEffect Leg { get; init; }
        public StrikeEffect For(BodyRegion region) => region == BodyRegion.Head ? Head : region == BodyRegion.Torso ? Torso : region == BodyRegion.Arm ? Arm : Leg;
    }

    /// <summary>An explosion's numbers (see <see cref="BlastEntry"/>).</summary>
    public sealed class BlastDef
    {
        public string Name { get; init; }
        public float Radius { get; init; }
        public float Power { get; init; }
        public float Impulse { get; init; }
        public float Upward { get; init; }
        public float MinSpeed { get; init; }
        public float WaveSpeed { get; init; }
        public float MaxSpeed { get; init; }
        public float Knock { get; init; }
        public float FireRadius { get; init; }
        public float IgniteChance { get; init; }
        public float Heat { get; init; }
        public int CraterRadius { get; init; }
        public int CraterDepth { get; init; }
        public int Debris { get; init; }
    }

    public sealed class RuleDef
    {
        public string Name { get; init; }
        public byte SourceElement { get; init; }
        /// <summary>Exactly one of TargetMaterial / TargetElement is non-zero.</summary>
        public byte TargetMaterial { get; init; }
        public byte TargetElement { get; init; }
        public string Effect { get; init; }
        public float Chance { get; init; }
        public float Factor { get; init; }
    }

    /// <summary>
    /// Immutable, validated definitions. String ids map to stable byte ids (ordinal sort, 0 = none), so ids do not
    /// depend on file order or on how many files were merged. Tags are a ulong bitset (bit order = ordinal tag order).
    /// </summary>
    public sealed class DefinitionDb
    {
        public const int MaxIds = 255;
        public const int MaxTags = 64;

        public static readonly DefinitionDb Empty = new DefinitionDb(new MaterialDef[0], new ElementDef[0], new RuleDef[0], new string[0], new FluidDef[0]);

        readonly MaterialDef[] _materials;   // index = id - 1
        readonly ElementDef[] _elements;
        readonly string[] _tags;
        readonly Dictionary<string, MaterialDef> _materialByName;
        readonly Dictionary<string, ElementDef> _elementByName;
        readonly Dictionary<string, FluidDef> _fluidByName;

        public IReadOnlyList<MaterialDef> Materials => _materials;
        public IReadOnlyList<ElementDef> Elements => _elements;
        public IReadOnlyList<RuleDef> Rules { get; }
        public IReadOnlyList<string> Tags => _tags;
        public IReadOnlyList<FluidDef> Fluids { get; }
        public IReadOnlyList<ImpactDef> Impacts { get; private init; } = Array.Empty<ImpactDef>();
        public IReadOnlyList<BlastDef> Blasts { get; private init; } = Array.Empty<BlastDef>();
        public IReadOnlyList<StrikeDef> Strikes { get; private init; } = Array.Empty<StrikeDef>();
        public bool TryStrike(string name, out StrikeDef strike)
        {
            foreach (var s in Strikes) if (string.Equals(s.Name, name, StringComparison.Ordinal)) { strike = s; return true; }
            strike = null; return false;
        }
        public bool TryBlast(string name, out BlastDef blast)
        {
            foreach (var b in Blasts) if (string.Equals(b.Name, name, StringComparison.Ordinal)) { blast = b; return true; }
            blast = null; return false;
        }

        DefinitionDb(MaterialDef[] m, ElementDef[] e, RuleDef[] r, string[] tags, FluidDef[] fluids)
        {
            _materials = m; _elements = e; Rules = r; _tags = tags; Fluids = fluids;
            _fluidByName = fluids.ToDictionary(x => x.Name, StringComparer.Ordinal);
            _materialByName = m.ToDictionary(x => x.Name, StringComparer.Ordinal);
            _elementByName = e.ToDictionary(x => x.Name, StringComparer.Ordinal);
        }

        public MaterialDef Material(byte id) => id == 0 || id > _materials.Length ? null : _materials[id - 1];
        public ElementDef Element(byte id) => id == 0 || id > _elements.Length ? null : _elements[id - 1];
        public bool TryMaterial(string name, out MaterialDef def) => _materialByName.TryGetValue(name ?? "", out def);
        public bool TryFluid(string name, out FluidDef def) => _fluidByName.TryGetValue(name ?? "", out def);
        public bool TryElement(string name, out ElementDef def) => _elementByName.TryGetValue(name ?? "", out def);

        public ulong TagMask(params string[] names)
        {
            ulong mask = 0;
            foreach (var n in names)
            {
                int i = Array.BinarySearch(_tags, n, StringComparer.Ordinal);
                if (i < 0) throw new ArgumentException($"Unknown tag '{n}'");
                mask |= 1UL << i;
            }
            return mask;
        }

        /// <summary>Loads and merges definition streams. Never throws for bad data; check <see cref="LoadResult{T}.Ok"/>.</summary>
        public static LoadResult<DefinitionDb> Load(params (string name, Stream stream)[] sources)
        {
            var diags = new List<Diagnostic>();
            var elements = new List<(ElementEntry e, string src)>();
            var materials = new List<(MaterialEntry m, string src)>();
            var rules = new List<(RuleEntry r, string src)>();
            var fluids = new List<(FluidEntry f, string src)>();
            var impacts = new List<(ImpactEntry i, string src)>();
            var blasts = new List<(BlastEntry b, string src)>();
            var strikes = new List<(StrikeEntry s, string src)>();

            foreach (var (name, stream) in sources)
            {
                DefinitionFile file;
                try
                {
                    file = JsonSerializer.Deserialize(stream, DefinitionJsonContext.Default.DefinitionFile);
                }
                catch (JsonException ex)
                {
                    diags.Add(new Diagnostic(Severity.Error, "DEF001", "Invalid JSON: " + ex.Message, $"{name} line {ex.LineNumber + 1}"));
                    continue;
                }
                if (file == null)
                {
                    diags.Add(new Diagnostic(Severity.Error, "DEF001", "File is empty or null.", name));
                    continue;
                }
                if (file.Elements != null) elements.AddRange(file.Elements.Select(x => (x, name)));
                if (file.Materials != null) materials.AddRange(file.Materials.Select(x => (x, name)));
                if (file.Rules != null) rules.AddRange(file.Rules.Select(x => (x, name)));
                if (file.Fluids != null) fluids.AddRange(file.Fluids.Select(x => (x, name)));
                if (file.Impacts != null) impacts.AddRange(file.Impacts.Select(x => (x, name)));
                if (file.Blasts != null) blasts.AddRange(file.Blasts.Select(x => (x, name)));
                if (file.Strikes != null) strikes.AddRange(file.Strikes.Select(x => (x, name)));
            }

            // Identity checks.
            var elementIds = CheckIds(elements.Select(x => (x.e?.Id, x.src)), "element", diags);
            var materialIds = CheckIds(materials.Select(x => (x.m?.Id, x.src)), "material", diags);
            foreach (var clash in elementIds.Intersect(materialIds, StringComparer.Ordinal))
                diags.Add(new Diagnostic(Severity.Error, "DEF004", $"'{clash}' is defined as both an element and a material."));

            if (elementIds.Count > MaxIds) diags.Add(new Diagnostic(Severity.Error, "DEF005", $"More than {MaxIds} elements."));
            if (materialIds.Count > MaxIds) diags.Add(new Diagnostic(Severity.Error, "DEF005", $"More than {MaxIds} materials."));

            // Tags.
            var tagSet = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var t in elements.SelectMany(x => x.e?.Tags ?? new List<string>())) if (!string.IsNullOrWhiteSpace(t)) tagSet.Add(t);
            foreach (var t in materials.SelectMany(x => x.m?.Tags ?? new List<string>())) if (!string.IsNullOrWhiteSpace(t)) tagSet.Add(t);
            if (tagSet.Count > MaxTags) diags.Add(new Diagnostic(Severity.Error, "DEF006", $"{tagSet.Count} distinct tags, the limit is {MaxTags}."));
            var tags = tagSet.ToArray();
            ulong Mask(List<string> list)
            {
                ulong m = 0;
                if (list == null) return m;
                foreach (var t in list)
                {
                    int i = Array.BinarySearch(tags, t, StringComparer.Ordinal);
                    if (i >= 0 && i < MaxTags) m |= 1UL << i;
                }
                return m;
            }

            // Ordinal id assignment (first definition wins for duplicates; the duplicate is already an error).
            var elementNames = elementIds.OrderBy(x => x, StringComparer.Ordinal).ToList();
            var materialNames = materialIds.OrderBy(x => x, StringComparer.Ordinal).ToList();
            byte ElementId(string n) { int i = elementNames.IndexOf(n); return i < 0 || i >= MaxIds ? (byte)0 : (byte)(i + 1); }
            byte MaterialId(string n) { int i = materialNames.IndexOf(n); return i < 0 || i >= MaxIds ? (byte)0 : (byte)(i + 1); }

            var elementDefs = new List<ElementDef>();
            foreach (var name in elementNames.Take(MaxIds))
            {
                var e = elements.First(x => x.e?.Id == name).e;
                var pl = e.Plume;
                if (pl != null)
                {
                    string pw = $"element '{name}' plume";
                    if (pl.Speed < 0f || float.IsNaN(pl.Speed) || float.IsInfinity(pl.Speed)) diags.Add(new Diagnostic(Severity.Error, "DEF040", "plume speed must be 0 or more.", pw));
                    if (pl.Speed > 0f && !(pl.Height > 0f)) diags.Add(new Diagnostic(Severity.Error, "DEF041", "plume height must be greater than 0.", pw));
                    if (pl.Speed > 0f && !(pl.Radius > 0f)) diags.Add(new Diagnostic(Severity.Error, "DEF042", "plume radius must be greater than 0.", pw));
                    if (pl.Speed > 0f && !(pl.CountFull > 0f)) diags.Add(new Diagnostic(Severity.Error, "DEF043", "plume countFull must be greater than 0.", pw));
                    if (pl.Turbulence < 0f || float.IsNaN(pl.Turbulence) || float.IsInfinity(pl.Turbulence)) diags.Add(new Diagnostic(Severity.Error, "DEF048", "plume turbulence must be 0 or more.", pw));
                }
                var rd = e.Radiant;
                if (rd != null)
                {
                    string rw = $"element '{name}' radiant";
                    if (rd.Radius < 0f || float.IsNaN(rd.Radius) || float.IsInfinity(rd.Radius)) diags.Add(new Diagnostic(Severity.Error, "DEF044", "radiant radius must be 0 or more.", rw));
                    if (rd.Radius > 0f && !(rd.Scale > 0f)) diags.Add(new Diagnostic(Severity.Error, "DEF045", "radiant scale must be greater than 0.", rw));
                }
                elementDefs.Add(new ElementDef { Id = ElementId(name), Name = name, Tags = Mask(e.Tags),
                    PlumeSpeed = pl?.Speed ?? 0f, PlumeHeight = pl?.Height ?? 0f, PlumeRadius = pl?.Radius ?? 0f, PlumeCountFull = pl?.CountFull ?? 0f, PlumeTurbulence = pl != null && pl.Turbulence > 0f ? pl.Turbulence : 0f,
                    RadiantRadius = rd?.Radius ?? 0f, RadiantScale = rd != null && rd.Radius > 0f ? rd.Scale : 0f });
            }

            var materialDefs = new List<MaterialDef>();
            foreach (var name in materialNames.Take(MaxIds))
            {
                var (m, src) = materials.First(x => x.m?.Id == name);
                string where = $"{src}: material '{name}'";
                if (m.Flammability < 0f || m.Flammability > 1f || float.IsNaN(m.Flammability))
                    diags.Add(new Diagnostic(Severity.Error, "DEF010", "flammability must be within 0..1.", where));
                if (m.BurnTicks < 0)
                    diags.Add(new Diagnostic(Severity.Error, "DEF011", "burnTicks must be 0 or more.", where));
                if (m.Absorbency < 0f || m.Absorbency > 1f || float.IsNaN(m.Absorbency))
                    diags.Add(new Diagnostic(Severity.Error, "DEF015", "absorbency must be within 0..1.", where));
                if (m.Porosity < 0f || m.Porosity > 1f || float.IsNaN(m.Porosity))
                    diags.Add(new Diagnostic(Severity.Error, "DEF016", "porosity must be within 0..1.", where));
                if (!(m.Density > 0f) || float.IsInfinity(m.Density))
                    diags.Add(new Diagnostic(Severity.Error, "DEF017", "density must be greater than 0.", where));
                if (m.Friction < 0f || float.IsNaN(m.Friction) || float.IsInfinity(m.Friction))
                    diags.Add(new Diagnostic(Severity.Error, "DEF018", "friction must be 0 or more.", where));
                if (!(m.Restitution >= 0f && m.Restitution <= 1f))
                    diags.Add(new Diagnostic(Severity.Error, "DEF049", "restitution must be within 0..1.", where));
                if (!(m.RollingResistance >= 0f && m.RollingResistance <= 1f))
                    diags.Add(new Diagnostic(Severity.Error, "DEF050", "rollingResistance must be within 0..1.", where));
                if (m.ChopHits < 0 || m.ChopHits > 1000)
                    diags.Add(new Diagnostic(Severity.Error, "DEF055", "chopHits must be within 0..1000.", where));
                if (!(m.BlastResistance >= 0f) || float.IsInfinity(m.BlastResistance))
                    diags.Add(new Diagnostic(Severity.Error, "DEF058", "blastResistance must be 0 or more.", where));
                if (!(m.ShatterSpeed >= 0f) || float.IsInfinity(m.ShatterSpeed))
                    diags.Add(new Diagnostic(Severity.Error, "DEF059", "shatterSpeed must be 0 or more.", where));
                if (m.SlipWet < 0f || m.SlipWet > 1f || float.IsNaN(m.SlipWet))
                    diags.Add(new Diagnostic(Severity.Error, "DEF019", "slipWet must be within 0..1.", where));
                if (m.IgnitionHeat < 0f || float.IsNaN(m.IgnitionHeat) || float.IsInfinity(m.IgnitionHeat))
                    diags.Add(new Diagnostic(Severity.Error, "DEF046", "ignitionHeat must be 0 or more.", where));
                if (!(m.DryBoost >= 1f) || float.IsInfinity(m.DryBoost))
                    diags.Add(new Diagnostic(Severity.Error, "DEF047", "dryBoost must be 1 or more.", where));
                if (m.Flammability > 0f && m.BurnTicks == 0)
                    diags.Add(new Diagnostic(Severity.Warning, "DEF012", "Flammable material with burnTicks 0 burns out instantly.", where));
                byte into = 0;
                if (!string.IsNullOrEmpty(m.BurnsInto))
                {
                    if (!materialIds.Contains(m.BurnsInto))
                        diags.Add(new Diagnostic(Severity.Error, "DEF013", $"burnsInto '{m.BurnsInto}' is not a material.", where));
                    else into = MaterialId(m.BurnsInto);
                }
                uint rgb = 0; bool hasColor = false;
                if (!string.IsNullOrEmpty(m.Color))
                {
                    if (m.Color.Length == 7 && m.Color[0] == '#' &&
                        uint.TryParse(m.Color.AsSpan(1), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out rgb))
                        hasColor = true;
                    else
                        diags.Add(new Diagnostic(Severity.Error, "DEF014", $"color '{m.Color}' must look like #RRGGBB.", where));
                }
                materialDefs.Add(new MaterialDef
                {
                    Id = MaterialId(name), Name = name, Tags = Mask(m.Tags),
                    Flammability = m.Flammability, BurnTicks = m.BurnTicks, BurnsInto = into,
                    ColorRgb = rgb, HasColor = hasColor,
                    Absorbency = m.Absorbency, Porosity = m.Porosity, Density = m.Density,
                    Friction = m.Friction, Restitution = m.Restitution, RollingResistance = m.RollingResistance, ChopHits = m.ChopHits, BlastResistance = m.BlastResistance, ShatterSpeed = m.ShatterSpeed, SlipWet = m.SlipWet, IgnitionHeat = m.IgnitionHeat, DryBoost = m.DryBoost
                });
            }

            // Fluids.
            var fluidDefs = new List<FluidDef>();
            var fluidNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (f, src) in fluids.OrderBy(x => x.f?.Id, StringComparer.Ordinal))
            {
                string where = $"{src}: fluid '{f?.Id}'";
                if (f == null || string.IsNullOrWhiteSpace(f.Id)) { diags.Add(new Diagnostic(Severity.Error, "DEF030", "A fluid has no id.", src)); continue; }
                if (!fluidNames.Add(f.Id)) { diags.Add(new Diagnostic(Severity.Error, "DEF031", "Duplicate fluid id.", where)); continue; }
                if (!(f.Density > 0f) || float.IsInfinity(f.Density)) diags.Add(new Diagnostic(Severity.Error, "DEF032", "density must be greater than 0.", where));
                if (f.SpreadIterations < 1 || f.SpreadIterations > 8) diags.Add(new Diagnostic(Severity.Error, "DEF033", "spreadIterations must be within 1..8.", where));
                if (f.FilmEvaporation < 0) diags.Add(new Diagnostic(Severity.Error, "DEF034", "filmEvaporation must be 0 or more.", where));
                if (f.LinearDrag < 0f || f.AngularDrag < 0f || float.IsNaN(f.LinearDrag) || float.IsNaN(f.AngularDrag)) diags.Add(new Diagnostic(Severity.Error, "DEF035", "drag values must be 0 or more.", where));
                byte element = 0;
                if (!string.IsNullOrEmpty(f.Element))
                {
                    if (!elementIds.Contains(f.Element)) diags.Add(new Diagnostic(Severity.Error, "DEF036", $"element '{f.Element}' is not defined.", where));
                    else element = ElementId(f.Element);
                }
                fluidDefs.Add(new FluidDef { Name = f.Id, Element = element, Density = f.Density, SpreadIterations = f.SpreadIterations, FilmEvaporation = f.FilmEvaporation, LinearDrag = f.LinearDrag, AngularDrag = f.AngularDrag });
            }

            // Rules.
            var ruleDefs = new List<RuleDef>();
            var ruleNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (r, src) in rules)
            {
                string label = string.IsNullOrEmpty(r?.Id) ? "(unnamed)" : r.Id;
                string where = $"{src}: rule '{label}'";
                if (r == null || string.IsNullOrWhiteSpace(r.Id))
                {
                    diags.Add(new Diagnostic(Severity.Error, "DEF020", "Rule needs an id.", src));
                    continue;
                }
                if (!ruleNames.Add(r.Id))
                    diags.Add(new Diagnostic(Severity.Error, "DEF021", "Duplicate rule id.", where));
                if (string.IsNullOrWhiteSpace(r.Effect))
                    diags.Add(new Diagnostic(Severity.Error, "DEF022", "Rule needs an effect.", where));
                if (r.Chance < 0f || r.Chance > 1f || float.IsNaN(r.Chance))
                    diags.Add(new Diagnostic(Severity.Error, "DEF023", "chance must be within 0..1.", where));
                if (!(r.Factor > 0f) || float.IsInfinity(r.Factor))
                    diags.Add(new Diagnostic(Severity.Error, "DEF026", "factor must be greater than 0.", where));

                bool srcIsElement = r.Source != null && elementIds.Contains(r.Source);
                if (!srcIsElement)
                {
                    if (r.Source != null && materialIds.Contains(r.Source))
                        diags.Add(new Diagnostic(Severity.Error, "RULE3",
                            $"'{r.Source}' is a material. Materials cannot change other materials; only elements act.", where));
                    else
                        diags.Add(new Diagnostic(Severity.Error, "DEF024", $"Unknown source '{r.Source}'.", where));
                    continue;
                }

                byte tm = 0, te = 0;
                if (r.Target != null && materialIds.Contains(r.Target)) tm = MaterialId(r.Target);
                else if (r.Target != null && elementIds.Contains(r.Target)) te = ElementId(r.Target);
                else { diags.Add(new Diagnostic(Severity.Error, "DEF025", $"Unknown target '{r.Target}'.", where)); continue; }

                ruleDefs.Add(new RuleDef
                {
                    Name = r.Id, SourceElement = ElementId(r.Source), TargetMaterial = tm, TargetElement = te,
                    Effect = r.Effect, Chance = r.Chance, Factor = r.Factor
                });
            }

            // Impacts: which struck pairs throw off an element.
            var impactDefs = new List<ImpactDef>();
            var pairs = new HashSet<int>();
            foreach (var (i, src) in impacts)
            {
                string where = $"{src}: impact";
                if (i?.Between == null || i.Between.Count != 2 || !materialIds.Contains(i.Between[0]) || !materialIds.Contains(i.Between[1]))
                {
                    diags.Add(new Diagnostic(Severity.Error, "DEF051", "An impact needs 'between' with two known materials.", where));
                    continue;
                }
                where = $"{src}: impact {i.Between[0]} on {i.Between[1]}";
                if (i.Emits == null || !elementIds.Contains(i.Emits)) { diags.Add(new Diagnostic(Severity.Error, "DEF052", "'emits' must be a known element.", where)); continue; }
                if (!(i.MinSpeed >= 0f) || !(i.Chance >= 0f && i.Chance <= 1f) || i.Reach < 0 || i.Reach > 4)
                    diags.Add(new Diagnostic(Severity.Error, "DEF053", "minSpeed must be 0 or more, chance within 0..1 and reach within 0..4.", where));
                byte a = MaterialId(i.Between[0]), b = MaterialId(i.Between[1]);
                if (!pairs.Add(Math.Min(a, b) * 256 + Math.Max(a, b))) diags.Add(new Diagnostic(Severity.Error, "DEF054", "This pair is already listed.", where));
                impactDefs.Add(new ImpactDef { MaterialA = a, MaterialB = b, Element = ElementId(i.Emits), MinSpeed = i.MinSpeed, Chance = i.Chance, Reach = i.Reach });
            }

            // Blasts.
            var blastDefs = new List<BlastDef>();
            var blastNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (b, src) in blasts)
            {
                if (b == null || string.IsNullOrWhiteSpace(b.Id) || !blastNames.Add(b.Id))
                {
                    diags.Add(new Diagnostic(Severity.Error, "DEF057", "A blast needs an id of its own.", $"{src}: blast"));
                    continue;
                }
                if (!(b.Radius > 0f && b.Radius <= 32f) || !(b.Power > 0f) || !(b.Impulse >= 0f) || !(b.Upward >= 0f) || !(b.MaxSpeed > 0f) || !(b.MinSpeed >= 0f) || !(b.WaveSpeed > 0f) || !(b.Knock >= 0f)
                    || !(b.FireRadius >= 0f) || !(b.IgniteChance >= 0f && b.IgniteChance <= 1f) || !(b.Heat >= 0f)
                    || b.CraterRadius < 0 || b.CraterRadius > 8 || b.CraterDepth < 0 || b.CraterDepth > 8 || b.Debris < 0 || b.Debris > 64)
                    diags.Add(new Diagnostic(Severity.Error, "DEF056", "A blast number is out of range (radius 0..32, craters 0..8, debris 0..64, the rest 0 or more).", $"{src}: blast '{b.Id}'"));
                blastDefs.Add(new BlastDef { Name = b.Id, Radius = b.Radius, Power = b.Power, Impulse = b.Impulse, Upward = b.Upward, MaxSpeed = b.MaxSpeed, MinSpeed = b.MinSpeed, WaveSpeed = b.WaveSpeed, Knock = b.Knock,
                    FireRadius = b.FireRadius, IgniteChance = b.IgniteChance, Heat = b.Heat, CraterRadius = b.CraterRadius, CraterDepth = b.CraterDepth, Debris = b.Debris });
            }

            // Strikes.
            var strikeDefs = new List<StrikeDef>();
            var strikeNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (e, src) in strikes)
            {
                if (e == null || string.IsNullOrWhiteSpace(e.Id) || !strikeNames.Add(e.Id))
                {
                    diags.Add(new Diagnostic(Severity.Error, "DEF060", "A strike needs an id of its own.", $"{src}: strike"));
                    continue;
                }
                bool Fits(float v, float most) => v >= 0f && v <= most;
                bool Region(StrikeRegionEntry r) => r == null || (Fits(r.Knock, 50f) && Fits(r.Stun, 60f));
                if (!Fits(e.MinMomentum, 10000f) || !Region(e.Head) || !Region(e.Torso) || !Region(e.Arm) || !Region(e.Leg))
                    diags.Add(new Diagnostic(Severity.Error, "DEF061", "A strike number is out of range (knock 0..50, stun 0..60, minMomentum 0 or more).", $"{src}: strike '{e.Id}'"));
                StrikeEffect Effect(StrikeRegionEntry r) => r == null ? default : new StrikeEffect(r.Knock, r.Stun, r.Kill);
                strikeDefs.Add(new StrikeDef { Name = e.Id, MinMomentum = e.MinMomentum, Head = Effect(e.Head), Torso = Effect(e.Torso), Arm = Effect(e.Arm), Leg = Effect(e.Leg) });
            }

            bool failed = diags.Any(d => d.Severity == Severity.Error);
            var db = failed ? null : new DefinitionDb(materialDefs.ToArray(), elementDefs.ToArray(), ruleDefs.ToArray(), tags, fluidDefs.ToArray()) { Impacts = impactDefs.ToArray(), Blasts = blastDefs.ToArray(), Strikes = strikeDefs.ToArray() };
            return new LoadResult<DefinitionDb>(db, diags);
        }

        public static LoadResult<DefinitionDb> LoadFromFiles(params string[] paths)
        {
            var streams = new List<(string, Stream)>();
            var diags = new List<Diagnostic>();
            try
            {
                foreach (var p in paths)
                {
                    try { streams.Add((p, File.OpenRead(p))); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    { diags.Add(new Diagnostic(Severity.Error, "DEF000", ex.Message, p)); }
                }
                var result = Load(streams.ToArray());
                diags.AddRange(result.Diagnostics);
                return new LoadResult<DefinitionDb>(diags.Any(d => d.Severity == Severity.Error) ? null : result.Value, diags);
            }
            finally { foreach (var (_, s) in streams) s.Dispose(); }
        }

        static HashSet<string> CheckIds(IEnumerable<(string id, string src)> ids, string kind, List<Diagnostic> diags)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (id, src) in ids)
            {
                if (string.IsNullOrWhiteSpace(id)) { diags.Add(new Diagnostic(Severity.Error, "DEF002", $"A {kind} has no id.", src)); continue; }
                if (!seen.Add(id)) diags.Add(new Diagnostic(Severity.Error, "DEF003", $"Duplicate {kind} id '{id}'.", src));
            }
            return seen;
        }
    }
}
