using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DOL.GS;
using DOL.GS.ServerProperties;
using NUnit.Framework;
using static DOL.UnitTests.DutyLeaseTestKit;
using Kind = DOL.GS.eDutyLeaseKind;

namespace DOL.UnitTests
{
    /// <summary>
    /// Open-field RvR tactics, work package 0 (docs/RVR-FIELD-1.2.md, principle 6): the one scope test. The tactics apply
    /// to an autonomous gamebot, solo or in a bot-only group, whose lease is none, a bot group session, or an RvR event
    /// while it is not at an objective, and to nobody else. The pure rule from plain values, then the same rule read
    /// from gamebots without a world (DutyLeaseTestKit).
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrTacticsScope : DutyLeaseFixture
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

        private bool _fieldTactics, _battlegroundTactics, _keepAttackTactics, _keepDefenseTactics, _playerGroupTactics;

        /// <summary>A default install: the master switch and the battleground profile on (#600 step 2, 105A).</summary>
        [SetUp]
        public void Fresh()
        {
            BotDutyLeases.Clear();
            (_fieldTactics, _battlegroundTactics) = (Properties.RVR_BOT_FIELD_TACTICS, Properties.RVR_BOT_BATTLEGROUND_TACTICS);
            Properties.RVR_BOT_FIELD_TACTICS = Properties.RVR_BOT_BATTLEGROUND_TACTICS = true;
_keepAttackTactics = Properties.RVR_BOT_KEEP_ATTACK_TACTICS;
            Properties.RVR_BOT_KEEP_ATTACK_TACTICS = true; // #600 step 3 (106A)
            _keepDefenseTactics = Properties.RVR_BOT_KEEP_DEFENSE_TACTICS;
            Properties.RVR_BOT_KEEP_DEFENSE_TACTICS = true; // #600 step 4 (106A)
            _playerGroupTactics = Properties.RVR_BOT_PLAYER_GROUP_TACTICS;
            Properties.RVR_BOT_PLAYER_GROUP_TACTICS = true; // #600 step 5 (107A)
        }

        [TearDown]
        public void Forget()
        {
            BotDutyLeases.Clear();
            (Properties.RVR_BOT_FIELD_TACTICS, Properties.RVR_BOT_BATTLEGROUND_TACTICS) = (_fieldTactics, _battlegroundTactics);
Properties.RVR_BOT_KEEP_ATTACK_TACTICS = _keepAttackTactics;
            Properties.RVR_BOT_KEEP_DEFENSE_TACTICS = _keepDefenseTactics;
            Properties.RVR_BOT_PLAYER_GROUP_TACTICS = _playerGroupTactics;
        }

        // ---- the pure rule ---------------------------------------------------------------------------------------------

        [TestCase(Kind.None, true, true)]
        [TestCase(Kind.BotGroupSession, true, true)]
        [TestCase(Kind.RvrEvent, true, true)]
        [TestCase(Kind.RealmRaid, false, false)]
        [TestCase(Kind.BattlegroundWave, false, true)] // #600 step 2: the battleground profile, on by default (105A)
        [TestCase(Kind.BotLedGroupWithPlayer, false, true)] // #600 step 5: the player's-group profile, on by default (107A)
        [TestCase(Kind.PlayerGroup, false, true)]
        public void Every_lease_kind_is_in_or_out(Kind duty, bool field, bool allowed)
        {
            Assert.That(RvrTacticsScope.Allows(duty), Is.EqualTo(allowed));
            Assert.That(RvrTacticsScope.Allows(RvrScopeFacts.FreeGamebot with { Duty = duty }), Is.EqualTo(allowed));
            Assert.That(RvrTacticsScope.AllowsField(RvrScopeFacts.FreeGamebot with { Duty = duty }), Is.EqualTo(field));
        }

        [Test]
        public void Every_lease_kind_there_is_has_a_case_above()
        {
            var covered = new HashSet<Kind>
            {
                Kind.None, Kind.BotGroupSession, Kind.RvrEvent, Kind.RealmRaid, Kind.BattlegroundWave,
                Kind.BotLedGroupWithPlayer, Kind.PlayerGroup,
            };
            Assert.That(Enum.GetValues<Kind>(), Is.SubsetOf(covered), "a new lease kind needs a decision in RvrTacticsScope");
        }

        [Test]
        public void The_lease_part_mirrors_who_may_answer_a_spotters_call()
        {
            foreach (Kind duty in Enum.GetValues<Kind>())
                Assert.That(RvrTacticsScope.AllowsField(RvrScopeFacts.FreeGamebot with { Duty = duty }),
                    Is.EqualTo(AutonomousRvrPerception.MayAnswerCall(duty)), duty.ToString());
        }

