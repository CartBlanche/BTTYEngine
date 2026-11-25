using System;
using System.IO;
using System.Linq;
using BTTYEngine;
using BTTYEngine.Osmosis;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace VoxelShooter
{
    /// <summary>
    /// The hero's weapons as Osmosis packages (Content/weapons.json). Each power-up level adds the packages it unlocks to the ship; Osmosis decides
    /// which fire pattern is granted (the highest-priority one wins its conflict group) and the package says how often it may fire. The game still owns
    /// what each pattern spawns (Hero.cs); how fast, and what unlocks when, is data. The Fire action is gated on the packages' "fire" hint, so there is
    /// no separate "may I fire" test in the input code.
    /// </summary>
    public sealed class HeroWeapons
    {
        /// <summary>Fire patterns from strongest to weakest; the first one currently granted is the one the ship shoots.</summary>
        public static readonly string[] FirePatterns = { "weapon.fire.spread.wings", "weapon.fire.spread", "weapon.fire.laser2", "weapon.fire.laser1" };
        public const string Rocket = "weapon.rocket", Orb = "defense.orb";

        // Which package each power-up level unlocks (a level also keeps everything below it).
        static readonly (int level, string package)[] Unlocks =
        {
            (0, "ship.level0.laser"), (1, "ship.level1.twin"), (2, "ship.level2.orb"),
            (3, "ship.level3.spread"), (4, "ship.level4.wings"), (5, "ship.level5.rocket"),
        };

        OsmosisDb _db;
        OsmosisRuntime _runtime;
        SimClock _clock;
        CapabilityCooldowns _cooldowns;
        double _now;
        int _level = -1;

        public OsmosisDb Db => _db;
        public ICapabilityContext Capabilities { get; private set; }

        public void Load(Stream json, string name)
        {
            var loaded = OsmosisDb.Load((name, json));
            if (!loaded.Ok) throw new InvalidDataException("weapons.json is invalid:\n" + string.Join("\n", loaded.Diagnostics));
            _db = loaded.Value;
            _runtime = new OsmosisRuntime(_db);
            _clock = new SimClock(1);
            _clock.Add(_runtime);
            _cooldowns = new CapabilityCooldowns(_runtime);
            Capabilities = new OsmosisCapabilityContext(_runtime);
        }

        /// <summary>Gives the ship every package up to and including this power-up level (calling it again with the same level does nothing).</summary>
        public void Equip(int level)
        {
            foreach (var (lvl, package) in Unlocks)
                if (lvl <= level && lvl > _level) _runtime.AddSource(package, package, 0f, 0f, 0f);
            _level = Math.Max(_level, level);
        }

        /// <summary>Back to nothing equipped, with cooldowns cleared (a level restart).</summary>
        public void Reset()
        {
            foreach (var s in _runtime.Sources.ToList()) _runtime.RemoveSource(s.SourceId);
            _runtime.Reset(); _cooldowns.Reset(); _level = -1;
        }

        /// <summary>Advances Osmosis and the cooldown clock. The ship's packages travel with it, so they stay in range.</summary>
        public void Update(double elapsedSeconds, Vector3 shipPosition)
        {
            _runtime.CharacterPosition = shipPosition;
            foreach (var s in _runtime.Sources) { s.X = shipPosition.X; s.Y = shipPosition.Y; s.Z = shipPosition.Z; }
            _now += elapsedSeconds;
            _clock.Advance(elapsedSeconds);
        }

        public bool Has(string capabilityId) => _runtime.Resolved.Has(capabilityId);

        /// <summary>The fire pattern currently granted, or null while nothing is (the first moments after equipping).</summary>
        public string CurrentFire => FirePatterns.FirstOrDefault(Has);

        /// <summary>Uses the capability if it is granted and its package cooldown has passed.</summary>
        public bool TryUse(string capabilityId) => _cooldowns.TryUse(capabilityId, _now);

        /// <summary>Makes the game's actions need the capabilities the packages hint at (the Fire action needs a weapon.fire.* grant).</summary>
        public void BindInput(InputManager<VoxelAction> input)
        {
            input.Capabilities = Capabilities;
            input.RequireFromHints(_db);
        }
    }
}
