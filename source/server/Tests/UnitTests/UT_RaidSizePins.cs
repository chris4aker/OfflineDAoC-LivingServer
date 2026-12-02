using System.Collections.Generic;
using System.Linq;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// Every raid's period size, pinned (#969, review of #971). This file is on the merge-ready guard list
    /// (.github/merge-ready-guard.json), so a new raid or a changed size, however its definition is written, has to change a
    /// guarded file and goes to the owner instead of through the merge queue. A size is changed only by the rule in
    /// docs/RAID-SIZES.md ("Raising a period size"; AGENTS.md, "Raid sizes"): update this list in the same pull request.
    /// source/tools/tests/test_merge_ready.py checks it against docs/encounters/epic-encounters.json without dotnet.
    /// </summary>
    [TestFixture]
    public class UT_RaidSizePins
    {
        public const int RaidCount = 38;

        public static readonly IReadOnlyDictionary<string, int> Pinned = new Dictionary<string, int>
        {
            ["dungeon-albion-krondon"] = 72,
            ["dungeon-albion-avalon"] = 64,
            ["dungeon-albion-crystal"] = 120,
            ["dungeon-albion-corrupt"] = 48,
            ["dungeon-midgard-trollheim"] = 64,
            ["dungeon-midgard-iarnvidiur"] = 64,
            ["dungeon-midgard-dodens"] = 40,
            ["dungeon-hibernia-tursuil"] = 40,
            ["dungeon-hibernia-marfach"] = 64,
            ["dungeon-hibernia-fomor"] = 56,
            ["dragon-albion"] = 70,
            ["dragon-midgard"] = 70,
            ["dragon-hibernia"] = 70,
            ["epic-albion"] = 100,
            ["epic-midgard"] = 100,
            ["epic-hibernia"] = 100,
            ["summoners-albion"] = 64,
            ["summoners-midgard"] = 64,
            ["summoners-hibernia"] = 64,
            ["darkness-albion"] = 64,
            ["darkness-midgard"] = 64,
            ["darkness-hibernia"] = 64,
            ["openworld-albion-greenknight"] = 40,
            ["openworld-albion-coliath"] = 64,
            ["openworld-albion-emthoro"] = 40,
            ["openworld-midgard-glaciergiant"] = 48,
            ["openworld-midgard-wreth-jotun"] = 40,
            ["openworld-midgard-wreth-arachite"] = 40,
            ["openworld-midgard-wreth-spider"] = 40,
            ["openworld-midgard-wreth-crab"] = 40,
            ["openworld-midgard-wreth-scorpion"] = 40,
            ["openworld-midgard-revenant"] = 40,
            ["openworld-midgard-mortufoghus"] = 40,
            ["openworld-hibernia-evern"] = 40,
            ["openworld-hibernia-juggernaut"] = 40,
            ["openworld-hibernia-curengkur"] = 40,
            ["openworld-hibernia-marfoirwort"] = 40,
            ["openworld-hibernia-mollunero"] = 40,
        };

        [Test]
        public void EveryRaidAndItsPeriodSizeIsPinned()
        {
            var defs = AutonomousRealmRaid.Definitions;
            Assert.That(defs.Select(d => d.Id), Is.Unique, "one definition per raid id");
            Assert.That(defs.Length, Is.EqualTo(RaidCount), "a raid was added or removed: pin it here (guarded, the owner merges)");
            Assert.That(Pinned.Count, Is.EqualTo(RaidCount));
            Assert.Multiple(() =>
            {
                foreach (var d in defs)
                {
                    Assert.That(Pinned.ContainsKey(d.Id), Is.True, d.Id + " is not pinned");
                    if (Pinned.TryGetValue(d.Id, out int size))
                        Assert.That(d.SuggestedBots, Is.EqualTo(size), d.Id + ": its period size changed (docs/RAID-SIZES.md)");
                }
            });
        }
    }
}