        [Test]
        public void An_rvr_marcher_is_in_until_it_is_at_its_objective()
        {
            Assert.That(RvrTacticsScope.Allows(Kind.RvrEvent), Is.True, "marching");
            Assert.That(RvrTacticsScope.Allows(Kind.RvrEvent, atObjective: true), Is.True, "#600 step 3: a siege fighter at its keep (106A)");
            Assert.That(RvrTacticsScope.AllowsField(RvrScopeFacts.FreeGamebot with { Duty = Kind.RvrEvent, AtObjective = true }), Is.False,
                "never the open field's own readers");
            Assert.That(RvrTacticsScope.Refusal(RvrScopeFacts.FreeGamebot with { Duty = Kind.RvrEvent, AtObjective = true }),
                Is.EqualTo(RvrScopeRefusal.AtObjective));
            Assert.That(RvrTacticsScope.Allows(Kind.None, atObjective: true), Is.True, "at an objective without a lease too: keep attack");
        }

        [Test]
        public void Each_fenced_off_duty_is_refused_with_its_reason() => Assert.Multiple(() =>
        {
            RvrScopeFacts free = RvrScopeFacts.FreeGamebot;
            Assert.That(RvrTacticsScope.Refusal(free), Is.EqualTo(RvrScopeRefusal.None));
            Assert.That(RvrTacticsScope.Refusal(default), Is.EqualTo(RvrScopeRefusal.NotAGamebot), "nothing known about it");
            Assert.That(RvrTacticsScope.Refusal(free with { AutonomousGamebot = false }), Is.EqualTo(RvrScopeRefusal.NotAGamebot));
            Assert.That(RvrTacticsScope.Refusal(free with { Companion = true }), Is.EqualTo(RvrScopeRefusal.NotAGamebot));
            Assert.That(RvrTacticsScope.Refusal(free with { PlayerLedGroup = true }), Is.EqualTo(RvrScopeRefusal.PlayerGroup));
            Assert.That(RvrTacticsScope.Refusal(free with { PlayerInGroup = true }), Is.EqualTo(RvrScopeRefusal.PlayerGroup));
            Assert.That(RvrTacticsScope.Refusal(free with { Duty = Kind.PlayerGroup }), Is.EqualTo(RvrScopeRefusal.PlayerGroup));
            Assert.That(RvrTacticsScope.Refusal(free with { Duty = Kind.BotLedGroupWithPlayer }), Is.EqualTo(RvrScopeRefusal.PlayerGroup));
            Assert.That(RvrTacticsScope.Refusal(free with { Duty = Kind.RealmRaid }), Is.EqualTo(RvrScopeRefusal.RealmRaid));
            Assert.That(RvrTacticsScope.Refusal(free with { OnRealmRaid = true }), Is.EqualTo(RvrScopeRefusal.RealmRaid),
                "the group is a raid party, whatever the lease says");
            Assert.That(RvrTacticsScope.Refusal(free with { Duty = Kind.BotGroupSession, OnRealmRaid = true }),
                Is.EqualTo(RvrScopeRefusal.RealmRaid));
            Assert.That(RvrTacticsScope.Refusal(free with { Duty = Kind.BattlegroundWave }), Is.EqualTo(RvrScopeRefusal.BattlegroundAssault));
            Assert.That(RvrTacticsScope.Refusal(free with { BattlegroundAssault = true }), Is.EqualTo(RvrScopeRefusal.BattlegroundAssault),
                "gathering for the wave, before any lease");
            Assert.That(RvrTacticsScope.Refusal(free with { AtObjective = true }), Is.EqualTo(RvrScopeRefusal.AtObjective));
            Assert.That(RvrTacticsScope.Refusal(free with { SiegeOperator = true }), Is.EqualTo(RvrScopeRefusal.SiegeOperator));
            Assert.That(RvrTacticsScope.Refusal(free with { RelicCarrier = true }), Is.EqualTo(RvrScopeRefusal.RelicCarrier));
            Assert.That(RvrTacticsScope.Refusal(free with { Duty = (Kind)200 }), Is.EqualTo(RvrScopeRefusal.OtherDuty),
                "a lease kind the rule does not know is out");
        });

