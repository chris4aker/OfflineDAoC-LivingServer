using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;
using P = DOL.GS.RaidHealerPower;
using R = DOL.GS.RaidHealerPower.Receiver;

namespace DOL.UnitTests
{
    /// <summary>
    /// #860 item 6 (owner decision 90A, 2026-12-01): the raid keeps its healers in power with its own classes. On rc.3 healer
    /// power fell below 20% within 90-180 s on Myrddraxis and 30-75 s on Legion. Pure rules of <see cref="RaidHealerPower"/>
    /// and the call sites that use them (pinned in the source text). Tests only.
    /// </summary>
    [TestFixture]
    public sealed class UT_RaidHealerPower860
    {
        // ---- the raid or epic fight ---------------------------------------------------------------------------------------

        [Test]
        public void OnlyARaidOrEpicFightCounts()
        {
            Assert.Multiple(() =>
            {
                Assert.That(P.RaidFight(true, true, false, false), Is.True, "a realm raid or warband");
                Assert.That(P.RaidFight(true, false, true, false), Is.True, "a player's companion raid");
                Assert.That(P.RaidFight(true, false, false, true), Is.True, "a boss with an epic tactic");
                Assert.That(P.RaidFight(true, false, false, false), Is.False, "an ordinary party fight");
                Assert.That(P.RaidFight(false, true, true, true), Is.False, "out of combat");
            });
        }

        // ---- 1. healer triage ----------------------------------------------------------------------------------------------

        [Test]
        public void TriageStartsUnder30AndEndsAt50()
        {
            Assert.Multiple(() =>
            {
                Assert.That(P.InTriage(true, false, 30), Is.False, "30% is not under 30%");
                Assert.That(P.InTriage(true, false, 29), Is.True, "under 30% it starts");
                Assert.That(P.InTriage(true, true, 30), Is.True, "in triage it stays at 30%");
                Assert.That(P.InTriage(true, true, 49), Is.True, "and at 49%");
                Assert.That(P.InTriage(true, true, 50), Is.False, "the recovery point: 50%");
                Assert.That(P.InTriage(true, false, 45), Is.False, "a healer falling from above does not start before 30%");
                Assert.That(P.InTriage(false, true, 10), Is.False, "never outside a raid or epic fight");
                Assert.That(P.TriageRecoverAtPercent, Is.GreaterThan(P.TriageEnterBelowPercent), "a gap, so it does not flicker");
            });
        }

        [Test]
        public void InTriageOnlyRaidersUnder50AreHealed()
        {
            Assert.Multiple(() =>
            {
                Assert.That(P.MayHeal(true, 49), Is.True);
                Assert.That(P.MayHeal(true, 50), Is.False);
                Assert.That(P.MayHeal(true, 79), Is.False);
                Assert.That(P.MayHeal(false, 79), Is.True, "outside triage, healing as before");
            });
        }

        [Test]
        public void AHealerWalkedThroughAFightEntersAndRecovers()
        {
            bool triage = false;
            int[] power = [80, 50, 31, 29, 20, 35, 49, 50, 40, 31, 29];
            bool[] expected = [false, false, false, true, true, true, true, false, false, false, true];
            for (int i = 0; i < power.Length; i++)
            {
                triage = P.InTriage(true, triage, power[i]);
                Assert.That(triage, Is.EqualTo(expected[i]), $"step {i}: {power[i]}%");
            }
        }

        [Test]
        public void InTriageTheMostHurtIsHealedUnlessTheGreenKnightsHoldLeavesItBe()
        {
            Assert.Multiple(() =>
            {
                Assert.That(P.TriagePatient(45, 30, false), Is.EqualTo(P.TriageChoice.Pick), "the pick is under 50%");
                Assert.That(P.TriagePatient(70, 40, false), Is.EqualTo(P.TriageChoice.MostHurt), "not idle while one is under 50%");
                Assert.That(P.TriagePatient(70, 40, true), Is.EqualTo(P.TriageChoice.None),
                    "#412: a raider a tree hits is left to 35%, also in triage");
                Assert.That(P.TriagePatient(70, 50, false), Is.EqualTo(P.TriageChoice.None), "nobody under 50%");
                Assert.That(P.TriagePatient(70, null, false), Is.EqualTo(P.TriageChoice.None), "no patient in reach");
            });
        }

