using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BTTYEngine.Diagnostics;
using BTTYEngine.Osmosis;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class OsmosisResolverTests
    {
        const string Cap = "[{\"capabilityId\":\"weapon.fire\"}]";

        static OsmosisDb Weapons() => Osm.Db(
            Osm.Pkg("weapon.pistol", 10, group: "weapon.primary", caps: Cap),
            Osm.Pkg("weapon.rifle", 20, group: "weapon.primary", caps: Cap),
            Osm.Pkg("weapon.knife", 10, group: "weapon.primary", caps: "[{\"capabilityId\":\"weapon.stab\"}]"));

        [Fact]
        public void HigherPackagePriorityWinsRegardlessOfDistance()
        {
            var db = Weapons();
            var r = Osm.Resolve(new[] { Osm.C(db, "weapon.pistol", "near", 0.1f), Osm.C(db, "weapon.rifle", "far", 5f) });
            Assert.Equal("far", r.Grants.Single().SourceId);
            Assert.Contains(r.Trace, t => t.SourceId == "near" && t.Outcome == Outcome.LostPriority && t.WinnerSourceId == "far");
        }

        [Fact]
        public void InstanceOffsetBeatsDistanceWhenPrioritiesMatch()
        {
            var db = Weapons();
            var r = Osm.Resolve(new[] { Osm.C(db, "weapon.pistol", "a", 0.1f), Osm.C(db, "weapon.pistol", "b", 5f, offset: 1) });
            Assert.Equal("b", r.Grants.Single().SourceId);
            Assert.Contains(r.Trace, t => t.SourceId == "a" && t.Outcome == Outcome.LostOffset);
        }

        [Fact]
        public void NearerWinsWhenPriorityAndOffsetMatch()
        {
            var db = Weapons();
            var r = Osm.Resolve(new[] { Osm.C(db, "weapon.pistol", "far", 3f), Osm.C(db, "weapon.pistol", "near", 1f) });
            Assert.Equal("near", r.Grants.Single().SourceId);
            Assert.Contains(r.Trace, t => t.SourceId == "far" && t.Outcome == Outcome.LostDistance);
        }

        [Fact]
        public void SourceIdBreaksExactTiesOrdinally()
        {
            var db = Weapons();
            var r = Osm.Resolve(new[] { Osm.C(db, "weapon.pistol", "b", 1f), Osm.C(db, "weapon.pistol", "B", 1f), Osm.C(db, "weapon.pistol", "a", 1f) });
            Assert.Equal("B", r.Grants.Single().SourceId);        // ordinal: uppercase sorts before lowercase, no culture rules
            Assert.Equal(2, r.Trace.Count(t => t.Outcome == Outcome.LostSourceId));
        }

        [Fact]
        public void DistanceJitterBelowTheQuantumCannotFlipAWinner()
        {
            var db = Weapons();
            float q = OsmosisConstants.DistanceQuantum;
            // Two sources a hair apart: after quantising they tie, so the sourceId decides, whatever the float noise.
            var winners = new HashSet<string>();
            var rng = new SimRng(11);
            for (int i = 0; i < 200; i++)
            {
                float da = 1.0f + rng.NextFloat(0f, q * 0.4f), db2 = 1.0f + rng.NextFloat(0f, q * 0.4f);
                var r = Osm.Resolve(new[] { Osm.C(db, "weapon.pistol", "alpha", da), Osm.C(db, "weapon.pistol", "beta", db2) });
                winners.Add(r.Grants.Single().SourceId);
            }
            Assert.Equal(new[] { "alpha" }, winners);
        }

        [Fact]
        public void ConflictGroupLetsDifferentCapabilitiesCompeteAndLosersAreSuppressed()
        {
            var db = Weapons();
            var r = Osm.Resolve(new[] { Osm.C(db, "weapon.knife", "k", 0.5f), Osm.C(db, "weapon.rifle", "r", 3f) });
            Assert.Equal("weapon.fire", r.Grants.Single().CapabilityId);   // the rifle's group win suppresses the knife's different capability
            Assert.Contains(r.Trace, t => t.SourceId == "k" && t.CapabilityId == "weapon.stab" && t.Outcome == Outcome.LostPriority);
        }

        [Fact]
        public void WithoutAConflictGroupEachCapabilityIdCompetesOnlyWithItself()
        {
            var db = Osm.Db(Osm.Pkg("test.a.one", caps: "[{\"capabilityId\":\"x.one\"}]"), Osm.Pkg("test.b.one", caps: "[{\"capabilityId\":\"x.two\"}]"));
            var r = Osm.Resolve(new[] { Osm.C(db, "test.a.one", "a"), Osm.C(db, "test.b.one", "b") });
            Assert.Equal(new[] { "x.one", "x.two" }, r.Grants.Select(g => g.CapabilityId));
        }

        [Fact]
        public void AdditiveSourcesAllContribute()
        {
            var db = Osm.Db(Osm.Pkg("test.stairs.one", mode: "additive", caps: "[{\"capabilityId\":\"movement.stairs.up\"}]"));
            var r = Osm.Resolve(new[] { Osm.C(db, "test.stairs.one", "s1"), Osm.C(db, "test.stairs.one", "s2") });
            Assert.Equal(2, r.Grants.Count);
            Assert.All(r.Grants, g => Assert.True(g.Additive));
            Assert.All(r.Trace, t => Assert.Equal(Outcome.Merged, t.Outcome));
        }

        [Fact]
        public void OverrideSuppressesEverythingElseInTheGroup()
        {
            var db = Osm.Db(
                Osm.Pkg("test.normal.one", 50, "exclusive", "test.group", Cap),
                Osm.Pkg("test.add.one", 60, "additive", "test.group", Cap),
                Osm.Pkg("test.over.one", 1, "override", "test.group", Cap));
            var r = Osm.Resolve(new[] { Osm.C(db, "test.normal.one", "n"), Osm.C(db, "test.add.one", "a"), Osm.C(db, "test.over.one", "o") });
            Assert.Equal("o", r.Grants.Single().SourceId);        // even with the lowest priority: mode precedence comes first
            Assert.Equal(2, r.Trace.Count(t => t.Outcome == Outcome.Overridden));
        }

        [Fact]
        public void ExclusiveBeatsAdditiveInAMixedGroup()
        {
            var db = Osm.Db(Osm.Pkg("test.add.one", 99, "additive", "test.group", Cap), Osm.Pkg("test.excl.one", 1, "exclusive", "test.group", Cap));
            var r = Osm.Resolve(new[] { Osm.C(db, "test.add.one", "a"), Osm.C(db, "test.excl.one", "e") });
            Assert.Equal("e", r.Grants.Single().SourceId);
            Assert.Contains(r.Trace, t => t.SourceId == "a" && t.Outcome == Outcome.ExclusiveSuppressed);
        }

        [Fact]
        public void SeveralOverridesFallBackToTheNormalOrdering()
        {
            var db = Osm.Db(Osm.Pkg("test.o.low", 1, "override", "test.group", Cap), Osm.Pkg("test.o.high", 5, "override", "test.group", Cap));
            var r = Osm.Resolve(new[] { Osm.C(db, "test.o.low", "l"), Osm.C(db, "test.o.high", "h") });
            Assert.Equal("h", r.Grants.Single().SourceId);
            Assert.Contains(r.Trace, t => t.SourceId == "l" && t.Outcome == Outcome.LostPriority);
        }

        [Fact]
        public void ConditionsFilterCapabilitiesAndAreExplained()
        {
            var db = Osm.Db(Osm.Pkg("test.gun.one", caps: "[{\"capabilityId\":\"weapon.fire\",\"conditions\":[\"handsFree\",\"grounded\"]},{\"capabilityId\":\"weapon.aim\"}]"));
            var none = Osm.Resolve(new[] { Osm.C(db, "test.gun.one", "g") });
            Assert.Equal(new[] { "weapon.aim" }, none.Grants.Select(x => x.CapabilityId));
            var t = none.Trace.Single(x => x.Outcome == Outcome.ConditionFailed);
            Assert.Equal("weapon.fire", t.CapabilityId);
            Assert.Contains("grounded", t.Detail);

            var partial = Osm.Resolve(new[] { Osm.C(db, "test.gun.one", "g") }, "handsFree");
            Assert.False(partial.Has("weapon.fire"));
            var full = Osm.Resolve(new[] { Osm.C(db, "test.gun.one", "g") }, "handsFree", "grounded");
            Assert.True(full.Has("weapon.fire"));
        }

        [Fact]
        public void ANegatedConditionNeedsTheFlagToBeAbsent()
        {
            var db = Osm.Db(Osm.Pkg("test.gun.one", caps: "[{\"capabilityId\":\"weapon.fire\",\"conditions\":[\"!seated\"]},{\"capabilityId\":\"weapon.aim\",\"conditions\":[\"grounded\",\"!swimming\"]}]"));
            var free = Osm.Resolve(new[] { Osm.C(db, "test.gun.one", "g") }, "grounded");
            Assert.True(free.Has("weapon.fire")); Assert.True(free.Has("weapon.aim"));
            var seated = Osm.Resolve(new[] { Osm.C(db, "test.gun.one", "g") }, "grounded", "seated");
            Assert.False(seated.Has("weapon.fire")); Assert.True(seated.Has("weapon.aim"));
            var swimming = Osm.Resolve(new[] { Osm.C(db, "test.gun.one", "g") }, "grounded", "swimming");
            Assert.True(swimming.Has("weapon.fire")); Assert.False(swimming.Has("weapon.aim"));
            Assert.Contains("!seated", seated.Trace.Single(x => x.Outcome == Outcome.ConditionFailed).Detail);
        }

        [Fact]
        public void CapabilitiesOfOnePackageShareItsGroupUnlessTheyNameTheirOwn()
        {
            // Both capabilities fall in the package's group, so only the first wins: the trap the pistol's reload fell into.
            var shared = Osm.Db(Osm.Pkg("weapon.pistol", 10, group: "weapon.primary",
                caps: "[{\"capabilityId\":\"weapon.fire\"},{\"capabilityId\":\"weapon.reload\"}]"));
            var one = Osm.Resolve(new[] { Osm.C(shared, "weapon.pistol", "p") });
            Assert.Single(one.Grants);
            Assert.Equal("weapon.fire", one.Grants[0].CapabilityId);          // the first listed capability wins the shared group
            Assert.Contains(one.Trace, t => t.CapabilityId == "weapon.reload" && t.Outcome != Outcome.Granted);

            // Naming its own group frees the reload; it still competes with other reloads.
            var split = Osm.Db(
                Osm.Pkg("weapon.pistol", 10, group: "weapon.primary", caps: "[{\"capabilityId\":\"weapon.fire\"},{\"capabilityId\":\"weapon.reload\",\"conflictGroup\":\"weapon.reload\"}]"),
                Osm.Pkg("weapon.rifle", 20, group: "weapon.primary", caps: "[{\"capabilityId\":\"weapon.fire\"},{\"capabilityId\":\"weapon.reload\",\"conflictGroup\":\"weapon.reload\"}]"));
            var both = Osm.Resolve(new[] { Osm.C(split, "weapon.pistol", "p") });
            Assert.True(both.Has("weapon.fire")); Assert.True(both.Has("weapon.reload"));
            var two = Osm.Resolve(new[] { Osm.C(split, "weapon.pistol", "p"), Osm.C(split, "weapon.rifle", "r") });
            Assert.Equal(2, two.Grants.Count);                                  // one fire and one reload: the rifle wins each group on priority
            Assert.All(two.Grants, g => Assert.Equal("r", g.SourceId));
        }

        [Fact]
        public void AFailedConditionDoesNotLetALowerSourceWinByDefaultSilently()
        {
            // The rifle's capability is filtered out by a missing flag, so the pistol takes the group, and the trace says why the rifle is absent.
            var db = Osm.Db(
                Osm.Pkg("weapon.pistol", 10, group: "weapon.primary", caps: Cap),
                Osm.Pkg("weapon.rifle", 20, group: "weapon.primary", caps: "[{\"capabilityId\":\"weapon.fire\",\"conditions\":[\"armed\"]}]"));
            var r = Osm.Resolve(new[] { Osm.C(db, "weapon.pistol", "p"), Osm.C(db, "weapon.rifle", "r") });
            Assert.Equal("p", r.Grants.Single().SourceId);
            Assert.Contains(r.Trace, t => t.SourceId == "r" && t.Outcome == Outcome.ConditionFailed);
        }

        [Fact]
        public void LingeringFlagCarriesThroughToTheGrant()
        {
            var db = Weapons();
            var r = Osm.Resolve(new[] { Osm.C(db, "weapon.pistol", "p", lingering: true) });
            Assert.True(r.Grants.Single().Lingering);
        }

        [Fact]
        public void EmptyInputGivesEmptyOutput()
        {
            var r = Osm.Resolve(Array.Empty<Candidate>());
            Assert.Empty(r.Grants); Assert.Empty(r.Trace);
        }

        // ---- Property: permutation invariance (spec rule 3) ----

        static string Fingerprint(ResolvedSet r) =>
            string.Join("|", r.Grants.Select(g => $"{g.CapabilityId}<{g.SourceId}:{g.Additive}")) + "##" +
            string.Join("|", r.Trace.Select(t => $"{t.Group}/{t.CapabilityId}/{t.SourceId}:{t.Outcome}:{t.WinnerSourceId}:{t.Detail}"));

        [Fact]
        public void ResultsAreIdenticalForEveryShuffleOfTheCandidates()
        {
            var db = Osm.Db(
                Osm.Pkg("weapon.pistol", 10, group: "weapon.primary", caps: Cap),
                Osm.Pkg("weapon.rifle", 20, group: "weapon.primary", caps: Cap),
                Osm.Pkg("test.add.one", 5, "additive", "weapon.primary", Cap),
                Osm.Pkg("test.over.one", 1, "override", "env.zone", "[{\"capabilityId\":\"zone.lock\"}]"),
                Osm.Pkg("test.excl.one", 9, "exclusive", "env.zone", "[{\"capabilityId\":\"zone.open\"}]"),
                Osm.Pkg("test.stairs.one", 5, "additive", null, "[{\"capabilityId\":\"movement.stairs.up\",\"conditions\":[\"grounded\"]},{\"capabilityId\":\"movement.stairs.down\"}]"));
            string[] packageIds = { "weapon.pistol", "weapon.rifle", "test.add.one", "test.over.one", "test.excl.one", "test.stairs.one" };

            var rng = new SimRng(2024);
            for (int trial = 0; trial < 60; trial++)
            {
                // A random scene: 2 to 14 candidates with random packages, offsets, distances (some exact ties) and ids.
                int n = 2 + rng.NextInt(13);
                var cands = new List<Candidate>();
                for (int i = 0; i < n; i++)
                    cands.Add(Osm.C(db, packageIds[rng.NextInt(packageIds.Length)], "s" + rng.NextInt(6) + (rng.Chance(0.3f) ? "X" : ""),
                                    1f + rng.NextInt(4) * 0.5f, rng.NextInt(3) - 1, rng.Chance(0.2f)));
                // Source ids may repeat; make them unique but keep the random character.
                cands = cands.GroupBy(c => c.Source.SourceId).Select(g => g.First()).ToList();

                string expected = Fingerprint(Osm.Resolve(cands, "grounded"));
                for (int shuffle = 0; shuffle < 100; shuffle++)
                {
                    var copy = new List<Candidate>(cands);
                    for (int k = copy.Count - 1; k > 0; k--) { int j = rng.NextInt(k + 1); (copy[k], copy[j]) = (copy[j], copy[k]); }
                    Assert.Equal(expected, Fingerprint(Osm.Resolve(copy, "grounded")));
                }
            }
        }

        [Fact]
        public void EveryCandidateEntryIsExplainedExactlyOnce()
        {
            var db = Weapons();
            var cands = new[] { Osm.C(db, "weapon.pistol", "a"), Osm.C(db, "weapon.rifle", "b"), Osm.C(db, "weapon.knife", "c") };
            var r = Osm.Resolve(cands);
            int entries = cands.Sum(c => c.Source.Package.Capabilities.Count);
            Assert.Equal(entries, r.Trace.Count);
            Assert.Equal(r.Trace.Count, r.Trace.Select(t => (t.SourceId, t.CapabilityId)).Distinct().Count());
        }

        [Fact]
        public void ReusingAResultObjectDoesNotLeakEarlierResults()
        {
            var db = Weapons();
            var resolver = new CapabilityResolver(); var result = new ResolvedSet();
            resolver.Resolve(new[] { Osm.C(db, "weapon.rifle", "r") }, new HashSet<string>(), result);
            resolver.Resolve(new[] { Osm.C(db, "weapon.pistol", "p") }, new HashSet<string>(), result);
            Assert.Equal("p", result.Grants.Single().SourceId);
            Assert.Single(result.Trace);
        }
    }

    public class OsmosisRuntimeTests
    {
        static OsmosisDb Db() => Osm.Db(
            Osm.Pkg("weapon.pistol", 10, group: "weapon.primary", enter: 1.5f, exit: 2f, linger: 0.5f, hard: 4f, caps: "[{\"capabilityId\":\"weapon.fire\"}]"),
            Osm.Pkg("weapon.rifle", 20, group: "weapon.primary", enter: 1.5f, exit: 2f, linger: 0.5f, hard: 4f, caps: "[{\"capabilityId\":\"weapon.fire\"}]"));

        static void Run(OsmosisRuntime rt, SimClock clock, Func<int, Vector3> path, int frames)
        {
            for (int f = 0; f < frames; f++) { rt.CharacterPosition = path(f); clock.Advance(1.0 / 60); }
        }

        [Fact]
        public void WalkingUpToAPickupGrantsItAndWalkingAwayLingersThenRevokes()
        {
            var tel = new Telemetry();
            var rt = new OsmosisRuntime(Db(), tel);
            var clock = new SimClock(1); clock.Add(rt);
            rt.AddSource("pistol1", "weapon.pistol", 0, 0, 0);
            var log = new List<string>();
            rt.GrantChanged += (cap, src, why) => log.Add($"{cap}:{src}:{why}");

            Run(rt, clock, f => new Vector3(6f - f * 0.05f, 0, 0), 100);     // walks in from 6 to 1 units
            Assert.True(rt.Resolved.Has("weapon.fire"));
            Assert.Equal("weapon.fire:pistol1:granted", log.Single());

            Run(rt, clock, f => new Vector3(1f + f * 0.05f, 0, 0), 60);       // walks away from 1 to 4 units
            Assert.False(rt.Resolved.Has("weapon.fire"));
            Assert.EndsWith("Timeout", log.Last());   // left the exit radius, lingered half a second, then timed out (never reached the 4 unit hard limit)
            Assert.Equal(1, tel.Counter("osmosis.granted"));
            Assert.Equal(1, tel.Counter("osmosis.revoked"));
        }

        [Fact]
        public void NoFlickerWhenJitteringAcrossTheEnterRadius()
        {
            var rt = new OsmosisRuntime(Db());
            var clock = new SimClock(1); clock.Add(rt);
            rt.AddSource("p", "weapon.pistol", 0, 0, 0);
            int changes = 0; rt.GrantChanged += (_, _, _) => changes++;
            var rng = new SimRng(3);
            Run(rt, clock, f => new Vector3(1.5f + rng.NextFloat(-0.3f, 0.3f), 0, 0), 600);   // stays inside the exit radius of 2
            Assert.InRange(changes, 0, 1);
            Assert.True(rt.Resolved.Has("weapon.fire"));
        }

        [Fact]
        public void TheRifleWinsOverTheNearerPistolAndTheTraceSaysWhy()
        {
            var rt = new OsmosisRuntime(Db());
            var clock = new SimClock(1); clock.Add(rt);
            rt.AddSource("pistol1", "weapon.pistol", 0.2f, 0, 0);
            rt.AddSource("rifle1", "weapon.rifle", 1f, 0, 0);
            Run(rt, clock, _ => Vector3.Zero, 10);
            Assert.Equal("rifle1", rt.Resolved.Grants.Single().SourceId);
            Assert.Contains(rt.Resolved.Trace, t => t.SourceId == "pistol1" && t.Outcome == Outcome.LostPriority);
        }

        [Fact]
        public void BadSourcesAreReportedNeverSilentlyIgnored()
        {
            var tel = new Telemetry();
            var rt = new OsmosisRuntime(Db(), tel);
            Assert.Null(rt.AddSource("x", "no.such.package", 0, 0, 0));
            Assert.NotNull(rt.AddSource("y", "weapon.pistol", 0, 0, 0));
            Assert.Null(rt.AddSource("y", "weapon.pistol", 0, 0, 0));
            Assert.Null(rt.AddSource("", "weapon.pistol", 0, 0, 0));
            Assert.Equal(new[] { "OSM100", "OSM102", "OSM101" }, rt.Diagnostics.Select(d => d.Code));
            Assert.Equal(3, tel.Counter("osmosis.errors"));
            Assert.Contains(tel.Events(), e => e.Name == "osmosis error");
        }

        [Fact]
        public void DisablingASourceRevokesItWithTheDisabledReason()
        {
            var rt = new OsmosisRuntime(Db());
            var clock = new SimClock(1); clock.Add(rt);
            var s = rt.AddSource("p", "weapon.pistol", 0, 0, 0);
            string last = null; rt.GrantChanged += (_, _, why) => last = why;
            Run(rt, clock, _ => Vector3.Zero, 10);
            Assert.True(rt.Resolved.Has("weapon.fire"));
            s.Enabled = false;
            Run(rt, clock, _ => Vector3.Zero, 10);
            Assert.False(rt.Resolved.Has("weapon.fire"));
            Assert.Equal("Disabled", last);
        }

        [Fact]
        public void FlagsDecideWhichCapabilitiesAreOffered()
        {
            var db = Osm.Db(Osm.Pkg("test.gun.one", caps: "[{\"capabilityId\":\"weapon.fire\",\"conditions\":[\"handsFree\"]}]"));
            var rt = new OsmosisRuntime(db) { Flags = new HashSet<string>() };
            var clock = new SimClock(1); clock.Add(rt);
            rt.AddSource("g", "test.gun.one", 0, 0, 0);
            Run(rt, clock, _ => Vector3.Zero, 10);
            Assert.False(rt.Resolved.Has("weapon.fire"));
            rt.Flags.Add("handsFree");
            Run(rt, clock, _ => Vector3.Zero, 10);
            Assert.True(rt.Resolved.Has("weapon.fire"));
        }

        [Fact]
        public void ReplayOfAScriptedWalkIsIdenticalEveryTime()
        {
            ulong Go()
            {
                var rt = new OsmosisRuntime(Db());
                var clock = new SimClock(9); clock.Add(rt);
                rt.AddSource("pistol1", "weapon.pistol", 0, 0, 0);
                rt.AddSource("rifle1", "weapon.rifle", 6, 0, 0);
                var h = SimHash.Create();
                for (int f = 0; f < 600; f++)
                {
                    rt.CharacterPosition = new Vector3(-3f + 12f * (0.5f + 0.5f * MathF.Sin(f * 0.02f)), 0, 0);
                    clock.Advance(1.0 / 60);
                    foreach (var g in rt.Resolved.Grants) { h.Add(g.SourceId.GetHashCode() == 0 ? 0 : (long)g.SourceId.Length); h.Add(g.CapabilityId.Length); h.Add(g.Lingering); }
                    h.Add(rt.Resolved.Grants.Count);
                }
                return h.Value;
            }
            Assert.Equal(Go(), Go());
        }
    }
}
