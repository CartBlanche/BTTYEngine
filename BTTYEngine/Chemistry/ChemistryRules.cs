using System.Collections.Generic;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;

namespace BTTYEngine.Chemistry
{
    /// <summary>Effect names the chemistry system understands. Rules carry them as free-form strings in the shared definitions.</summary>
    public static class ChemistryEffects
    {
        /// <summary>Rule 1: element sets a material alight. Target must be a material.</summary>
        public const string Ignite = "ignite";
        /// <summary>Rule 1: element wets a material. Target must be a material.</summary>
        public const string Wet = "wet";
        /// <summary>Rule 1: element soaks a material in an accelerant (petrol, oil). The rule's factor multiplies the ignition chance of soaked cells. Target must be a material.</summary>
        public const string Soak = "soak";
        /// <summary>Rule 1: element coats a material so it loses grip (soap, oil). The rule's factor is the grip multiplier at full coat, below 1. Target must be a material.</summary>
        public const string Slick = "slick";
        /// <summary>Rule 2: element puts out another element. Target must be an element.</summary>
        public const string Extinguish = "extinguish";
    }

    /// <summary>Chemistry-specific checks layered on top of the generic definition loader.</summary>
    public static class ChemistryRules
    {
        public static List<Diagnostic> Validate(DefinitionDb db)
        {
            var d = new List<Diagnostic>();
            foreach (var r in db.Rules)
            {
                string where = $"rule '{r.Name}'";
                switch (r.Effect)
                {
                    case ChemistryEffects.Ignite:
                    case ChemistryEffects.Wet:
                    case ChemistryEffects.Soak:
                    case ChemistryEffects.Slick:
                        if (r.TargetMaterial == 0)
                            d.Add(new Diagnostic(Severity.Error, "CHEM001", $"'{r.Effect}' must target a material.", where));
                        break;
                    case ChemistryEffects.Extinguish:
                        if (r.TargetElement == 0)
                            d.Add(new Diagnostic(Severity.Error, "CHEM002", "'extinguish' must target an element.", where));
                        break;
                    default:
                        d.Add(new Diagnostic(Severity.Warning, "CHEM003", $"Unknown chemistry effect '{r.Effect}'.", where));
                        break;
                }
            }

            foreach (var r in db.Rules)
                if (r.Effect == ChemistryEffects.Slick && r.Factor >= 1f)
                    d.Add(new Diagnostic(Severity.Error, "CHEM007", "'slick' needs a factor below 1 (the grip multiplier at full coat).", $"rule '{r.Name}'"));

            foreach (var m in db.Materials)
                if (m.Friction <= 0f)
                    foreach (var r in db.Rules)
                        if (r.Effect == ChemistryEffects.Slick && r.TargetMaterial == m.Id)
                            d.Add(new Diagnostic(Severity.Warning, "CHEM008", $"Material '{m.Name}' is made slick but has no friction, so grip ignores it.", $"rule '{r.Name}'"));

            foreach (var r in db.Rules)
                if (r.Effect == ChemistryEffects.Soak && r.Factor <= 1f)
                    d.Add(new Diagnostic(Severity.Warning, "CHEM006", "'soak' with factor 1 or less does not accelerate anything.", $"rule '{r.Name}'"));

            // A flammable material that no ignite rule can ever reach is probably a mistake.
            var ignitable = new HashSet<byte>();
            foreach (var r in db.Rules) if (r.Effect == ChemistryEffects.Ignite) ignitable.Add(r.TargetMaterial);
            foreach (var m in db.Materials)
                if (m.Flammability > 0f && !ignitable.Contains(m.Id))
                    d.Add(new Diagnostic(Severity.Warning, "CHEM004", $"Material '{m.Name}' is flammable but no rule ignites it.", $"material '{m.Name}'"));

            // Burning chains must end: a material that burns into something flammable that burns into the first again would loop.
            foreach (var m in db.Materials)
            {
                byte cur = m.BurnsInto; int hops = 0;
                while (cur != 0 && hops++ < 16)
                {
                    var next = db.Material(cur);
                    if (next == null || next.Flammability <= 0f) break;
                    if (cur == m.Id) { d.Add(new Diagnostic(Severity.Error, "CHEM005", $"'{m.Name}' burns in a loop.", $"material '{m.Name}'")); break; }
                    cur = next.BurnsInto;
                }
            }
            return d;
        }
    }
}