        [Test]
        public void The_plain_overload_takes_every_fact() => Assert.Multiple(() =>
        {
            Assert.That(RvrTacticsScope.Allows(Kind.None), Is.True);
            Assert.That(RvrTacticsScope.Allows(Kind.None, autonomousGamebot: false), Is.False);
            Assert.That(RvrTacticsScope.Allows(Kind.None, companion: true), Is.False);
            Assert.That(RvrTacticsScope.Allows(Kind.None, playerLedGroup: true), Is.True, "#600 step 5: the player-group profile");
            Assert.That(RvrTacticsScope.Allows(Kind.BotGroupSession, playerInGroup: true), Is.True, "#600 step 5: a player in the group");
            Properties.RVR_BOT_PLAYER_GROUP_TACTICS = false;
            Assert.That(RvrTacticsScope.Allows(Kind.None, playerLedGroup: true), Is.False, "switched off: today's rules");
            Assert.That(RvrTacticsScope.Allows(Kind.BotGroupSession, playerInGroup: true), Is.False, "switched off: today's rules");
            Properties.RVR_BOT_PLAYER_GROUP_TACTICS = true;
            Assert.That(RvrTacticsScope.Allows(Kind.BotGroupSession, onRealmRaid: true), Is.False);
            Assert.That(RvrTacticsScope.Allows(Kind.None, battlegroundAssault: true), Is.True, "#600 step 2: the battleground profile");
            Assert.That(RvrTacticsScope.AllowsField(RvrScopeFacts.FreeGamebot with { BattlegroundAssault = true }), Is.False);
            Properties.RVR_BOT_BATTLEGROUND_TACTICS = false;
            Assert.That(RvrTacticsScope.Allows(Kind.None, battlegroundAssault: true), Is.False, "switched off: today's rules");
            Properties.RVR_BOT_BATTLEGROUND_TACTICS = true;
            Assert.That(RvrTacticsScope.Allows(Kind.RvrEvent, atObjective: true), Is.True, "#600 step 3: the keep-attack profile (106A)");
            Properties.RVR_BOT_KEEP_ATTACK_TACTICS = false;
            Assert.That(RvrTacticsScope.Allows(Kind.RvrEvent, atObjective: true), Is.False, "switched off: today's rules");
            Properties.RVR_BOT_KEEP_ATTACK_TACTICS = true;
            Assert.That(RvrTacticsScope.Allows(Kind.RvrEvent, siegeOperator: true), Is.False);
            Assert.That(RvrTacticsScope.Allows(Kind.RvrEvent, relicCarrier: true), Is.False);
        });

        // ---- #600 step 1: profiles --------------------------------------------------------------------------------------

        private static IEnumerable<RvrScopeFacts> EveryFactCombination()
        {
            Kind[] duties = Enum.GetValues<Kind>().Append((Kind)200).ToArray();
            for (int bits = 0; bits < 1 << 10; bits++)
                foreach (Kind duty in duties)
                    yield return new RvrScopeFacts
                    {
                        AutonomousGamebot = (bits & 1) != 0, Companion = (bits & 2) != 0, PlayerLedGroup = (bits & 4) != 0,
                        PlayerInGroup = (bits & 8) != 0, OnRealmRaid = (bits & 16) != 0, BattlegroundAssault = (bits & 32) != 0,
                        AtObjective = (bits & 64) != 0, SiegeOperator = (bits & 128) != 0, RelicCarrier = (bits & 256) != 0,
                        ObjectiveDefender = (bits & 512) != 0, Duty = duty,
                    };
        }

        /// <summary>
        /// #600 step 2: the field profile is exactly the scope before #600, and <see cref="RvrTacticsScope.AllowsField(in RvrScopeFacts)"/>
        /// is exactly it, so the open-field-only readers are unchanged. A default install also acts on the battleground
        /// profile and nothing else; with rvr_bot_battleground_tactics off, the scope before #600 again.
        /// </summary>
        [Test]
        public void The_field_profile_is_exactly_todays_scope_and_a_default_install_adds_all_built_profiles()
        {
            RvrTacticsSwitches current = RvrTacticsSwitches.Current;
            Assert.That(current.BattlegroundProfile, Is.True);
            Assert.That(current.PlayerGroupProfile, Is.True, "#600 step 5");
            foreach (RvrScopeFacts facts in EveryFactCombination())
            {
                RvrTacticsProfile profile = RvrTacticsScope.ProfileOf(facts);
                bool today = RvrTacticsScope.Refusal(facts) == RvrScopeRefusal.None;
                bool builtProfile = profile is RvrTacticsProfile.Battleground or RvrTacticsProfile.KeepAttack
                    or RvrTacticsProfile.KeepDefense or RvrTacticsProfile.PlayerGroup;
                Assert.That(profile == RvrTacticsProfile.Field, Is.EqualTo(today), facts.ToString());
                Assert.That(RvrTacticsScope.AllowsField(facts), Is.EqualTo(today), "the field readers are unchanged: " + facts);
                Assert.That(RvrTacticsScope.Allows(facts), Is.EqualTo(today || builtProfile), facts.ToString());
                Assert.That(RvrTacticsScope.Acts(profile, current), Is.EqualTo(today || builtProfile), facts.ToString());
                Assert.That(RvrTacticsScope.Acts(profile, current with { BattlegroundProfile = false, KeepAttackProfile = false,
                    KeepDefenseProfile = false, PlayerGroupProfile = false }), Is.EqualTo(today),
                    "switched off: the scope before #600: " + facts);
            }
        }

