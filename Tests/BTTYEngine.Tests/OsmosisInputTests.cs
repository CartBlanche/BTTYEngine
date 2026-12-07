using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BTTYEngine.Osmosis;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class OsmosisInputTests
    {
        enum Act { Move, Fire, Reload, Sit }

        static OsmosisDb Packages()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "osmosis", "packages.json"))) dir = Path.GetDirectoryName(dir);
            var r = OsmosisDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "osmosis", "packages.json")); Assert.True(r.Ok); return r.Value;
        }

        static OsmosisRuntime Runtime(OsmosisDb db, string package, bool contact = true)
        {
            var rt = new OsmosisRuntime(db) { CharacterPosition = Vector3.Zero, Flags = new HashSet<string> { "grounded", "handsFree", "standing" }, Contact = _ => contact };
            rt.AddSource("held", package, 0.2f, 0f, 0f); return rt;
        }
        static void Run(OsmosisRuntime rt, int steps, long start = 0)
        {
            for (int i = 0; i < steps; i++) { long t = start + i; rt.Step(new SimStep(t, 1f / 30f, SimRng.SplitMix64(1 ^ SimRng.SplitMix64((ulong)t)))); }
        }

        sealed class Stub : ICapabilityContext { public HashSet<string> Granted = new HashSet<string>(); public bool Has(string id) => Granted.Contains(id); }

        [Fact]
        public void AnActionNeedsOneOfItsCapabilitiesAndUngatedActionsAreAlwaysAvailable()
        {
            var input = new InputManager<Act>(); var ctx = new Stub();
            input.Capabilities = ctx;
            input.Require(Act.Fire, "weapon.fire", "weapon.fire.alt");
            Assert.True(input.IsAvailable(Act.Move));
            Assert.False(input.IsAvailable(Act.Fire));
            ctx.Granted.Add("weapon.fire.alt"); Assert.True(input.IsAvailable(Act.Fire));
            ctx.Granted.Clear(); Assert.False(input.IsAvailable(Act.Fire));
            Assert.Equal(new[] { "weapon.fire", "weapon.fire.alt" }, input.RequirementsOf(Act.Fire));
            input.Require(Act.Fire);                                    // no capabilities: the requirement is removed
            Assert.True(input.IsAvailable(Act.Fire)); Assert.Empty(input.RequirementsOf(Act.Fire));
        }

        [Fact]
        public void WithNoContextAGatedActionIsNeverAvailableAndAGatedActionReadsInactive()
        {
            var input = new InputManager<Act>();
            input.Require(Act.Fire, "weapon.fire");
            Assert.False(input.IsAvailable(Act.Fire));
            input.Bind(Act.Fire, Microsoft.Xna.Framework.Input.Keys.Space);
            Assert.False(input.IsHeld(Act.Fire)); Assert.False(input.IsPressed(Act.Fire)); Assert.Equal(0f, input.GetValue(Act.Fire));
        }

        [Fact]
        public void OsmosisGrantsOpenTheGateAndTheLingerKeepsItOpenBrieflyAfterADrop()
        {
            var db = Packages(); var rt = Runtime(db, "weapon.pistol.basic");
            var input = new InputManager<Act>(); input.Capabilities = new OsmosisCapabilityContext(rt);
            input.Require(Act.Fire, "weapon.fire");
            Assert.False(input.IsAvailable(Act.Fire));                  // nothing resolved yet
            Run(rt, 4); Assert.True(input.IsAvailable(Act.Fire));
            rt.Contact = _ => false; int open = 0;
            for (int i = 0; i < 40; i++) { Run(rt, 1, 4 + i); if (input.IsAvailable(Act.Fire)) open++; }
            Assert.InRange(open, 10, 20);                                // the 0.5 s linger, then closed
            Assert.False(input.IsAvailable(Act.Fire));
        }

        [Fact]
        public void HintsInThePackagesGateTheActionsWithMatchingNames()
        {
            var db = Packages(); var input = new InputManager<Act>();
            var gated = input.RequireFromHints(db);
            Assert.Contains(Act.Fire, gated); Assert.Contains(Act.Reload, gated);
            Assert.DoesNotContain(Act.Move, gated);
            Assert.Equal(new[] { "tool.chop", "tool.ignite", "weapon.fire", "weapon.throw" }, input.RequirementsOf(Act.Fire));     // the grenade's throw, the torch's use and the axe's chop carry the fire hint too
            Assert.Equal(new[] { "weapon.reload" }, input.RequirementsOf(Act.Reload));
            Assert.True(input.IsAvailable(Act.Move));
            Assert.Equal(gated, input.RequireFromHints(db));            // repeatable
        }

        [Fact]
        public void CooldownsComeFromThePackageAndSurviveLosingTheWeapon()
        {
            var db = Packages(); var rt = Runtime(db, "weapon.pistol.basic"); var cd = new CapabilityCooldowns(rt);
            Assert.Equal(-1f, cd.Remaining("weapon.fire", 0.0));         // not granted yet
            Assert.False(cd.TryUse("weapon.fire", 0.0));
            Run(rt, 4);
            Assert.True(cd.TryUse("weapon.fire", 10.0));                 // pistol: 0.25 s
            Assert.False(cd.TryUse("weapon.fire", 10.1)); Assert.Equal(0.15f, cd.Remaining("weapon.fire", 10.1), 3);
            Assert.True(cd.TryUse("weapon.fire", 10.25));
            // lose and regain: the cooldown is not skipped
            rt.Contact = _ => false; Run(rt, 40, 10);
            Assert.False(cd.TryUse("weapon.fire", 10.3));                // not granted any more
            rt.Contact = _ => true; Run(rt, 4, 60);
            Assert.False(cd.TryUse("weapon.fire", 10.4));                // still cooling down after regaining
            Assert.True(cd.TryUse("weapon.fire", 10.5));
            cd.Reset(); Assert.True(cd.TryUse("weapon.fire", 10.5));
        }

        [Fact]
        public void TheRifleHasItsOwnCooldownBecauseItWinsTheSharedGroup()
        {
            var db = Packages(); var rt = Runtime(db, "weapon.rifle.basic"); var cd = new CapabilityCooldowns(rt); Run(rt, 4);
            Assert.True(cd.TryUse("weapon.fire", 1.0)); Assert.False(cd.TryUse("weapon.fire", 1.1)); Assert.True(cd.TryUse("weapon.fire", 1.12));      // 0.12 s
        }
    }
}