        // ---- 2. songs ------------------------------------------------------------------------------------------------------

        [Test]
        public void InARaidFightThePerformerHoldsThePowerSongWhileAHealerIsShort()
        {
            eSpellType[] minstrel = [eSpellType.SpeedEnhancement, eSpellType.EnduranceRegenBuff, eSpellType.PowerRegenBuff];
            eSpellType[] skald = [eSpellType.SpeedEnhancement, eSpellType.EnduranceRegenBuff, eSpellType.HealthRegenBuff];
            Assert.Multiple(() =>
            {
                Assert.That(P.FightSong(true, true, minstrel), Is.EqualTo(eSpellType.PowerRegenBuff));
                Assert.That(P.FightSong(true, false, minstrel), Is.Null, "no healer short: it keeps its song");
                Assert.That(P.FightSong(false, true, minstrel), Is.Null, "no raid fight: unchanged");
                Assert.That(P.FightSong(true, true, skald), Is.Null, "no power chant in the era Battlesongs line");
                Assert.That(P.HealerShortForSong([(true, 89), (false, 10)]), Is.True);
                Assert.That(P.HealerShortForSong([(true, 90), (false, 10)]), Is.False, "a caster short of power is not a healer");
            });
        }

        // ---- 3. power transfer ---------------------------------------------------------------------------------------------

        [Test]
        public void TheGiftGoesToTheHealerLowestOnPower()
        {
            R[] raid =
            [
                new(1, false, true, true, 90, true),    // the giver, a Necromancer
                new(2, true, false, true, 55, true),    // a Cleric at 55%
                new(3, true, false, true, 25, true),    // a Cleric at 25%: lowest
                new(4, false, false, true, 5, true),    // a Wizard at 5%: not a healer
                new(5, false, true, true, 5, true),     // another Necromancer
                new(6, true, false, true, 10, false),   // a Druid out of reach
                new(7, true, false, false, 0, true),    // a dead Healer
                new(8, true, false, true, 60, true),    // a Shaman at 60%: not under 60%
            ];
            Assert.Multiple(() =>
            {
                Assert.That(P.PickReceiver(1, raid), Is.EqualTo(3));
                Assert.That(P.PickReceiver(1, raid.Where(r => r.Id != 3)), Is.EqualTo(2));
                Assert.That(P.PickReceiver(1, raid.Where(r => r.Id is 1 or 4 or 5 or 6 or 7 or 8)), Is.EqualTo(-1), "nobody to give to");
                Assert.That(P.PickReceiver(3, [new R(3, true, false, true, 10, true)]), Is.EqualTo(-1), "never itself");
            });
        }

        [Test]
        public void TheGiverKeeps30PercentOfItsPower()
        {
            // Arawn's Gift: the command costs 29 and hands over 102.
            Assert.Multiple(() =>
            {
                Assert.That(P.GiverCanAfford(431, 1000, 29, 102), Is.True, "431 - 131 = 300, 30% of 1000");
                Assert.That(P.GiverCanAfford(430, 1000, 29, 102), Is.False);
                Assert.That(P.GiverCanAfford(500, 0, 0, 0), Is.False, "no power at all");
            });
        }

        // ---- the call sites ------------------------------------------------------------------------------------------------

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        private static string Between(string text, string start, string end)
        {
            int from = text.IndexOf(start, StringComparison.Ordinal);
            Assert.That(from, Is.GreaterThanOrEqualTo(0), start);
            int to = text.IndexOf(end, from + start.Length, StringComparison.Ordinal);
            Assert.That(to, Is.GreaterThan(from), end);
            return text.Substring(from, to - from);
        }