        /// <summary>The refusal table as a profile table: today's answers unchanged, each refusal mapped to its profile.</summary>
        [Test]
        public void Each_refusal_has_its_profile() => Assert.Multiple(() =>
        {
            RvrScopeFacts free = RvrScopeFacts.FreeGamebot;
            void Expect(RvrScopeFacts facts, RvrTacticsProfile profile, string why = null) =>
                Assert.That(RvrTacticsScope.ProfileOf(facts), Is.EqualTo(profile), why ?? facts.ToString());

            Expect(free, RvrTacticsProfile.Field);
            Expect(free with { Duty = Kind.BotGroupSession }, RvrTacticsProfile.Field);
            Expect(free with { Duty = Kind.RvrEvent }, RvrTacticsProfile.Field, "marching");
            Expect(default, RvrTacticsProfile.Off, "nothing known about it");
            Expect(free with { AutonomousGamebot = false }, RvrTacticsProfile.Off);
            Expect(free with { Companion = true }, RvrTacticsProfile.Off, "companions keep their own engage (#664)");
            Expect(free with { Companion = true, PlayerLedGroup = true }, RvrTacticsProfile.Off, "a hired companion in the player's group");
            Expect(free with { PlayerLedGroup = true }, RvrTacticsProfile.PlayerGroup);
            Expect(free with { PlayerInGroup = true }, RvrTacticsProfile.PlayerGroup);
            Expect(free with { Duty = Kind.PlayerGroup }, RvrTacticsProfile.PlayerGroup);
            Expect(free with { Duty = Kind.BotLedGroupWithPlayer }, RvrTacticsProfile.PlayerGroup);
            Expect(free with { PlayerInGroup = true, BattlegroundAssault = true }, RvrTacticsProfile.PlayerGroup, "the player leads the call");
            Expect(free with { PlayerInGroup = true, AtObjective = true }, RvrTacticsProfile.PlayerGroup);
            Expect(free with { Duty = Kind.RealmRaid }, RvrTacticsProfile.Off, "the raid AI owns raids");
            Expect(free with { OnRealmRaid = true }, RvrTacticsProfile.Off);
            Expect(free with { OnRealmRaid = true, PlayerInGroup = true }, RvrTacticsProfile.Off, "a raid stays off with a player in it");
            Expect(free with { Duty = Kind.BattlegroundWave }, RvrTacticsProfile.Battleground);
            Expect(free with { BattlegroundAssault = true }, RvrTacticsProfile.Battleground, "gathering, before any lease");
            Expect(free with { AtObjective = true }, RvrTacticsProfile.KeepAttack);
            Expect(free with { Duty = Kind.RvrEvent, AtObjective = true }, RvrTacticsProfile.KeepAttack);
            Expect(free with { AtObjective = true, ObjectiveDefender = true }, RvrTacticsProfile.KeepDefense);
            Expect(free with { ObjectiveDefender = true }, RvrTacticsProfile.Field, "a defender still marching is in the field");
            Expect(free with { SiegeOperator = true }, RvrTacticsProfile.Off);
            Expect(free with { SiegeOperator = true, AtObjective = true }, RvrTacticsProfile.Off);
            Expect(free with { RelicCarrier = true }, RvrTacticsProfile.Off);
            Expect(free with { RelicCarrier = true, PlayerInGroup = true }, RvrTacticsProfile.Off);
            Expect(free with { Duty = (Kind)200 }, RvrTacticsProfile.Off, "a lease kind the rule does not know");
        });

