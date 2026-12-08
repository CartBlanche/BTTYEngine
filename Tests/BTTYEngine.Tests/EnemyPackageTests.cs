using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BTTYEngine.Characters;
using BTTYEngine.Osmosis;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    /// <summary>What can be done to a character comes from the package it carries; "target." conditions read that character's state.</summary>
    public class EnemyPackageTests
    {
        static OsmosisDb Shipped()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "osmosis", "packages.json"))) dir = Path.GetDirectoryName(dir);
            var r = OsmosisDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "osmosis", "packages.json"));
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            return r.Value;
        }

        static OsmosisRuntime Runtime(OsmosisDb db, params string[] flags) => new OsmosisRuntime(db) { Flags = new HashSet<string>(flags, StringComparer.Ordinal) };

        static void Step(OsmosisRuntime o) => o.Step(new SimStep(0, 1f / 30f, 1));

        static bool Offered(OsmosisRuntime o) => o.Resolved.Has("interact.shield");

        [Fact]
        public void A_zombie_offers_itself_as_a_shield_only_while_stunned_free_and_within_reach()
        {
            var o = Runtime(Shipped(), "offHandFree");
            var enemy = o.AddSource("enemy1", "character.zombie", 0f, 0f, 1.5f);
            Step(o); Assert.False(Offered(o));
            enemy.SetFlag("stunned", true);
            Step(o); Assert.True(Offered(o));
            enemy.SetFlag("held", true);
            Step(o); Assert.False(Offered(o));
            enemy.SetFlag("held", false);
            o.Flags.Remove("offHandFree");
            Step(o); Assert.False(Offered(o));
            o.Flags.Add("offHandFree");
            enemy.Z = 8f;                                       // it moved away: sources move with their character
            Step(o); Assert.False(Offered(o));
        }

        [Fact]
        public void The_characters_own_flag_of_the_same_name_does_not_stand_in_for_the_targets()
        {
            var o = Runtime(Shipped(), "offHandFree", "stunned");
            o.AddSource("enemy1", "character.zombie", 0f, 0f, 1.5f);
            Step(o);
            Assert.False(Offered(o));
        }

        [Fact]
        public void The_nearer_of_two_stunned_enemies_is_the_one_offered()
        {
            var o = Runtime(Shipped(), "offHandFree");
            o.AddSource("a_far", "character.zombie", 0f, 0f, 2f).SetFlag("stunned", true);
            o.AddSource("b_near", "character.zombie", 0f, 0f, 1f).SetFlag("stunned", true);
            Step(o);
            Assert.Equal("b_near", o.Resolved.Grants.Single(g => g.CapabilityId == "interact.shield").SourceId);
        }

        [Fact]
        public void An_unknown_target_flag_is_rejected()
        {
            const string json = "{\"flagRegistry\":[\"stunned\"],\"packages\":[{\"id\":\"character.x\",\"sourceKind\":\"character\",\"activationRules\":{\"enterRadius\":1,\"exitRadius\":2},\"capabilities\":[{\"capabilityId\":\"interact.shield\",\"conditions\":[\"target.stuned\"]}]}]}";
            var r = OsmosisDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(json))));
            Assert.False(r.Ok);
            Assert.Contains(r.Diagnostics, d => d.ToString().Contains("OSM024"));
        }

        [Fact]
        public void The_hold_is_tuned_by_the_package()
        {
            Assert.True(Shipped().TryPackage("character.zombie", out var zombie));
            var hold = new ShieldHold { Reach = 0f, Ahead = 0f, Struggle = 0f };
            hold.Configure(zombie.Params);
            Assert.Equal(zombie.Params["hold.reach"], hold.Reach);
            Assert.Equal(zombie.Params["hold.ahead"], hold.Ahead);
            Assert.Equal(zombie.Params["hold.struggle"], hold.Struggle);
        }
    }
}
