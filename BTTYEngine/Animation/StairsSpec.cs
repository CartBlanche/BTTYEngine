using System.Collections.Generic;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// The tuning a staircase carries about itself, read from its package's numeric data ("params"): where the first step should land, how much the walk may be sped up or slowed
    /// to get there, and the speed and lean the stairs ask for. A key that is missing keeps the engine default, so a package only lists what it changes. The stairs, not the hero,
    /// know how they want to be approached: a tall step wants a different mark from a shallow one.
    /// </summary>
    public sealed class StairsSpec
    {
        /// <summary>Where the foot that meets the first riser should land, along the way, from the riser's edge (negative: short of it). Going up and going down.</summary>
        public float EntryMarkUp { get; set; } = 0.35f;
        public float EntryMarkDown { get; set; } = 0.27f;
        /// <summary>The most the walk rate may be nudged before the stairs (0.25 is 25 percent).</summary>
        public float ApproachMaxScale { get; set; } = 0.25f;
        public float UpSpeed { get; set; } = 0.85f;
        public float DownSpeed { get; set; } = 0.9f;
        public float LeanUp { get; set; } = 0.25f;
        public float LeanDown { get; set; } = 0.12f;
        public float MaxLeanUp { get; set; } = 0.15f;
        public float MaxLeanDown { get; set; } = 0.08f;
        /// <summary>A jump in height at least this big is a riser (world units).</summary>
        public float RiserHeight { get; set; } = 0.15f;
        /// <summary>Where the feet end when the walk stops partway up and partway down (0: one foot on each step, 1: both on the same step), and how long the settling step takes.</summary>
        public float StopUp { get; set; } = 0f;
        public float StopDown { get; set; } = 1f;
        public float SettleSeconds { get; set; } = 0.4f;
        /// <summary>The approach pacer (see Design_ApproachPacer.md): the most the walk rate may change on the approach, how far short of the far edge the toe lands going down, where on the first tread the foot lies going up (0 to 1), and the angles off square where the nudge fades.</summary>
        public float PacerMaxScale { get; set; } = 0.15f;
        public float EntryMargin { get; set; } = 0.08f;
        public float EntryFootFraction { get; set; } = 0.5f;
        public float AngleFadeStart { get; set; } = 40f;
        public float AngleFadeEnd { get; set; } = 70f;
        public float ApproachRange { get; set; } = 4f;

        // Slipping (surface grip): what a footfall needs, as package data. Defaults match SlipModel.
        public float SlipBase { get; set; } = 0.10f;
        public float SlipSpeed { get; set; } = 0.07f;
        public float SlipTurn { get; set; } = 0.04f;
        public float SlipSlope { get; set; } = 0.20f;
        public float SlipReferenceSpeed { get; set; } = 2.4f;
        public float SlipMaxTurn { get; set; } = 3f;

        /// <summary>The spec for a package's params: defaults, with each present key (named as the property, first letter lower case) applied.</summary>
        public static StairsSpec From(IReadOnlyDictionary<string, float> p)
        {
            var s = new StairsSpec();
            if (p == null) return s;
            void Get(string k, ref float v) { if (p.TryGetValue(k, out var x)) v = x; }
            float pm = s.PacerMaxScale, em = s.EntryMargin, ef = s.EntryFootFraction, af = s.AngleFadeStart, ae = s.AngleFadeEnd, ar = s.ApproachRange; Get("pacerMaxScale", ref pm); Get("entryMargin", ref em); Get("entryFootFraction", ref ef); Get("angleFadeStart", ref af); Get("angleFadeEnd", ref ae); Get("approachRange", ref ar);
            s.PacerMaxScale = pm; s.EntryMargin = em; s.EntryFootFraction = ef; s.AngleFadeStart = af; s.AngleFadeEnd = ae; s.ApproachRange = ar;
            float smt = s.SlipMaxTurn; Get("slipMaxTurn", ref smt); s.SlipMaxTurn = smt;
            float sb = s.SlipBase, sp = s.SlipSpeed, st = s.SlipTurn, sl = s.SlipSlope, sr = s.SlipReferenceSpeed;
            Get("slipBase", ref sb); Get("slipSpeed", ref sp); Get("slipTurn", ref st); Get("slipSlope", ref sl); Get("slipReferenceSpeed", ref sr);
            s.SlipBase = sb; s.SlipSpeed = sp; s.SlipTurn = st; s.SlipSlope = sl; s.SlipReferenceSpeed = sr;
            float su = s.StopUp, sd = s.StopDown, ss = s.SettleSeconds; Get("stopUp", ref su); Get("stopDown", ref sd); Get("settleSeconds", ref ss); s.StopUp = su; s.StopDown = sd; s.SettleSeconds = ss;
            float a = s.EntryMarkUp, b = s.EntryMarkDown, c = s.ApproachMaxScale, d = s.UpSpeed, e = s.DownSpeed, f = s.LeanUp, g = s.LeanDown, h = s.MaxLeanUp, i = s.MaxLeanDown, j = s.RiserHeight;
            Get("entryMarkUp", ref a); Get("entryMarkDown", ref b); Get("approachMaxScale", ref c); Get("upSpeed", ref d); Get("downSpeed", ref e);
            Get("leanUp", ref f); Get("leanDown", ref g); Get("maxLeanUp", ref h); Get("maxLeanDown", ref i); Get("riserHeight", ref j);
            s.EntryMarkUp = a; s.EntryMarkDown = b; s.ApproachMaxScale = c; s.UpSpeed = d; s.DownSpeed = e; s.LeanUp = f; s.LeanDown = g; s.MaxLeanUp = h; s.MaxLeanDown = i; s.RiserHeight = j;
            return s;
        }

        public void ApplyTo(FootStepSolver solver)
        {
            solver.ApproachMarkUp = EntryMarkUp; solver.ApproachMarkDown = EntryMarkDown; solver.ApproachMaxScale = ApproachMaxScale;
            solver.StopUp = StopUp >= 0.5f ? StopStyle.FeetTogether : StopStyle.OneFootPerStep; solver.StopDown = StopDown >= 0.5f ? StopStyle.FeetTogether : StopStyle.OneFootPerStep; solver.SettleSeconds = SettleSeconds;
        }
        public void ApplyTo(SlipModel m) { m.Base = SlipBase; m.KSpeed = SlipSpeed; m.KTurn = SlipTurn; m.SlopeK = SlipSlope; m.ReferenceSpeed = SlipReferenceSpeed; m.MaxTurnRate = SlipMaxTurn; }
        public void ApplyTo(ApproachPacer pacer) { pacer.MaxScale = PacerMaxScale; pacer.EntryMargin = EntryMargin; pacer.FootFraction = EntryFootFraction; pacer.AngleFadeStart = AngleFadeStart; pacer.AngleFadeEnd = AngleFadeEnd; pacer.Range = ApproachRange; }
        public void ApplyTo(TerrainGrade grade)
        {
            grade.UpSpeed = UpSpeed; grade.DownSpeed = DownSpeed; grade.LeanUp = LeanUp; grade.LeanDown = LeanDown;
            grade.MaxLeanUp = MaxLeanUp; grade.MaxLeanDown = MaxLeanDown; grade.RiserHeight = RiserHeight;
        }
    }
}