        [Test]
        public void Each_profile_has_its_own_switch() => Assert.Multiple(() =>
        {
            RvrTacticsSwitches none = RvrTacticsSwitches.AllOff, on = RvrTacticsSwitches.AllOn;
            Assert.That(none.ProfileOn(RvrTacticsProfile.Field), Is.True, "the field's own switches act where they are read");
            Assert.That(on.ProfileOn(RvrTacticsProfile.Off), Is.False);
            Assert.That(on.ProfileOn(RvrTacticsProfile.Battleground), Is.True, "#600 step 2: built and on in a default install (105A)");
            Assert.That(RvrTacticsSwitches.Current.ProfileOn(RvrTacticsProfile.Battleground), Is.True, "rvr_bot_battleground_tactics");
            Assert.That(none.ProfileOn(RvrTacticsProfile.Battleground), Is.False);
            Assert.That(on.For(RvrTacticsProfile.Battleground), Is.EqualTo(on));
            Assert.That((on with { BattlegroundProfile = false }).For(RvrTacticsProfile.Battleground), Is.EqualTo(RvrTacticsSwitches.AllOff));
            Properties.RVR_BOT_BATTLEGROUND_TACTICS = false;
            Assert.That(RvrTacticsSwitches.Current.ProfileOn(RvrTacticsProfile.Battleground), Is.False, "the setting turns it off");
            Properties.RVR_BOT_BATTLEGROUND_TACTICS = true;
            Assert.That(on.ProfileOn(RvrTacticsProfile.KeepAttack), Is.True, "#600 step 3: built and on in a default install (106A)");
            Assert.That(RvrTacticsSwitches.Current.ProfileOn(RvrTacticsProfile.KeepAttack), Is.True, "rvr_bot_keep_attack_tactics");
            Properties.RVR_BOT_KEEP_ATTACK_TACTICS = false;
            Assert.That(RvrTacticsSwitches.Current.ProfileOn(RvrTacticsProfile.KeepAttack), Is.False, "the setting turns it off");
            Properties.RVR_BOT_KEEP_ATTACK_TACTICS = true;
            Assert.That(on.ProfileOn(RvrTacticsProfile.KeepDefense), Is.True, "#600 step 4: built and on in a default install (106A)");
            Assert.That(RvrTacticsSwitches.Current.ProfileOn(RvrTacticsProfile.KeepDefense), Is.True, "rvr_bot_keep_defense_tactics");
            Properties.RVR_BOT_KEEP_DEFENSE_TACTICS = false;
            Assert.That(RvrTacticsSwitches.Current.ProfileOn(RvrTacticsProfile.KeepDefense), Is.False, "the setting turns it off");
            Properties.RVR_BOT_KEEP_DEFENSE_TACTICS = true;
            // #600 step 5: PlayerGroup is built and on by default.
            Assert.That(on.ProfileOn(RvrTacticsProfile.PlayerGroup), Is.True, "PlayerGroup: built in step 5 (107A)");
            Assert.That(RvrTacticsSwitches.Current.ProfileOn(RvrTacticsProfile.PlayerGroup), Is.True, "rvr_bot_player_group_tactics");
            Properties.RVR_BOT_PLAYER_GROUP_TACTICS = false;
            Assert.That(RvrTacticsSwitches.Current.ProfileOn(RvrTacticsProfile.PlayerGroup), Is.False, "the setting turns it off");
            Properties.RVR_BOT_PLAYER_GROUP_TACTICS = true;
            Assert.That(on.For(RvrTacticsProfile.Field), Is.EqualTo(on));
            Assert.That((on with { BattlegroundProfile = true }).ProfileOn(RvrTacticsProfile.Battleground), Is.True);
            Assert.That((on with { KeepAttackProfile = false }).ProfileOn(RvrTacticsProfile.KeepAttack), Is.False);
            Assert.That((on with { KeepAttackProfile = true }).ProfileOn(RvrTacticsProfile.KeepAttack), Is.True);
            Assert.That((on with { KeepDefenseProfile = true }).ProfileOn(RvrTacticsProfile.KeepDefense), Is.True);
            Assert.That((on with { PlayerGroupProfile = true }).ProfileOn(RvrTacticsProfile.PlayerGroup), Is.True);
            Assert.That((on with { PlayerGroupProfile = true }).For(RvrTacticsProfile.PlayerGroup), Is.EqualTo(on with { PlayerGroupProfile = true }));
            Assert.That(RvrTacticsScope.Acts(RvrTacticsProfile.Battleground, on with { BattlegroundProfile = true }), Is.True,
                "Acts reads the profile's switch");
            Assert.That(RvrTacticsScope.Acts(RvrTacticsProfile.Battleground, on with { BattlegroundProfile = false }), Is.False);
            Assert.That(Enum.GetValues<RvrTacticsProfile>(), Has.Length.EqualTo(6), "a new profile needs a switch in ProfileOn");
        });