        [Test]
        public void CheckHealsGatesItsPatientOnTriage()
        {
            string heals = Between(Source("source/server/GameServer/bots/BotBrain.cs"), "public bool CheckHeals()", "private long _nextRaidPoisonScan;");
            Assert.Multiple(() =>
            {
                Assert.That(heals, Does.Contain("bool powerTriage = UpdatePowerTriage(IsHealer && InRaidPowerFight(raidSupport, bossFight));"));
                Assert.That(heals, Does.Contain("RaidHealerPower.TriagePatient(spellTarget.HealthPercent, mostHurt?.IsAlive == true ? (int?)mostHurt.HealthPercent : null, mostHurt != null && EpicEncounterTactics.GreenKnightHoldsHeal(BotBody, mostHurt));"),
                    "the fallback keeps the Green Knight's hold (#412)");
                Assert.That(heals, Does.Contain("if (triageChoice == RaidHealerPower.TriageChoice.MostHurt) { spellTarget = mostHurt;"),
                    "the most-hurt fallback");
                Assert.That(heals, Does.Contain("if (mostHurt == null || member.HealthPercent < mostHurt.HealthPercent) mostHurt = member;"));
                Assert.That(heals, Does.Contain("numEmergency == 0 && !powerTriage && partyInFight"), "no heal over time on a tank in triage");
                // the gate sits after every patient override and before the cures and the casting
                Assert.That(heals.IndexOf("RaidHealerPower.TriagePatient", StringComparison.Ordinal),
                    Is.GreaterThan(heals.IndexOf("GreenKnightOtherPatient", StringComparison.Ordinal)));
                Assert.That(heals.IndexOf("RaidHealerPower.TriagePatient", StringComparison.Ordinal),
                    Is.LessThan(heals.IndexOf("TryRaidCurePoison(", StringComparison.Ordinal)));
            });
        }

        [Test]
        public void ThePerformerAndTheNecromancerUseTheRules()
        {
            string brain = Source("source/server/GameServer/bots/BotBrain.cs");
            string power = Source("source/server/GameServer/bots/BotBrain.RaidHealerPower.cs");
            Assert.Multiple(() =>
            {
                Assert.That(brain, Does.Contain("bool raidPowerSong = immediateCombat && !minstrelAtRange && RaidPowerSongDue(bot);"));
                Assert.That(brain, Does.Contain("if (immediateCombat && !minstrelAtRange && !raidPowerSong)"));
                Assert.That(brain, Does.Contain("eSpellType? wanted = raidPowerSong ? eSpellType.PowerRegenBuff :"));
                string spells = Between(brain, "public virtual bool CheckSpells(eCheckSpellType type)", "if (!casted && type == eCheckSpellType.Defensive)");
                Assert.That(spells.IndexOf("TryRaidPowerTransfer()", StringComparison.Ordinal),
                    Is.InRange(0, spells.IndexOf("TryIssueNecromancerServantCommand(type)", StringComparison.Ordinal)));
                Assert.That(power, Does.Contain("payload?.SpellType == eSpellType.PowerTransferPet"));
                Assert.That(power, Does.Contain("RaidHealerPower.PickReceiver("));
                Assert.That(power, Does.Contain("RaidHealerPower.GiverCanAfford("));
                Assert.That(power, Does.Contain("RaidHealerPower.FightSong("));
            });
        }

        // ---- the log row ---------------------------------------------------------------------------------------------------

        [Test]
        public void TheRowSumsAMinute()
        {
            var w = new RaidHealerPowerLog.Window { Start = 0 };
            Assert.That(w.Due(120_000), Is.False, "nothing to write");
            w.Transfers = 2; w.Power = 204; w.Givers.Add(1); w.Receivers.Add(2); w.Songs = 1; w.TriageStarts = 3; w.Held = 7;
            Assert.Multiple(() =>
            {
                Assert.That(w.Due(59_999), Is.False);
                Assert.That(w.Due(60_000), Is.True);
                Assert.That(w.Line(249, 61_000), Is.EqualTo(
                    "RAID_HEALER_POWER region=249 transfers=2 power=204 givers=1 receivers=1 songs=1 triage=3 held=7 seconds=61 tankHeld=0"));
            });
        }
    }
}
