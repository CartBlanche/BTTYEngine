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
    /// <summary>Checks the data in VoxelShooter/Core/Content/weapons.json the way the game uses it (see HeroWeapons.cs).</summary>
    public class ShooterWeaponsTests
    {
        static readonly string[] Unlocks = { "ship.level0.laser", "ship.level1.twin", "ship.level2.orb", "ship.level3.spread", "ship.level4.wings", "ship.level5.rocket" };
        static readonly string[] Patterns = { "weapon.fire.spread.wings", "weapon.fire.spread", "weapon.fire.laser2", "weapon.fire.laser1" };

        static OsmosisDb Db()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "VoxelShooter", "Core", "Content", "weapons.json"))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            var r = OsmosisDb.LoadFromFiles(Path.Combine(dir, "VoxelShooter", "Core", "Content", "weapons.json"));
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics)); return r.Value;
        }

        static OsmosisRuntime Equipped(OsmosisDb db, int level)
        {
            var rt = new OsmosisRuntime(db) { CharacterPosition = Vector3.Zero };
            for (int l = 0; l <= level; l++) rt.AddSource(Unlocks[l], Unlocks[l], 0f, 0f, 0f);
            for (int i = 0; i < 8; i++) rt.Step(new SimStep(i, 1f / 30f, SimRng.SplitMix64((ulong)i)));
            return rt;
        }

        [Fact]
        public void TheFileIsValidAndEveryLevelHasExactlyOnePatternGranted()
        {
            var db = Db();
            var expect = new[] { "weapon.fire.laser1", "weapon.fire.laser2", "weapon.fire.laser2", "weapon.fire.spread", "weapon.fire.spread.wings", "weapon.fire.spread.wings" };
            for (int level = 0; level <= 5; level++)
            {
                var rt = Equipped(db, level);
                var granted = Patterns.Where(rt.Resolved.Has).ToList();
                Assert.Equal(new[] { expect[level] }, granted);                       // the higher level replaces the lower pattern
                Assert.Equal(level >= 2, rt.Resolved.Has("defense.orb"));
                Assert.Equal(level >= 5, rt.Resolved.Has("weapon.rocket"));
            }
        }

        [Fact]
        public void CooldownsMatchTheOriginalHardCodedValues()
        {
            var db = Db();
            var seconds = new Dictionary<string, float> { ["weapon.fire.laser1"] = 0.30f, ["weapon.fire.laser2"] = 0.20f, ["weapon.fire.spread"] = 0.15f, ["weapon.fire.spread.wings"] = 0.15f, ["weapon.rocket"] = 2.0f };
            foreach (var kv in seconds)
            {
                int level = kv.Key switch { "weapon.fire.laser1" => 0, "weapon.fire.laser2" => 1, "weapon.fire.spread" => 3, "weapon.fire.spread.wings" => 4, _ => 5 };
                var rt = Equipped(db, level); var cd = new CapabilityCooldowns(rt);
                Assert.True(cd.TryUse(kv.Key, 100.0), kv.Key);
                Assert.False(cd.TryUse(kv.Key, 100.0 + kv.Value - 0.01), kv.Key);
                Assert.True(cd.TryUse(kv.Key, 100.0 + kv.Value + 0.001), kv.Key);
            }
        }

        [Fact]
        public void TheRocketFiresOnItsOwnClockAlongsideTheLaser()
        {
            var rt = Equipped(Db(), 5); var cd = new CapabilityCooldowns(rt);
            Assert.True(cd.TryUse("weapon.fire.spread.wings", 10.0)); Assert.True(cd.TryUse("weapon.rocket", 10.0));
            Assert.True(cd.TryUse("weapon.fire.spread.wings", 10.2)); Assert.False(cd.TryUse("weapon.rocket", 10.2));
            Assert.True(cd.TryUse("weapon.rocket", 12.01));
        }

        [Fact]
        public void TheFireActionIsGatedOnTheFirePatternsOnly()
        {
            var db = Db(); var input = new InputManager<ShooterAction>();
            var gated = input.RequireFromHints(db);
            Assert.Equal(new[] { ShooterAction.Fire }, gated);
            Assert.Equal(Patterns.OrderBy(p => p, StringComparer.Ordinal), input.RequirementsOf(ShooterAction.Fire).OrderBy(p => p, StringComparer.Ordinal));
            Assert.True(input.IsAvailable(ShooterAction.MoveUp));
            var rt = Equipped(db, 0); input.Capabilities = new OsmosisCapabilityContext(rt);
            Assert.True(input.IsAvailable(ShooterAction.Fire));
            Assert.False(input.IsAvailable(ShooterAction.Fire) && !rt.Resolved.Has("weapon.fire.laser1"));
        }

        enum ShooterAction { MoveUp, MoveDown, Fire, Quit, CameraNext, LightingCycle }
    }
}
