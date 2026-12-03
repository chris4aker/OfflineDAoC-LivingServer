using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;
using C = DOL.GS.eCharacterClass;

namespace DOL.UnitTests
{
    /// <summary>
    /// #603, owner's answers of 2026-12-01: 133A (the 10% ice-bomb roll is for Albion eights forming for a keep defence, a
    /// relic defence or a siege; open-field eights get a small 2% chance; each scope keeps its own owed count, 131A), 134A and
    /// 132B (PvE gamebots are called to a relic-keep defence or a keep defence outnumbered 2 to 1, at most a quarter of the
    /// realm's PvE bots, nearest first, within 8 minutes, never busy bots, back to their PvE task when it ends; the same call may
    /// fill an ice-bomb eight forming for such a defence), and the #926 review's follow-ups. Autonomous gamebots only.
    /// Pure rules, plus source pins where the wiring needs live gamebots. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_IceBombScopePvePull603
    {
        private const string Ice = RvrKeepFightWizards.IceRole;
        private const string Fire = "assist-dd";
        private static readonly HashSet<C> Curers = [C.Cleric, C.Minstrel, C.Friar];

        private static RvrRosterCandidate Bot(int index, C cls, string role = null) =>
            new(index, cls, 50, Curers.Contains(cls), role, cls == C.Wizard && role == Fire ? RvrKeepFightWizards.FireBuildId : null);

        private static List<RvrRosterCandidate> Pool(params (C Class, string Role)[] members) =>
            members.Select((m, i) => Bot(i, m.Class, m.Role)).ToList();

        private static string Source(string file)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            string relative = "source/server/GameServer/bots/autonomous/" + file;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        // ---- 133A: the roll's scope ------------------------------------------------------------------------------------

        [TestCase(RvrEightScope.KeepDefence, 0.10)]
        [TestCase(RvrEightScope.RelicDefence, 0.10)]
        [TestCase(RvrEightScope.Siege, 0.10)]
        [TestCase(RvrEightScope.OpenField, 0.02)]
        public void EachScopeRollsAtItsRate(RvrEightScope scope, double rate) => Assert.Multiple(() =>
        {
            Assert.That(RvrRosterTemplates.IceBombShareFor(scope), Is.EqualTo(rate));
            Assert.That(RvrRosterTemplates.RollsIceBomb(eRealm.Albion, scope, rate - 0.0001), Is.True, "just under the rate");
            Assert.That(RvrRosterTemplates.RollsIceBomb(eRealm.Albion, scope, rate), Is.False, "at the rate");
            Assert.That(RvrRosterTemplates.RollsIceBomb(eRealm.Midgard, scope, 0), Is.False, "Albion only");
            Assert.That(RvrRosterTemplates.RollsIceBomb(eRealm.Hibernia, scope, 0), Is.False, "Albion only");
        });

        [Test]
        public void TheOpenFieldChanceIsOneNamedTwoPercent()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrRosterTemplates.IceBombOpenFieldShare, Is.EqualTo(0.02), "133A: a small 2% open-field chance");
                Assert.That(RvrRosterTemplates.IceBombShare, Is.EqualTo(0.10), "95A: 10% for keep, relic and siege eights");
                Assert.That(RvrRosterTemplates.IceBombShareFor(RvrEightScope.OpenField), Is.EqualTo(RvrRosterTemplates.IceBombOpenFieldShare));
            });
            // Seeded: the rolls land near each rate.
            var random = new Random(133);
            const int rolls = 50_000;
            int open = 0, keep = 0;
            for (int i = 0; i < rolls; i++)
            {
                double roll = random.NextDouble();
                if (RvrRosterTemplates.RollsIceBomb(eRealm.Albion, RvrEightScope.OpenField, roll)) open++;
                if (RvrRosterTemplates.RollsIceBomb(eRealm.Albion, RvrEightScope.KeepDefence, roll)) keep++;
            }
            Assert.Multiple(() =>
            {
                Assert.That(open / (double)rolls, Is.InRange(0.017, 0.023), "about 1 open-field eight in 50");
                Assert.That(keep / (double)rolls, Is.InRange(0.095, 0.105), "about 1 keep-event eight in 10");
            });
        }

        [Test]
        public void KeepRelicAndSiegeShareOneOwedCountAndTheOpenFieldHasItsOwn() => Assert.Multiple(() =>
        {
            Assert.That(RvrRosterTemplates.IsKeepEventScope(RvrEightScope.KeepDefence), Is.True);
            Assert.That(RvrRosterTemplates.IsKeepEventScope(RvrEightScope.RelicDefence), Is.True);
            Assert.That(RvrRosterTemplates.IsKeepEventScope(RvrEightScope.Siege), Is.True);
            Assert.That(RvrRosterTemplates.IsKeepEventScope(RvrEightScope.OpenField), Is.False);
        });

        /// <summary>
        /// 131A per scope: hits owed by keep-event eights that couldn't form are not paid by open-field eights, nor the other
        /// way, and each count stays at or under 3. Mirrors the coordinator's settlement (pinned below).
        /// </summary>
        [Test]
        public void EachScopesOwedCountIsSeparateAndCapped()
        {
            var owed = new Dictionary<bool, int>();
            bool Tries(RvrEightScope scope, bool hit) =>
                RvrRosterTemplates.TriesIceBomb(eRealm.Albion, owed.GetValueOrDefault(RvrRosterTemplates.IsKeepEventScope(scope)), hit ? 0 : 1);
            void Settle(RvrEightScope scope, bool hit, bool formed)
            {
                bool key = RvrRosterTemplates.IsKeepEventScope(scope);
                owed[key] = RvrRosterTemplates.IceBombOwedAfter(eRealm.Albion, owed.GetValueOrDefault(key), hit, formed);
            }
            // Five keep-defence hits that can't form (no Ice Wizards free): owed 3 there, capped.
            for (int i = 0; i < 5; i++)
                Settle(RvrEightScope.KeepDefence, hit: true, formed: false);
            Assert.Multiple(() =>
            {
                Assert.That(owed[true], Is.EqualTo(RvrRosterTemplates.IceBombOwedCap), "capped at 3");
                Assert.That(owed.GetValueOrDefault(false), Is.Zero, "nothing owed in the open field");
                Assert.That(Tries(RvrEightScope.OpenField, hit: false), Is.False, "an open-field eight doesn't pay a keep-event debt");
                Assert.That(Tries(RvrEightScope.Siege, hit: false), Is.True, "a siege eight does (the same keep-event count)");
            });
            Settle(RvrEightScope.OpenField, hit: true, formed: false);
            Settle(RvrEightScope.Siege, hit: false, formed: true);
            Assert.Multiple(() =>
            {
                Assert.That(owed[false], Is.EqualTo(1), "the open field owes its own");
                Assert.That(owed[true], Is.EqualTo(2), "the siege eight paid one keep-event roll");
                Assert.That(Tries(RvrEightScope.OpenField, hit: false), Is.True);
            });
            for (int i = 0; i < 5; i++)
                Settle(RvrEightScope.OpenField, hit: true, formed: false);
            Assert.That(owed[false], Is.EqualTo(RvrRosterTemplates.IceBombOwedCap), "capped at 3");
        }

        [Test]
        public void TheCoordinatorRollsAndOwesPerScope()
        {
            string tactics = Source("AutonomousBotGroupCoordinator.RvrTactics.cs");
            Assert.Multiple(() =>
            {
                Assert.That(tactics, Does.Contain("Dictionary<(eRealm Realm, bool KeepEvent), int> RvrIceBombOwed"), "one owed count per scope");
                Assert.That(tactics, Does.Contain("AutonomousRvrEventLayer.CallToArms(leader.Realm, now)"));
                Assert.That(tactics, Does.Contain("RvrRosterTemplates.RollsIceBomb(leader.Realm, call.Scope, Random.Shared.NextDouble())"));
                Assert.That(tactics, Does.Contain("int owedBefore = RvrIceBombOwed.GetValueOrDefault((leader.Realm, keepEvent));"));
                Assert.That(tactics, Does.Contain(
                    "bool triesIceBomb = RvrRosterTemplates.TriesIceBomb(leader.Realm, owedBefore, iceBombHit ? 0d : 1d);"));
                Assert.That(tactics, Does.Contain(
                    "RvrIceBombOwed[(leader.Realm, pending.KeepEvent)] = RvrRosterTemplates.IceBombOwedAfter(leader.Realm, " +
                    "RvrIceBombOwed.GetValueOrDefault((leader.Realm, pending.KeepEvent)), pending.Hit,"));
            });
        }

        [Test]
        public void TheCallToArmsNamesTheScope()
        {
            string defense = Source("AutonomousRvrEventLayer.Defense.cs");
            Assert.Multiple(() =>
            {
                Assert.That(defense, Does.Contain(
                    "return new(defence.RelicKeep ? RvrEightScope.RelicDefence : RvrEightScope.KeepDefence, defence.TargetId, defence.Target.Name, CallsPve(defence));"));
                Assert.That(defense, Does.Contain("return siege != null ? new(RvrEightScope.Siege, siege.TargetId, siege.Target.Name, false) : default;"));
                Assert.That(default(AutonomousRvrEventLayer.RealmCall).Scope, Is.EqualTo(RvrEightScope.OpenField), "no call: the open field");
                Assert.That(default(AutonomousRvrEventLayer.RealmCall).CallsPve, Is.False);
            });
        }

        // ---- 134A: the PvE call's triggers and limits -------------------------------------------------------------------

        [TestCase(true, 1, 100, true, TestName = "Every relic-keep attack calls PvE bots")]
        [TestCase(false, 20, 10, true, TestName = "Outnumbered exactly 2 to 1 calls them")]
        [TestCase(false, 30, 10, true, TestName = "Outnumbered 3 to 1 calls them")]
        [TestCase(false, 19, 10, false, TestName = "Under 2 to 1 does not")]
        [TestCase(false, 1, 0, true, TestName = "Attackers against no defenders call them")]
        [TestCase(false, 0, 0, false, TestName = "No attackers: no call")]
        [TestCase(false, 10, 10, false, TestName = "An even fight does not")]
        public void TheCallsTriggers(bool relicKeep, int attackers, int defenders, bool calls) =>
            Assert.That(RvrPvePull.Triggers(relicKeep, attackers, defenders), Is.EqualTo(calls));

        [Test]
        public void AtMostAQuarterOfTheRealmsPveBots() => Assert.Multiple(() =>
        {
            Assert.That(RvrPvePull.OutnumberedRatio, Is.EqualTo(2));
            Assert.That(RvrPvePull.RealmShareDivisor, Is.EqualTo(4));
            Assert.That(RvrPvePull.RealmCap(100), Is.EqualTo(25), "a quarter");
            Assert.That(RvrPvePull.RealmCap(7), Is.EqualTo(1), "rounded down");
            Assert.That(RvrPvePull.RealmCap(3), Is.Zero);
            Assert.That(RvrPvePull.Room(100, 0), Is.EqualTo(25), "none called yet");
            Assert.That(RvrPvePull.Room(80, 10), Is.EqualTo(12), "those called count toward the quarter of all 90");
            Assert.That(RvrPvePull.Room(75, 25), Is.Zero, "the quarter is out");
            Assert.That(RvrPvePull.Room(60, 40), Is.Zero, "never negative");
        });

        [Test]
        public void TheTravelBudgetIsThePveRecruitingBudget() => Assert.Multiple(() =>
        {
            Assert.That(RvrPvePull.MaximumTravelMinutes, Is.EqualTo(AutonomousBotGroupCoordinator.MaximumPveRecruitmentMinutes));
            Assert.That(RvrRosterTemplates.IceBombRealmTravelMinutes, Is.EqualTo(AutonomousBotGroupCoordinator.MaximumPveRecruitmentMinutes),
                "the #926 review: one budget, referred to");
            Assert.That(RvrPvePull.MaximumTravelMinutes, Is.EqualTo(8));
        });

        [Test]
        public void TheNearestAreCalledFirstUpToTheRoom() => Assert.Multiple(() =>
        {
            Assert.That(RvrPvePull.Nearest([5, 1, 3, 7], 2), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(RvrPvePull.Nearest([5, 1, 3], 10), Is.EqualTo(new[] { 1, 2, 0 }));
            Assert.That(RvrPvePull.Nearest([5, 1], 0), Is.Empty);
        });

        [Test]
        public void BusyBotsAreNeverCalled()
        {
            PvePullFacts free = PvePullFacts.FreeAtTaskBreak;
            PvePullRefusal Why(PvePullFacts facts) => RvrPvePull.Refusal(facts);
            Assert.Multiple(() =>
            {
                Assert.That(Why(free), Is.EqualTo(PvePullRefusal.None), "free at a task break");
                Assert.That(Why(free with { Moment = PveMoment.AwaitingParty, Objective = eAutonomousObjectiveKind.GroupPve }),
                    Is.EqualTo(PvePullRefusal.None), "waiting for a party: its task hasn't started");
                Assert.That(Why(free with { Moment = PveMoment.NoTask }), Is.EqualTo(PvePullRefusal.None), "between allocations");
                Assert.That(Why(free with { TravelMinutes = RvrPvePull.MaximumTravelMinutes }), Is.EqualTo(PvePullRefusal.None), "at the budget");

                Assert.That(Why(free with { Moment = PveMoment.MidTask }), Is.EqualTo(PvePullRefusal.MidTask), "mid-task: only at a natural break");
                Assert.That(Why(free with { Grouped = true }), Is.EqualTo(PvePullRefusal.Grouped), "a PvE party mid-pull (a camp, a dungeon)");
                Assert.That(Why(free with { OnRealmRaid = true }), Is.EqualTo(PvePullRefusal.RealmRaid), "on or reserved for a raid");
                Assert.That(Why(free with { Duty = eDutyLeaseKind.RealmRaid }), Is.EqualTo(PvePullRefusal.RealmRaid), "leased to a raid");
                Assert.That(Why(free with { Crafting = true }), Is.EqualTo(PvePullRefusal.Crafting), "crafting at a station, not done");
                Assert.That(Why(free with { PlayerInGroup = true }), Is.EqualTo(PvePullRefusal.PlayerGroup), "grouped with a player");
                Assert.That(Why(free with { Duty = eDutyLeaseKind.PlayerGroup }), Is.EqualTo(PvePullRefusal.PlayerGroup), "on a player's duty");
                Assert.That(Why(free with { InCombat = true }), Is.EqualTo(PvePullRefusal.InCombat), "in combat");
                Assert.That(Why(free with { Class = C.Sluaghbinder }), Is.EqualTo(PvePullRefusal.CustomClass), "bots never play class 63");
                Assert.That(Why(free with { Level = 49 }), Is.EqualTo(PvePullRefusal.WrongLevel), "the defence takes level 50");
                Assert.That(Why(free with { TravelMinutes = 8.01 }), Is.EqualTo(PvePullRefusal.TooFar), "past 8 minutes");
                Assert.That(Why(free with { TravelMinutes = double.NaN }), Is.EqualTo(PvePullRefusal.TooFar), "no way there");
                Assert.That(Why(free with { Companion = true }), Is.EqualTo(PvePullRefusal.NotAGamebot), "a companion");
                Assert.That(Why(free with { AutonomousGamebot = false }), Is.EqualTo(PvePullRefusal.NotAGamebot), "not a gamebot");
                Assert.That(Why(free with { SameRealm = false }), Is.EqualTo(PvePullRefusal.OtherRealm));
                Assert.That(Why(free with { InPlay = false }), Is.EqualTo(PvePullRefusal.NotInPlay));
                Assert.That(Why(free with { AlreadyPulled = true }), Is.EqualTo(PvePullRefusal.AlreadyPulled));
                Assert.That(Why(free with { Objective = eAutonomousObjectiveKind.RvR }), Is.EqualTo(PvePullRefusal.NotOnPve), "RvR bots answer the usual way");
                Assert.That(Why(free with { Objective = eAutonomousObjectiveKind.Battleground }), Is.EqualTo(PvePullRefusal.NotOnPve));
                Assert.That(Why(free with { Duty = eDutyLeaseKind.RvrEvent }), Is.EqualTo(PvePullRefusal.OtherDuty));
                Assert.That(Why(free with { SpecialRole = true }), Is.EqualTo(PvePullRefusal.SpecialRole), "a beggar or role-play character");
                Assert.That(Why(free with { LeavingSoon = true }), Is.EqualTo(PvePullRefusal.LeavingSoon));
            });
        }

        [Test]
        public void TheNaturalBreaksOfThePveTaskModel() => Assert.Multiple(() =>
        {
            Assert.That(RvrPvePull.MomentOf(eAutonomousObjectiveKind.SoloPve, "between-pve-services-I-1-2", betweenTasks: true, grouped: false),
                Is.EqualTo(PveMoment.TaskBreak));
            Assert.That(RvrPvePull.MomentOf(eAutonomousObjectiveKind.SoloPve, "", betweenTasks: false, grouped: false), Is.EqualTo(PveMoment.NoTask));
            Assert.That(RvrPvePull.MomentOf(eAutonomousObjectiveKind.GroupPve, "albion-50-1-GroupPve", betweenTasks: false, grouped: false),
                Is.EqualTo(PveMoment.AwaitingParty));
            Assert.That(RvrPvePull.MomentOf(eAutonomousObjectiveKind.GroupPve, "albion-50-1-GroupPve", betweenTasks: false, grouped: true),
                Is.EqualTo(PveMoment.MidTask), "a formed party works its task");
            Assert.That(RvrPvePull.MomentOf(eAutonomousObjectiveKind.SoloPve, "albion-50-1-SoloPve", betweenTasks: false, grouped: false),
                Is.EqualTo(PveMoment.MidTask), "a solo grind is mid-task");
        });

        [Test]
        public void TheDefencePulseCallsPveBotsAfterItsRvrBots()
        {
            string defense = Source("AutonomousRvrEventLayer.Defense.cs");
            int rvr = defense.IndexOf("foreach (var candidate in forces.OrderBy(", StringComparison.Ordinal);
            int pve = defense.IndexOf("CallPveDefenders(active, nearbyPve, pveRoom, pveTaken, pveCalled)", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(rvr, Is.GreaterThan(0));
                Assert.That(pve, Is.GreaterThan(rvr), "the PvE call fills only what the RvR recruits left");
                Assert.That(defense, Does.Contain("private static bool CallsPve(ActiveEvent active) => RecruitsDefenders(active) && " +
                    "RvrPvePull.Triggers(active.RelicKeep, AttackersOf(active), active.Defenders.Values.Sum());"));
                Assert.That(defense, Does.Contain("if (left <= 0 || !CallsPve(active)) break;"), "within the quarter, and only while called for");
                Assert.That(defense, Does.Contain("if (!TryJoin(active.Defenders, force, cap)) break;"), "within the defence's own defender cap");
                Assert.That(defense, Does.Contain("RvrPvePull.Room(AutonomousRvrPvePull.OnPve(roster, call.Realm), AutonomousRvrPvePull.CalledCount(call.Realm))"));
                Assert.That(defense, Does.Contain("AutonomousRvrPvePull.Candidates(roster, call.Realm, call.Region, call.X, call.Y)"));
                Assert.That(defense, Does.Contain("if (!AutonomousRvrPvePull.TryPull(bot, eventId, place, now))"));
                Assert.That(defense, Does.Contain("AutonomousRvrPvePull.Sweep(now);"), "the return of ungrouped bots");
                Assert.That(defense, Does.Contain("{detail} pveJoined={pveJoined}"), "RVR_REINFORCEMENTS pveJoined=");
                Assert.That(defense, Does.Contain("active.SeenAttackers = seen;"), "a player's attacking force counts");
            });
        }

        [Test]
        public void ThePveCandidatesAreNearestFirstAndPassTheRefusals()
        {
            string pull = Source("AutonomousRvrPvePull.cs");
            Assert.Multiple(() =>
            {
                Assert.That(pull, Does.Contain("if (RvrPvePull.MayPull(FactsOf(bot, realm, minutes))) found.Add((bot, minutes));"));
                Assert.That(pull, Does.Contain("return found.OrderBy(entry => entry.Minutes).ToList();"), "nearest first");
                Assert.That(pull, Does.Contain("Crafting = between && !DOL.GS.CraftingEconomy.BotServiceSeams.BreakActivitiesDone(bot),"));
                Assert.That(pull, Does.Contain("OnRealmRaid = AutonomousRealmRaid.IsReserved(bot) || group != null && AutonomousRealmRaid.GetView(group) != null,"));
                Assert.That(pull, Does.Contain("Companion = bot.IsTemporaryGroupHelper || bot.IsHiredCompanion,"), "companions are never called");
            });
        }

        // ---- 134A: the return ---------------------------------------------------------------------------------------------

        [Test]
        public void ACalledBotGoesBackToThePveTaskItLeft()
        {
            DateTime pulled = new(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);
            var record = new OfflineWorldBotRecord
            {
                ObjectiveKind = "GroupPve", ObjectiveAssignmentId = "albion-50-7-GroupPve", ObjectiveAssignedUtc = pulled.AddMinutes(-5).ToString("O"),
                ObjectiveExpiresUtc = pulled.AddMinutes(40).ToString("O"), ObjectivePhase = "Awaiting objective",
                ObjectiveProgress = "Awaiting a party", ObjectivePveMode = "Time", ObjectivePveKills = 3, ObjectivePveKillTarget = 0,
                CurrentCampId = "camp-1", TargetName = "wolf", TravelDestination = "Camelot Hills",
            };
            PveTaskSnapshot saved = PveTaskSnapshot.Capture(record);
            RvrPvePull.SwitchToDefence(record, RvrPvePull.AssignmentPrefix + "keep-1-42-1000", "Caer Benowyc", pulled);
            Assert.Multiple(() =>
            {
                Assert.That(record.ObjectiveKind, Is.EqualTo("RvR"), "the defence's task while away");
                Assert.That(record.ObjectiveAssignmentId, Does.StartWith(RvrPvePull.AssignmentPrefix));
                Assert.That(record.ObjectivePhase, Does.Contain("Caer Benowyc"));
                Assert.That(record.CurrentCampId, Is.Empty);
                Assert.That(DateTime.Parse(record.ObjectiveExpiresUtc, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime(),
                    Is.EqualTo(pulled.Add(AutonomousObjectiveAssignments.MaximumRvrTenure)), "a backstop expiry");
            });
            saved.RestoreInto(record, TimeSpan.FromMinutes(25));
            Assert.Multiple(() =>
            {
                Assert.That(record.ObjectiveKind, Is.EqualTo("GroupPve"));
                Assert.That(record.ObjectiveAssignmentId, Is.EqualTo("albion-50-7-GroupPve"), "the same task");
                Assert.That(record.CurrentCampId, Is.EqualTo("camp-1"));
                Assert.That(record.TargetName, Is.EqualTo("wolf"));
                Assert.That(record.TravelDestination, Is.EqualTo("Camelot Hills"));
                Assert.That(record.ObjectivePveKills, Is.EqualTo(3));
                Assert.That(record.ObjectivePhase, Is.EqualTo("Awaiting objective"));
                Assert.That(DateTime.Parse(record.ObjectiveExpiresUtc, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime(),
                    Is.EqualTo(pulled.AddMinutes(65)), "the deadline moves on by the 25 minutes away");
            });
        }

        [Test]
        public void ACallLostToARestartEndsAtOnce()
        {
            string call = RvrPvePull.AssignmentPrefix + "keep-1-42-1000";
            Assert.Multiple(() =>
            {
                Assert.That(RvrPvePull.IsOrphanedCall(call, held: false), Is.True, "nothing holds it: back to PvE now");
                Assert.That(RvrPvePull.IsOrphanedCall(call, held: true), Is.False, "a live call runs on");
                Assert.That(RvrPvePull.IsOrphanedCall("albion-50-7-RvR", held: false), Is.False, "an ordinary RvR tour keeps its tenure");
                Assert.That(RvrPvePull.IsOrphanedCall("", held: false), Is.False);
                Assert.That(RvrPvePull.IsOrphanedCall(null, held: false), Is.False);
            });
            // The allocation pass ends an orphaned call as an expired RvR task (BeginPveIntermission), whatever its tenure.
            string assignments = Source("AutonomousObjectiveAssignments.cs");
            int expired = assignments.IndexOf("GameBot[] expiredRvr = ", StringComparison.Ordinal);
            int end = assignments.IndexOf(".ToArray();", expired, StringComparison.Ordinal);
            Assert.That(assignments.Substring(expired, end - expired), Does.Contain(
                "(!HasActiveRvrTenure(bot.PersistentRecord, utcNow) || RvrPvePull.IsOrphanedCall(bot.PersistentRecord.ObjectiveAssignmentId, " +
                "AutonomousRvrPvePull.IsPulled(bot))))"));
        }

        [Test]
        public void ACalledBotLeavingItsPartyIsLabelledAsAReturn()
        {
            string tactics = Source("AutonomousBotGroupCoordinator.RvrTactics.cs");
            string ended = Source("AutonomousBotGroupCoordinator.GroupEnded.cs");
            Assert.Multiple(() =>
            {
                Assert.That(tactics, Does.Contain("session.LeavingCause = \"pve_return\";"));
                Assert.That(ended, Does.Contain("string cause = session.LeavingCause ?? (session.ProcessingAttendanceRemovals ? \"no_show\" : GroupEndedLog.LeftCause(bot));"));
            });
        }

        [Test]
        public void ShiftedLeavesAnEmptyOrUnreadableTimeAlone() => Assert.Multiple(() =>
        {
            Assert.That(RvrPvePull.Shifted("", TimeSpan.FromMinutes(5)), Is.Empty);
            Assert.That(RvrPvePull.Shifted("not a time", TimeSpan.FromMinutes(5)), Is.EqualTo("not a time"));
            string t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).ToString("O");
            Assert.That(RvrPvePull.Shifted(t, TimeSpan.Zero), Is.EqualTo(t));
        });

        [Test]
        public void TheReturnIsWiredWhereTheDefenceLetsGo()
        {
            string assignments = Source("AutonomousObjectiveAssignments.cs");
            string coordinator = Source("AutonomousBotGroupCoordinator.cs");
            string tactics = Source("AutonomousBotGroupCoordinator.RvrTactics.cs");
            string layer = Source("AutonomousRvrEventLayer.cs");
            string pull = Source("AutonomousRvrPvePull.cs");
            int begin = assignments.IndexOf("public static void BeginSoloAfterGroupTask(GameBot bot, string reason)", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(begin, Is.GreaterThan(0));
                Assert.That(assignments.IndexOf("if (AutonomousRvrPvePull.TryReturn(bot, reason)) return;", begin, StringComparison.Ordinal),
                    Is.LessThan(assignments.IndexOf("if (TryBeginBetweenTaskServices(bot))", begin, StringComparison.Ordinal)),
                    "a released defender goes back to its PvE task before any new one is drawn");
                Assert.That(assignments, Does.Contain("if (AutonomousRvrPvePull.TryReturn(bot, \"The defence call lapsed\")) return;"));
                Assert.That(coordinator, Does.Contain("members = RvrReturnCalledMembers(session, members);"), "a called bot leaves its RvR party");
                Assert.That(tactics, Does.Contain("GameBot[] due = members.Where(member => AutonomousRvrPvePull.ReturnDue(member, now)).ToArray();"));
                Assert.That(tactics, Does.Contain("AutonomousObjectiveAssignments.BeginSoloAfterGroupTask(member, \"The defence it was called to has ended\");"));
                Assert.That(pull, Does.Contain("!AutonomousRvrEventLayer.IsEventRunning(pull.EventId, now);"), "due back once the defence is over");
                Assert.That(pull, Does.Contain("pull.Saved.RestoreInto(record, DateTime.UtcNow - pull.PulledUtc);"));
                Assert.That(pull, Does.Contain("AutonomousObjectiveAssignments.ResumeGroupWait(bot);"));
                Assert.That(layer, Does.Contain("$\"pveCalled={AutonomousRvrPvePull.CalledTo(active.TargetId)} \" +"), "RVR_EVENT_ENDED pveCalled=");
            });
        }

        // ---- 132B: the ice-bomb eight filled from PvE ---------------------------------------------------------------------

        [Test]
        public void PveBotsFillOnlyTheSlotsTheRealmsRvrBotsCannot()
        {
            // The leader's pool and the realm's RvR bots hold the support and 1 Ice Wizard; PvE holds a Cleric and 3 Ice Wizards.
            var pool = Pool((C.Sorcerer, "cc-mezzer"), (C.Minstrel, null), (C.Paladin, null), (C.Mercenary, null));
            var rvr = Pool((C.Cleric, "healer"), (C.Wizard, Ice));
            var pve = Pool((C.Cleric, "healer"), (C.Wizard, Ice), (C.Wizard, Ice), (C.Wizard, Ice));
            RvrRosterCandidate leader = Bot(-1, C.Cleric, "healer");
            Assert.That(RvrRosterTemplates.BuildIceBombFromRealm(leader, pool, rvr, 7), Is.Null, "the realm's RvR bots fall short");
            RvrRoster roster = RvrRosterTemplates.BuildIceBombFromRealm(leader, pool, rvr.Concat(pve).ToList(), 7);
            Assert.That(roster, Is.Not.Null, "PvE fills the rest");
            int firstPve = pool.Count + rvr.Count;
            Assert.Multiple(() =>
            {
                Assert.That(roster.Picked.Count(i => i >= firstPve), Is.EqualTo(2), "only the 2 Ice Wizards the RvR bots lacked");
                Assert.That(roster.Picked, Does.Contain(pool.Count).And.Contain(pool.Count + 1), "both RvR bots first");
                Assert.That(roster.Picked, Does.Not.Contain(firstPve), "the PvE Cleric stays at its task: the RvR Cleric fills the slot");
            });
        }

        [Test]
        public void TheIceBombPveFillIsWiredAndCapped()
        {
            string tactics = Source("AutonomousBotGroupCoordinator.RvrTactics.cs");
            Assert.Multiple(() =>
            {
                Assert.That(tactics, Does.Contain(
                    "if (roster == null && call.CallsPve) (roster, realmWide, pveDrawn) = IceBombWithPve(leader, leaderCandidate, pool, candidates, realmWide, claimed, size, call, now);"),
                    "only when the RvR draw fell short, and only for a defence that calls PvE bots");
                Assert.That(tactics, Does.Contain("if (called.Length > room) return (null, realmWide, 0);"), "within the realm's quarter");
                Assert.That(tactics, Does.Contain("AutonomousRvrPvePull.TryPull(bot, call.EventId, call.Place, now)"), "called to that defence");
                Assert.That(tactics, Does.Contain("RvrRosterTemplates.IsIceBombClass((eCharacterClass)bot.CharacterClass.ID) && LevelsCompatible(leader.Level, bot.Level)"));
            });
        }

        // ---- the #926 review's follow-ups ---------------------------------------------------------------------------------

        [Test]
        public void TheLeaderMustFitASlotBeforeTheRealmScan()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrRosterTemplates.LeaderFitsIceBomb(Bot(-1, C.Cleric, "healer")), Is.True);
                Assert.That(RvrRosterTemplates.LeaderFitsIceBomb(Bot(-1, C.Sorcerer, "cc-mezzer")), Is.True);
                Assert.That(RvrRosterTemplates.LeaderFitsIceBomb(Bot(-1, C.Minstrel)), Is.True);
                Assert.That(RvrRosterTemplates.LeaderFitsIceBomb(Bot(-1, C.Paladin)), Is.True);
                Assert.That(RvrRosterTemplates.LeaderFitsIceBomb(Bot(-1, C.Wizard, Ice)), Is.True);
                Assert.That(RvrRosterTemplates.LeaderFitsIceBomb(Bot(-1, C.Wizard, Fire)), Is.False, "a Fire Wizard leader fits no slot");
                Assert.That(RvrRosterTemplates.LeaderFitsIceBomb(Bot(-1, C.Mercenary)), Is.False);
                Assert.That(RvrRosterTemplates.LeaderFitsIceBomb(Bot(-1, C.Infiltrator)), Is.False);
            });
            string tactics = Source("AutonomousBotGroupCoordinator.RvrTactics.cs");
            int fits = tactics.IndexOf("bool leaderFits = triesIceBomb && RvrRosterTemplates.LeaderFitsIceBomb(leaderCandidate);", StringComparison.Ordinal);
            int gate = tactics.IndexOf("if (triesIceBomb && leaderFits) {", StringComparison.Ordinal);
            int scan = tactics.IndexOf("GameBot[] realmWide = IceBombRealmCandidates(leader, pool, realmFree, claimed);", StringComparison.Ordinal);
            Assert.That(fits, Is.GreaterThan(0).And.LessThan(gate), "checked before the scan");
            Assert.That(gate, Is.GreaterThan(0).And.LessThan(scan), "the scan only for a leader who fits");
        }

        [Test]
        public void TheIndexJoinTheRollAndTheEightGuardArePinned()
        {
            string tactics = Source("AutonomousBotGroupCoordinator.RvrTactics.cs");
            Assert.Multiple(() =>
            {
                Assert.That(tactics, Does.Contain("return roster.Picked.Select(index => joined[index]).ToArray();"),
                    "realm-wide members are mapped through the joined list, never the pool");
                Assert.That(tactics, Does.Contain("joined = pool.Concat(realmWide).ToArray();"));
                Assert.That(tactics, Does.Contain("if (triesIceBomb && leaderFits)"), "the owed roll is tried");
                Assert.That(tactics, Does.Contain("if (pending != null && kind == RvrPartyKind.Eight) RvrIceBombOwed["),
                    "only a formed eight settles the owed rolls");
            });
        }

        [Test]
        public void ThePartyFormedRowShowsTheDraw()
        {
            string tactics = Source("AutonomousBotGroupCoordinator.RvrTactics.cs");
            Assert.Multiple(() =>
            {
                Assert.That(tactics, Does.Contain("$\" scope={pending.Scope} realmDrawn={pending.RealmDrawn} pveDrawn={pending.PveDrawn} \" + " +
                    "$\"owed={RvrIceBombOwed.GetValueOrDefault((leader.Realm, pending.KeepEvent))}\""));
                Assert.That(tactics, Does.Contain("realmDrawn = roster.Picked.Count(index => index >= pool.Length);"),
                    "members from outside the leader's region");
            });
        }
    }
}
