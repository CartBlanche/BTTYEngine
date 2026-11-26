using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BTTYEngine.Diagnostics;
using BTTYEngine.Osmosis;
using BTTYEngine.Sim;
using Xunit;

namespace BTTYEngine.Tests
{
    static class Osm
    {
        public static LoadResult<OsmosisDb> Load(string json) => OsmosisDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(json))));

        /// <summary>A package in JSON with the given fields. Radii default to 2 and 3.</summary>
        public static string Pkg(string id, int priority = 0, string mode = "exclusive", string group = null, string caps = null, float enter = 2f, float exit = 3f,
                                 float linger = 0f, float hard = 0f, string extra = "")
        {
            caps ??= "[{\"capabilityId\":\"test.cap.a\"}]";
            string g = group == null ? "" : $"\"conflictGroup\":\"{group}\",";
            return $"{{\"id\":\"{id}\",\"priority\":{priority},\"stackMode\":\"{mode}\",{g}\"activationRules\":{{\"enterRadius\":{enter},\"exitRadius\":{exit}}}," +
                   $"\"evictionRules\":{{\"lingerSeconds\":{linger},\"hardEvictDistance\":{hard}}},\"capabilities\":{caps}{extra}}}";
        }

        public static OsmosisDb Db(params string[] packages) =>
            Load("{\"packages\":[" + string.Join(",", packages) + "]}").Value;

        public static KnowledgePackage P(OsmosisDb db, string id) { db.TryPackage(id, out var p); return p; }

        public static Candidate C(OsmosisDb db, string packageId, string sourceId, float distance = 1f, int offset = 0, bool lingering = false)
        {
            var src = new SourceInstance(sourceId, P(db, packageId), 0, 0, 0) { PriorityOffset = offset };
            return new Candidate(src, (int)MathF.Floor(distance / OsmosisConstants.DistanceQuantum), lingering);
        }

        public static ResolvedSet Resolve(IReadOnlyList<Candidate> c, params string[] flags)
        {
            var r = new ResolvedSet();
            new CapabilityResolver().Resolve(c, new HashSet<string>(flags, StringComparer.Ordinal), r);
            return r;
        }
    }

    public class OsmosisDbTests
    {
        [Fact]
        public void LoadsAValidPackage()
        {
            var r = Osm.Load("{\"packages\":[" + Osm.Pkg("weapon.pistol.basic", 10, caps: "[{\"capabilityId\":\"weapon.fire\",\"conditions\":[\"handsFree\"],\"cooldownSeconds\":0.2,\"ikHints\":{\"hand\":\"grip\"}}]", linger: 0.5f, hard: 5f) + "]}");
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            var p = r.Value.Packages.Single();
            Assert.Equal(10, p.Priority);
            Assert.Equal(StackMode.Exclusive, p.Stack);
            Assert.Equal(0.5f, p.LingerSeconds);
            Assert.Equal("grip", p.Capabilities[0].IkHints["hand"]);
            Assert.Equal(new[] { "handsFree" }, p.Capabilities[0].Conditions);
        }

        [Theory]
        [InlineData("{ not json", "OSM001")]
        [InlineData("{\"packages\":[{\"displayName\":\"x\"}]}", "OSM002")]
        [InlineData("{\"packages\":[%A%,%A%]}", "OSM003")]
        [InlineData("{\"packages\":[%BADID%]}", "OSM004")]
        [InlineData("{\"packages\":[%BADKIND%]}", "OSM005")]
        [InlineData("{\"packages\":[%BADMODE%]}", "OSM006")]
        [InlineData("{\"packages\":[%NOENTER%]}", "OSM010")]
        [InlineData("{\"packages\":[%BADEXIT%]}", "OSM011")]
        [InlineData("{\"packages\":[%BADLINGER%]}", "OSM012")]
        [InlineData("{\"packages\":[%BADHARD%]}", "OSM013")]
        [InlineData("{\"packages\":[%NOCAPS%]}", "OSM020")]
        [InlineData("{\"packages\":[%BADCAP%]}", "OSM021")]
        [InlineData("{\"packages\":[%DUPCAP%]}", "OSM022")]
        [InlineData("{\"packages\":[%BADGROUP%]}", "OSM030")]
        [InlineData("{\"packages\":[%BADSLOTS%]}", "OSM014")]
        [InlineData("{\"packages\":[%BADCOOL%]}", "OSM025")]
        public void ReportsErrors(string template, string code)
        {
            string a = Osm.Pkg("test.pkg.a");
            string json = template
                .Replace("%A%", a)
                .Replace("%BADID%", Osm.Pkg("Bad Id"))
                .Replace("%BADKIND%", Osm.Pkg("test.pkg.a", extra: ",\"sourceKind\":\"weird\""))
                .Replace("%BADMODE%", Osm.Pkg("test.pkg.a", mode: "sideways"))
                .Replace("%NOENTER%", Osm.Pkg("test.pkg.a", enter: 0f, exit: 1f))
                .Replace("%BADEXIT%", Osm.Pkg("test.pkg.a", enter: 3f, exit: 2f))
                .Replace("%BADLINGER%", Osm.Pkg("test.pkg.a", linger: -1f))
                .Replace("%BADHARD%", Osm.Pkg("test.pkg.a", enter: 2f, exit: 3f, hard: 2.5f))
                .Replace("%NOCAPS%", Osm.Pkg("test.pkg.a", caps: "[]"))
                .Replace("%BADCAP%", Osm.Pkg("test.pkg.a", caps: "[{\"capabilityId\":\"NotDotted\"}]"))
                .Replace("%DUPCAP%", Osm.Pkg("test.pkg.a", caps: "[{\"capabilityId\":\"a.b\"},{\"capabilityId\":\"a.b\"}]"))
                .Replace("%BADGROUP%", Osm.Pkg("test.pkg.a", group: "Bad Group"))
                .Replace("%BADSLOTS%", Osm.Pkg("test.pkg.a", extra: ",\"slots\":-1"))
                .Replace("%BADCOOL%", Osm.Pkg("test.pkg.a", caps: "[{\"capabilityId\":\"a.b\",\"cooldownSeconds\":-1}]"));
            var r = Osm.Load(json);
            Assert.False(r.Ok);
            Assert.Null(r.Value);
            Assert.Contains(r.Diagnostics, d => d.Code == code && d.Severity == Severity.Error);
        }

        [Fact]
        public void RegistriesRejectUnknownIds()
        {
            var r = Osm.Load("{\"capabilityRegistry\":[\"weapon.fire\"],\"flagRegistry\":[\"handsFree\"],\"packages\":[" +
                Osm.Pkg("test.pkg.a", caps: "[{\"capabilityId\":\"weapon.jump\",\"conditions\":[\"flying\"]}]") + "]}");
            Assert.Contains(r.Diagnostics, d => d.Code == "OSM023");
            Assert.Contains(r.Diagnostics, d => d.Code == "OSM024");
        }

        [Fact]
        public void NegatedConditionsAreCheckedAgainstTheFlagRegistryByTheirBareName()
        {
            string Load(string cond) => "{\"capabilityRegistry\":[\"weapon.fire\"],\"flagRegistry\":[\"seated\"],\"packages\":[" +
                Osm.Pkg("test.pkg.a", caps: "[{\"capabilityId\":\"weapon.fire\",\"conditions\":[\"" + cond + "\"]}]") + "]}";
            Assert.DoesNotContain(Osm.Load(Load("!seated")).Diagnostics, d => d.Code == "OSM024");
            Assert.Contains(Osm.Load(Load("!flying")).Diagnostics, d => d.Code == "OSM024");
            Assert.Contains(Osm.Load(Load("!")).Diagnostics, d => d.Code == "OSM024");
        }

        [Fact]
        public void ASharedPackageGroupWithSeveralCapabilitiesWarnsAndACapabilityGroupFixesIt()
        {
            var shared = Osm.Load("{\"packages\":[" + Osm.Pkg("weapon.pistol", group: "weapon.primary",
                caps: "[{\"capabilityId\":\"weapon.fire\"},{\"capabilityId\":\"weapon.reload\"}]") + "]}");
            Assert.True(shared.Ok);                                              // a warning, not an error
            Assert.Contains(shared.Diagnostics, d => d.Code == "OSM031" && d.Severity == Severity.Warning);

            var split = Osm.Load("{\"packages\":[" + Osm.Pkg("weapon.pistol", group: "weapon.primary",
                caps: "[{\"capabilityId\":\"weapon.fire\"},{\"capabilityId\":\"weapon.reload\",\"conflictGroup\":\"weapon.reload\"}]") + "]}");
            Assert.DoesNotContain(split.Diagnostics, d => d.Code == "OSM031");
            Assert.Equal("weapon.reload", split.Value.TryPackage("weapon.pistol", out var pkg) ? pkg.Capabilities[1].ConflictGroup : null);

            var bad = Osm.Load("{\"packages\":[" + Osm.Pkg("weapon.pistol", caps: "[{\"capabilityId\":\"weapon.fire\",\"conflictGroup\":\"Not Dotted\"}]") + "]}");
            Assert.Contains(bad.Diagnostics, d => d.Code == "OSM030");
        }

        [Fact]
        public void ErrorsAreSpecificAboutWhichPackage()
        {
            var r = Osm.Load("{\"packages\":[" + Osm.Pkg("test.good.one") + "," + Osm.Pkg("test.bad.one", enter: 3f, exit: 2f) + "]}");
            var d = r.Diagnostics.Single(x => x.Code == "OSM011");
            Assert.Contains("test.bad.one", d.Path);
        }

        [Fact]
        public void IdsMergeAcrossFilesAndLoadIsOrdinalSorted()
        {
            var r = OsmosisDb.Load(("a.json", new MemoryStream(Encoding.UTF8.GetBytes("{\"packages\":[" + Osm.Pkg("test.zeta.one") + "]}"))),
                                   ("b.json", new MemoryStream(Encoding.UTF8.GetBytes("{\"packages\":[" + Osm.Pkg("test.alpha.one") + "]}"))));
            Assert.True(r.Ok);
            Assert.Equal(new[] { "test.alpha.one", "test.zeta.one" }, r.Value.Packages.Select(p => p.Id));
        }

        [Fact]
        public void ShippedSamplePackagesAreClean()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "osmosis", "packages.json"))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            var r = OsmosisDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "osmosis", "packages.json"));
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            Assert.Empty(r.Diagnostics);
            Assert.True(r.Value.TryPackage("weapon.pistol.basic", out _));
            Assert.True(r.Value.TryPackage("environment.stairs.standard", out _));
        }

        [Fact]
        public void MissingFileIsADiagnostic()
        {
            var r = OsmosisDb.LoadFromFiles("/no/such/packages.json");
            Assert.False(r.Ok);
            Assert.Contains(r.Diagnostics, d => d.Code == "OSM000");
        }

        [Theory]
        [InlineData("movement.stairs.up", true)]
        [InlineData("a.b", true)]
        [InlineData("single", false)]
        [InlineData("Has.Upper", false)]
        [InlineData("has space.x", false)]
        [InlineData("", false)]
        public void IdFormat(string id, bool ok) => Assert.Equal(ok, OsmosisDb.IsValidId(id));
    }

    public class ActivationTrackerTests
    {
        static (ActivationTracker t, SourceInstance s) Setup(float enter = 2f, float exit = 3f, float linger = 0.5f, float hard = 0f, string extra = "")
        {
            var db = Osm.Db(Osm.Pkg("test.pkg.a", enter: enter, exit: exit, linger: linger, hard: hard, extra: extra));
            return (new ActivationTracker(), new SourceInstance("src", Osm.P(db, "test.pkg.a"), 0, 0, 0));
        }

        static (List<Candidate> c, List<Eviction> e) Step(ActivationTracker t, SourceInstance s, float distance, long tick, float dt = 0.1f, bool los = true, bool contact = true)
        {
            var c = new List<Candidate>(); var e = new List<Eviction>();
            t.Update(new[] { new SourceSample(s, distance, los, contact) }, dt, tick, c, e);
            return (c, e);
        }

        [Fact]
        public void ActivatesInsideEnterRadiusOnly()
        {
            var (t, s) = Setup();
            Assert.Empty(Step(t, s, 2.5f, 0).c);        // between enter and exit but never entered: not active
            Assert.Single(Step(t, s, 1.9f, 1).c);
        }

        [Fact]
        public void StaysActiveBetweenEnterAndExit()
        {
            var (t, s) = Setup();
            Step(t, s, 1f, 0);
            var (c, e) = Step(t, s, 2.9f, 1);
            Assert.Single(c); Assert.False(c[0].Lingering); Assert.Empty(e);
        }

        [Fact]
        public void JitterAroundTheEnterRadiusGrantsOnceAndNeverFlickers()
        {
            var (t, s) = Setup(enter: 2f, exit: 3f, linger: 0f);
            var rng = new SimRng(5);
            int transitions = 0; bool was = false;
            for (int i = 0; i < 500; i++)
            {
                float d = 2f + rng.NextFloat(-0.4f, 0.4f);        // never reaches the exit radius
                var (c, _) = Step(t, s, d, i);
                bool now = c.Count > 0;
                if (i == 0 && d > 2f) { Assert.False(now); }
                if (now != was) transitions++;
                was = now;
            }
            Assert.True(transitions <= 1, $"{transitions} transitions");
        }

        [Fact]
        public void LingersForExactlyTheConfiguredStepsThenEvictsWithTimeout()
        {
            var (t, s) = Setup(linger: 0.5f);                    // 0.5 s at 0.1 s per step = 5 steps
            Step(t, s, 1f, 0);
            int lingering = 0; List<Eviction> ev = null; long evictedAt = -1;
            for (int i = 1; i <= 10; i++)
            {
                var (c, e) = Step(t, s, 5f, i);
                if (c.Count > 0) { Assert.True(c[0].Lingering); lingering++; }
                else { ev = e; evictedAt = i; break; }
            }
            Assert.Equal(5, lingering);
            Assert.Equal(6, evictedAt);
            Assert.Equal(EvictReason.Timeout, ev.Single().Reason);
        }

        [Fact]
        public void ReturningDuringLingerRevivesAndResetsTheTimer()
        {
            var (t, s) = Setup(linger: 0.5f);
            Step(t, s, 1f, 0);
            for (int i = 1; i <= 3; i++) Assert.True(Step(t, s, 5f, i).c[0].Lingering);
            var back = Step(t, s, 2.5f, 4);                       // within exit radius: active again
            Assert.False(back.c.Single().Lingering);
            for (int i = 5; i <= 9; i++) Assert.True(Step(t, s, 5f, i).c.Single().Lingering);   // a fresh full linger
            Assert.Empty(Step(t, s, 5f, 10).c);
        }

        [Fact]
        public void NoLingerEvictsImmediatelyWithTheCause()
        {
            var (t, s) = Setup(linger: 0f);
            Step(t, s, 1f, 0);
            var (c, e) = Step(t, s, 5f, 1);
            Assert.Empty(c);
            Assert.Equal(EvictReason.Distance, e.Single().Reason);
        }

        [Fact]
        public void HardEvictDistanceEvictsAtOnceEvenWhileLingering()
        {
            var (t, s) = Setup(linger: 5f, hard: 6f);
            Step(t, s, 1f, 0);
            Assert.True(Step(t, s, 4f, 1).c.Single().Lingering);
            var (c, e) = Step(t, s, 7f, 2);
            Assert.Empty(c);
            Assert.Equal(EvictReason.HardDistance, e.Single().Reason);
        }

        [Fact]
        public void LineOfSightAndContactRulesGateActivationAndEviction()
        {
            var db = Osm.Db(Osm.Pkg("test.pkg.a", linger: 0f, extra: ",\"x\":0").Replace("\"activationRules\":{", "\"activationRules\":{\"requiresLineOfSight\":true,\"requiresContact\":true,"));
            var t = new ActivationTracker();
            var s = new SourceInstance("src", Osm.P(db, "test.pkg.a"), 0, 0, 0);
            Assert.Empty(Step(t, s, 1f, 0, los: false).c);
            Assert.Empty(Step(t, s, 1f, 1, contact: false).c);
            Assert.Single(Step(t, s, 1f, 2).c);
            var (c, e) = Step(t, s, 1f, 3, los: false);
            Assert.Empty(c);
            Assert.Equal(EvictReason.ConditionFailed, e.Single().Reason);
        }

        [Fact]
        public void DisabledAndRemovedSourcesAreEvictedWithTheirReason()
        {
            var (t, s) = Setup(linger: 5f);
            Step(t, s, 1f, 0);
            s.Enabled = false;
            Assert.Equal(EvictReason.Disabled, Step(t, s, 1f, 1).e.Single().Reason);

            s.Enabled = true; Step(t, s, 1f, 2);
            var c = new List<Candidate>(); var e = new List<Eviction>();
            t.Update(Array.Empty<SourceSample>(), 0.1f, 3, c, e);
            Assert.Equal(EvictReason.Removed, e.Single().Reason);
            Assert.Equal(0, t.TrackedCount);
        }

        [Fact]
        public void DistancesAreQuantised()
        {
            var (t, s) = Setup();
            float q = OsmosisConstants.DistanceQuantum;
            int a = Step(t, s, 1.0f + q * 0.1f, 0).c.Single().DistanceQuantum;
            int b = Step(t, s, 1.0f + q * 0.2f, 1).c.Single().DistanceQuantum;
            Assert.Equal(a, b);
        }

        [Fact]
        public void OutputOrderDoesNotDependOnSampleOrder()
        {
            var db = Osm.Db(Osm.Pkg("test.pkg.a"));
            var s1 = new SourceInstance("b", Osm.P(db, "test.pkg.a"), 0, 0, 0);
            var s2 = new SourceInstance("a", Osm.P(db, "test.pkg.a"), 0, 0, 0);
            var t = new ActivationTracker(); var c = new List<Candidate>(); var e = new List<Eviction>();
            t.Update(new[] { new SourceSample(s1, 1f), new SourceSample(s2, 1f) }, 0.1f, 0, c, e);
            Assert.Equal(new[] { "a", "b" }, c.Select(x => x.Source.SourceId));
        }
    }
}