        private static string GameServerSource =>
            Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "GameServer"));

        /// <summary>
        /// Every reader of the scope's gate, by file. A new reader picks the profiles it serves before it is added. #600 step
        /// 2: the fight plan's gate (BotBrain.RvrTacticsProfileOf) reads ProfileOf and serves every profile that is on; no
        /// file reads Allows(bot) now. The open-field-only readers ask AllowsField.
        /// </summary>
        private static readonly Dictionary<string, int> AllowsReaders = new();

        /// <summary>#600 step 2: the readers that serve the open field only (a battleground wave has its own travel and formation).</summary>
        private static readonly Dictionary<string, int> FieldReaders = new()
        {
            // the stealth ambush's stalk: a wave's stealther keeps to its muster, rally or storm
            ["bots/BotRvrAmbush.cs"] = 1,
            // the roam split and the roster templates of a roaming party
            ["bots/autonomous/AutonomousBotGroupCoordinator.RvrTactics.cs"] = 2,
            // stealth travel (the three frontiers only)
            ["bots/autonomous/BotStealthTravel.cs"] = 1,
            // #603: who may be drawn into an ice-bomb eight (a free field bot)
            ["bots/autonomous/RvrRosterTemplates.cs"] = 1,
        };

        /// <summary>#600 step 2: the gate's ProfileOf readers: the fight plan's gate and the fight board's profile= log.</summary>
        private static readonly Dictionary<string, int> ProfileReaders = new()
        {
            ["bots/BotBrain.RvrTactics.cs"] = 1,
            // #600 step 4: the solo bail asks the profile (a lone defender at its own keep fights on; owner 2026-12-02).
            ["bots/BotBrain.Retreat.cs"] = 1,
            ["bots/autonomous/RvrFightBoards.cs"] = 1,
        };

        [Test]
        public void Every_reader_of_the_gate_reads_the_profile()
        {
            string root = GameServerSource;
            string scope = File.ReadAllText(Path.Combine(root, "bots/autonomous/RvrTacticsScope.cs"));
            Assert.That(scope, Does.Contain("public static bool Allows(in RvrScopeFacts facts) => Acts(ProfileOf(facts), RvrTacticsSwitches.Current);"));
            Assert.That(scope, Does.Contain("public static bool Allows(GameBot bot) => Acts(ProfileOf(bot), RvrTacticsSwitches.Current);"));
            Assert.That(scope, Does.Contain("public static bool AllowsField(GameBot bot) => ProfileOf(bot) == RvrTacticsProfile.Field;"));
            string brain = File.ReadAllText(Path.Combine(root, "bots/BotBrain.RvrTactics.cs"));
            Assert.That(System.Text.RegularExpressions.Regex.IsMatch(brain,
                    @"RvrTacticsProfile\s+profile\s*=\s*RvrTacticsScope\.ProfileOf\(bot\);\s*return\s+RvrTacticsScope\.Acts\(profile,\s*RvrTacticsSwitches\.Current\)"),
                Is.True, "the fight plan's gate acts on the profile only when its switch is on");

            var readers = new Dictionary<string, int>();
            var fieldReaders = new Dictionary<string, int>();
            var profileReaders = new Dictionary<string, int>();
            var refusalReaders = new List<string>();
            foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative == "bots/autonomous/RvrTacticsScope.cs")
                    continue;
                string text = File.ReadAllText(file);
                int count = System.Text.RegularExpressions.Regex.Matches(text, @"RvrTacticsScope\.Allows\(").Count;
                if (count > 0)
                    readers[relative] = count;
                int field = System.Text.RegularExpressions.Regex.Matches(text, @"(?<!cref="")RvrTacticsScope\.AllowsField\(").Count;
                if (field > 0)
                    fieldReaders[relative] = field;
                int profile = System.Text.RegularExpressions.Regex.Matches(text, @"(?<!cref="")RvrTacticsScope\.ProfileOf\(").Count;
                if (profile > 0)
                    profileReaders[relative] = profile;
                if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<!cref="")RvrTacticsScope\.Refusal\("))
                    refusalReaders.Add(relative);
            }
            Assert.That(refusalReaders, Is.Empty, "gate on the profile (Allows or ProfileOf), not on the refusal reason");
            Assert.That(readers, Is.EquivalentTo(AllowsReaders));
            Assert.That(fieldReaders, Is.EquivalentTo(FieldReaders), "a new open-field-only reader is listed here");
            Assert.That(profileReaders, Is.EquivalentTo(ProfileReaders), "a new profile reader is listed here");
        }

        // ---- read from gamebots ----------------------------------------------------------------------------------------

        private static Group GroupOf(params GameLiving[] members)
        {
            var group = new Group(members[0]);
            var list = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden)!.GetValue(group)!;
            foreach (GameLiving member in members)
            {
                list.Add(member);
                member.Group = group;
            }
            return group;
        }

        [Test]
        public void A_free_gamebot_an_rvr_marcher_and_a_bot_group_member_are_in()
        {
            Bot free = Gamebot(objective: "RvR");
            Assert.That(RvrTacticsScope.Allows(free), Is.True, "solo, no lease");
            Assert.That(RvrTacticsScope.ProfileOf(free), Is.EqualTo(RvrTacticsProfile.Field));
            Assert.That(RvrTacticsScope.FactsOf(free), Is.EqualTo(RvrScopeFacts.FreeGamebot));

            Bot marcher = Gamebot(objective: "RvR");
            BotDutyLeases.Claim(marcher, Kind.RvrEvent, "force-1", DutyLeaseReason.RvrForce);
            Assert.That(RvrTacticsScope.Allows(marcher), Is.True, "marching with an RvR force");

            Bot leader = Gamebot(objective: "RvR"), mate = Gamebot(objective: "RvR");
            Group party = GroupOf(leader, mate);
            BotDutyLeases.Claim(mate, Kind.BotGroupSession, "session-1", DutyLeaseReason.GroupSession, group: party);
            Assert.That(RvrTacticsScope.Allows(mate), Is.True, "a bot-only group session");
            Assert.That(RvrTacticsScope.FactsOf(mate).PlayerInGroup, Is.False);
        }

        [Test]
        public void A_raider_and_a_battleground_stormer_are_out()
        {
            Bot raider = Gamebot(objective: "RvR");
            BotDutyLeases.Claim(raider, Kind.RealmRaid, "df-raid", DutyLeaseReason.RaidReserved);
            Assert.That(RvrTacticsScope.Refusal(raider), Is.EqualTo(RvrScopeRefusal.RealmRaid));

            Bot stormer = Gamebot(level: 22, objective: "Battleground");
            stormer.Region = 252;
            BotDutyLeases.Claim(stormer, Kind.BattlegroundWave, "bg-rally", DutyLeaseReason.BattlegroundRally);
            Assert.That(RvrTacticsScope.Refusal(stormer), Is.EqualTo(RvrScopeRefusal.BattlegroundAssault));
            Assert.That(RvrTacticsScope.ProfileOf(stormer), Is.EqualTo(RvrTacticsProfile.Battleground));
            Assert.That(RvrTacticsScope.Allows(stormer), Is.True, "#600 step 2: the battleground profile is on (105A)");
            Assert.That(RvrTacticsScope.AllowsField(stormer), Is.False, "not the open field: no roam, ambush stalk or ice-bomb draw");
            Properties.RVR_BOT_BATTLEGROUND_TACTICS = false;
            Assert.That(RvrTacticsScope.Allows(stormer), Is.False, "rvr_bot_battleground_tactics off: today's rules");
            Properties.RVR_BOT_BATTLEGROUND_TACTICS = true;
            Assert.That(RvrTacticsScope.ProfileOf(raider), Is.EqualTo(RvrTacticsProfile.Off));

            Bot roamer = Gamebot(level: 22, objective: "Battleground");
            roamer.Region = 252;
            Assert.That(RvrTacticsScope.Allows(roamer), Is.True, "a battleground bot with no wave, rally or storm is a field fighter");
            Assert.That(RvrTacticsScope.AllowsField(roamer), Is.True);
        }

        [Test]
        public void A_companion_and_the_players_group_are_out()
        {
            Assert.That(RvrTacticsScope.Refusal(Companion()), Is.EqualTo(RvrScopeRefusal.NotAGamebot));
            Assert.That(RvrTacticsScope.Refusal((GameBot)null), Is.EqualTo(RvrScopeRefusal.NotAGamebot));

            Player player = RealPlayer();
            Bot invited = Gamebot(objective: "RvR");
            JoinPlayersGroup(invited, player);
            Assert.That(RvrTacticsScope.Refusal(invited), Is.EqualTo(RvrScopeRefusal.PlayerGroup), "the player leads");
            Assert.That(RvrTacticsScope.ProfileOf(invited), Is.EqualTo(RvrTacticsProfile.PlayerGroup));
            Assert.That(RvrTacticsScope.Allows(invited), Is.True, "#600 step 5: the player's-group profile is on (107A)");
            Assert.That(RvrTacticsScope.ProfileOf(Companion()), Is.EqualTo(RvrTacticsProfile.Off));

            // a bot-led group the player joined: the lease says so ...
            Bot host = Gamebot(objective: "RvR");
            BotDutyLeases.Claim(host, Kind.BotLedGroupWithPlayer, "host", DutyLeaseReason.HostingPlayer);
            Assert.That(RvrTacticsScope.Refusal(host), Is.EqualTo(RvrScopeRefusal.PlayerGroup));

            // ... and a player in the group is enough even when a member's lease is an RvR event's
            Bot marcher = Gamebot(objective: "RvR"), other = Gamebot(objective: "RvR");
            GroupOf(other, marcher, RealPlayer());
            BotDutyLeases.Claim(marcher, Kind.RvrEvent, "force-1", DutyLeaseReason.RvrForce);
            Assert.That(RvrTacticsScope.FactsOf(marcher).PlayerInGroup, Is.True);
            Assert.That(RvrTacticsScope.Refusal(marcher), Is.EqualTo(RvrScopeRefusal.PlayerGroup));
        }

        [Test]
        public void A_keep_defender_a_siege_fighter_a_siege_operator_and_a_relic_carrier_are_out()
        {
            Bot defender = Gamebot(objective: "RvR");
            defender.TempProperties.SetProperty("RvrWarbandIntent", (int)AutonomousRvrEventLayer.Intent.DefendEvent);
            Assert.That(RvrTacticsScope.Refusal(defender), Is.EqualTo(RvrScopeRefusal.AtObjective));
            Assert.That(RvrTacticsScope.ProfileOf(defender), Is.EqualTo(RvrTacticsProfile.KeepDefense));
            Assert.That(RvrTacticsScope.Allows(defender), Is.True, "#600 step 4: the keep-defence profile is on (106A)");
            Properties.RVR_BOT_KEEP_DEFENSE_TACTICS = false;
            Assert.That(RvrTacticsScope.Allows(defender), Is.False, "rvr_bot_keep_defense_tactics off: today's rules");
            Properties.RVR_BOT_KEEP_DEFENSE_TACTICS = true;

            Bot attacker = Gamebot(objective: "RvR");
            attacker.TempProperties.SetProperty("RvrWarbandIntent", (int)AutonomousRvrEventLayer.Intent.AssaultKeep);
            BotDutyLeases.Claim(attacker, Kind.RvrEvent, "force-2", DutyLeaseReason.SiegeParty);
            Assert.That(RvrTacticsScope.Refusal(attacker), Is.EqualTo(RvrScopeRefusal.AtObjective));
            Assert.That(RvrTacticsScope.ProfileOf(attacker), Is.EqualTo(RvrTacticsProfile.KeepAttack));

            Bot roamer = Gamebot(objective: "RvR");
            roamer.TempProperties.SetProperty("RvrWarbandIntent", (int)AutonomousRvrEventLayer.Intent.Roam);
            Assert.That(RvrTacticsScope.Allows(roamer), Is.True, "roaming and hunting are the open field");
            roamer.TempProperties.SetProperty("RvrWarbandIntent", (int)AutonomousRvrEventLayer.Intent.HuntEnemy);
            Assert.That(RvrTacticsScope.Allows(roamer), Is.True);

            Bot siegeOperator = Gamebot(objective: "RvR");
            siegeOperator.TempProperties.SetProperty("SiegeJobUntil", long.MaxValue / 2);
            Assert.That(RvrTacticsScope.Refusal(siegeOperator), Is.EqualTo(RvrScopeRefusal.SiegeOperator));
            Assert.That(RvrTacticsScope.ProfileOf(siegeOperator), Is.EqualTo(RvrTacticsProfile.Off));

            Bot carrier = Gamebot(objective: "RvR");
            carrier.TempProperties.SetProperty(GameRelic.PLAYER_CARRY_RELIC_WEAK,
                (GameRelic)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameRelic)));
            Assert.That(RvrTacticsScope.Refusal(carrier), Is.EqualTo(RvrScopeRefusal.RelicCarrier));
            Assert.That(RvrTacticsScope.ProfileOf(carrier), Is.EqualTo(RvrTacticsProfile.Off));
        }
    }
}
