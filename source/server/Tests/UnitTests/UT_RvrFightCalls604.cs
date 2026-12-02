using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using DOL.GS;
using NUnit.Framework;
using static DOL.UnitTests.RvrFieldTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #604 steps 2-4: the RvR fight calls made from step 1's events. Which events each channel says (the player's group,
    /// a battlegroup lead's chat group), who says each, what the line is filled with (a count within #528's fuzz, the realm
    /// word, the check spot, the target's class, never a name), the fight budget, the field inc of step 3 from first-hand
    /// contacts, the battlegroup invite rules (owner 108A: one per battlegroup per 10 minutes) and the wiring. Pure rules
    /// and source pins; tests only, nothing here has been seen in game.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrFightCalls604 : DutyLeaseFixture
    {
        private const long T0 = 1_000_000;

        private static string Repo()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null);
            return dir;
        }

        private static string Code(params string[] parts) =>
            File.ReadAllText(Path.Combine(new[] { Repo(), "source", "server", "GameServer" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

        private static RvrFrontierPoi Spot(string label, float x, float y, RvrSpotKind kind = RvrSpotKind.Chokepoint, ushort region = 51) =>
            new() { Id = label, Label = label, Region = region, Position = new Vector3(x, y, 0), Kind = kind };

        // ---- which events each channel says --------------------------------------------------------------------------

        [Test]
        public void The_players_group_says_inc_target_kill_rez_and_its_own_cc_but_not_oom_or_stance()
        {
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Inc), false), Is.EqualTo("rvr_inc"));
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Assist), false), Is.EqualTo("rvr_assist"));
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Kill), false), Is.EqualTo("rvr_kill"));
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.NeedRez), false), Is.EqualTo("rvr_rez"));
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Controlled) { Control = RvrControlState.Mezzed | RvrControlState.Stunned }, false),
                Is.EqualTo("rvr_mezzed"), "a mez is the one a healer can cure: called first");
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Controlled) { Control = RvrControlState.Stunned }, false), Is.EqualTo("rvr_stunned"));
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Controlled) { Control = RvrControlState.Rooted }, false), Is.EqualTo("rvr_rooted"));
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Oom), false), Is.Null, "the PvE call's oom is the one oom");
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Freed), false), Is.Null);
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Regroup), false), Is.Null, "the player's group has no stance");
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Retreat), false), Is.Null);
        }

        [Test]
        public void A_battlegroup_lead_says_inc_target_regroup_and_retreat_only()
        {
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Inc), true), Is.EqualTo("bg_inc"));
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Assist), true), Is.EqualTo("bg_assist"));
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Regroup), true), Is.EqualTo("bg_regroup"));
            Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(RvrVoiceKind.Retreat), true), Is.EqualTo("bg_retreat"));
            foreach (RvrVoiceKind kind in new[] { RvrVoiceKind.Kill, RvrVoiceKind.NeedRez, RvrVoiceKind.Controlled, RvrVoiceKind.Oom, RvrVoiceKind.Freed })
                Assert.That(RvrFightCalls.Topic(new RvrVoiceEvent(kind), true), Is.Null, kind.ToString());
        }

        [Test]
        public void Every_topic_said_has_lines_in_the_corpus()
        {
            using JsonDocument corpus = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repo(), "source", "server", "GameServer", "bots",
                "autonomous", "data", "chat", "corpus.json")));
            var topics = corpus.RootElement.GetProperty("lines").EnumerateArray()
                .Where(line => line.GetProperty("kind").GetString() == "combat")
                .Select(line => line.GetProperty("topic").GetString()).ToHashSet();
            foreach (bool battlegroup in new[] { false, true })
                foreach (RvrVoiceKind kind in Enum.GetValues<RvrVoiceKind>())
                    foreach (RvrControlState control in new[] { RvrControlState.Mezzed, RvrControlState.Stunned, RvrControlState.Rooted })
                    {
                        string topic = RvrFightCalls.Topic(new RvrVoiceEvent(kind) { Control = control }, battlegroup);
                        if (topic != null)
                            Assert.That(topics, Does.Contain(topic));
                    }
        }

        // ---- who says it -----------------------------------------------------------------------------------------------

        [Test]
        public void An_inc_is_said_by_the_member_nearest_the_incoming_heads()
        {
            RvrCombatant far = Head(eRealm.Albion, eCharacterClass.Armsman, 0), near = Head(eRealm.Albion, eCharacterClass.Cleric, 2_000);
            RvrFightBoard board = Board(T0, [far, near], []);
            var inc = new RvrVoiceEvent(RvrVoiceKind.Inc) { Realm = eRealm.Midgard, Count = 3, At = new Vector3(3_000, 0, 0) };
            Assert.That(RvrFightCalls.Speaker(inc, board, _ => true), Is.SameAs(near));
            Assert.That(RvrFightCalls.Speaker(inc, board, c => c != near), Is.SameAs(far), "the next nearest that may speak");
            Assert.That(RvrFightCalls.Speaker(inc, board, _ => false), Is.Null, "no gamebot there: no call");
        }

        [Test]
        public void A_target_call_is_said_only_by_its_caller_and_cc_and_rez_only_by_the_member_it_happened_to()
        {
            RvrCombatant lead = Head(eRealm.Albion, eCharacterClass.Armsman), cleric = Head(eRealm.Albion, eCharacterClass.Cleric);
            RvrCombatant foe = Foe(eRealm.Hibernia, eCharacterClass.Druid);
            RvrFightBoard board = Board(T0, [lead, cleric], [foe]);
            var assist = new RvrVoiceEvent(RvrVoiceKind.Assist) { Subject = foe, Caller = lead };
            Assert.That(RvrFightCalls.Speaker(assist, board, _ => true), Is.SameAs(lead));
            Assert.That(RvrFightCalls.Speaker(assist, board, c => c != lead), Is.Null, "a player main assist: no bot calls his target");
            Assert.That(RvrFightCalls.Speaker(assist with { Caller = null }, board, _ => true), Is.Null);
            var mezzed = new RvrVoiceEvent(RvrVoiceKind.Controlled) { Subject = cleric, Control = RvrControlState.Mezzed };
            Assert.That(RvrFightCalls.Speaker(mezzed, board, _ => true), Is.SameAs(cleric));
            var rez = new RvrVoiceEvent(RvrVoiceKind.NeedRez) { Subject = cleric };
            Assert.That(RvrFightCalls.Speaker(rez, board, _ => true), Is.SameAs(cleric));
        }

        [Test]
        public void A_kill_is_said_by_a_member_in_the_fight()
        {
            RvrCombatant idle = Head(eRealm.Albion, eCharacterClass.Cleric, 400);
            RvrCombatant fighting = Head(eRealm.Albion, eCharacterClass.Armsman, -500) with { Fighting = true };
            RvrCombatant dead = Foe(eRealm.Midgard, eCharacterClass.Healer, 450);
            RvrFightBoard board = Board(T0, [idle, fighting], []);
            Assert.That(RvrFightCalls.Speaker(new RvrVoiceEvent(RvrVoiceKind.Kill) { Subject = dead }, board, _ => true), Is.SameAs(fighting));
            Assert.That(RvrFightCalls.Speaker(new RvrVoiceEvent(RvrVoiceKind.Kill) { Subject = dead }, board, c => c != fighting), Is.SameAs(idle),
                "nobody else fought: the nearest who may speak");
        }

        // ---- what the line says ----------------------------------------------------------------------------------------

        [Test]
        public void An_inc_says_a_count_within_the_fuzz_the_realm_word_and_the_spot()
        {
            var inc = new RvrVoiceEvent(RvrVoiceKind.Inc)
            {
                Realm = eRealm.Midgard, Count = 10, Place = Spot("MMG, Hadrian's Wall", 0, 0),
            };
            foreach (double roll in new[] { 0.0, 0.25, 0.5, 0.75, 0.999 })
            {
                (Dictionary<string, string> slots, int said) = RvrFightCalls.Slots(inc, roll);
                Assert.That(said, Is.InRange(7, 13), "give or take 30%");
                Assert.That(slots["count"], Is.EqualTo(said.ToString()));
                Assert.That(slots["enemy"], Is.EqualTo("mids"));
                Assert.That(slots["spot"], Is.EqualTo("mmg"));
            }
            (Dictionary<string, string> one, int count) = RvrFightCalls.Slots(inc with { Count = 1, Place = null }, 0.5);
            Assert.That(count, Is.EqualTo(1));
            Assert.That(one["enemy"], Is.EqualTo("mid"), "one head: \"1 mid\"");
            Assert.That(one["spot"], Is.Null, "no check spot near: a line naming one is not picked");
        }

        [Test]
        public void A_target_call_names_the_class_never_the_name()
        {
            RvrCombatant foe = Foe(eRealm.Hibernia, eCharacterClass.Druid);
            (Dictionary<string, string> slots, _) = RvrFightCalls.Slots(new RvrVoiceEvent(RvrVoiceKind.Assist) { Subject = foe }, 0.5);
            Assert.That(slots["target"], Is.EqualTo("druid"));
            Assert.That(RvrFightCalls.ClassWord(eCharacterClass.Unknown), Is.Null);
            Assert.That(Code("bots", "autonomous", "RvrFightCalls.cs"), Does.Not.Contain("Subject.Living.Name").And.Not.Contain("Subject?.Living?.Name"));
        }

        [Test]
        public void A_spot_is_named_by_its_short_name_and_monsters_and_doors_are_no_place()
        {
            Assert.That(RvrFightVoice.PlaceWord(Spot("MMG, Hadrian's Wall", 0, 0)), Is.EqualTo("mmg"));
            Assert.That(RvrFightVoice.PlaceWord(Spot("Bledmeer road", 0, 0)), Is.EqualTo("bledmeer road"));
            Assert.That(RvrFightVoice.PlaceWord(Spot("Green Knight", 0, 0, RvrSpotKind.Named)), Is.Null);
            Assert.That(RvrFightVoice.PlaceWord(Spot("Hall of the Corrupt door", 0, 0, RvrSpotKind.DungeonDoor)), Is.Null);
            Assert.That(RvrFightVoice.PlaceWord(null), Is.Null);
        }

        // ---- the budget ------------------------------------------------------------------------------------------------

        [Test]
        public void The_budget_keeps_a_gap_a_cap_a_minute_and_one_inc_per_realm()
        {
            var budget = new RvrFightCalls.Budget();
            var kill = new RvrVoiceEvent(RvrVoiceKind.Kill);
            Assert.That(RvrFightCalls.Allows(budget, kill, T0), Is.True);
            RvrFightCalls.Book(budget, kill, T0);
            Assert.That(RvrFightCalls.Allows(budget, kill, T0 + RvrFightCalls.GapMilliseconds - 1), Is.False, "the gap");
            Assert.That(RvrFightCalls.Allows(budget, kill, T0 + RvrFightCalls.GapMilliseconds), Is.True);

            var mids = new RvrVoiceEvent(RvrVoiceKind.Inc) { Realm = eRealm.Midgard };
            long t = T0 + 10_000;
            RvrFightCalls.Book(budget, mids, t);
            Assert.That(RvrFightCalls.Allows(budget, mids, t + 5_000), Is.False, "one inc of a realm in 20 s");
            Assert.That(RvrFightCalls.Allows(budget, mids with { Realm = eRealm.Hibernia }, t + 5_000), Is.True, "another realm is its own inc");
            Assert.That(RvrFightCalls.Allows(budget, mids, t + RvrFightCalls.IncRepeatMilliseconds), Is.True);

            var full = new RvrFightCalls.Budget();
            for (int i = 0; i < RvrFightCalls.BudgetPerMinute; i++)
                RvrFightCalls.Book(full, kill, T0 + i * RvrFightCalls.GapMilliseconds);
            long next = T0 + RvrFightCalls.BudgetPerMinute * RvrFightCalls.GapMilliseconds;
            Assert.That(RvrFightCalls.Allows(full, kill, next), Is.False, "the minute's budget is spent");
            Assert.That(RvrFightCalls.Allows(full, kill, T0 + RvrFightCalls.BudgetWindowMilliseconds), Is.True, "the oldest left the window");
            Assert.That(RvrFightCalls.BotMaySpeak(T0 + RvrFightCalls.BotGapMilliseconds - 1, T0), Is.False);
            Assert.That(RvrFightCalls.BotMaySpeak(T0 + RvrFightCalls.BotGapMilliseconds, T0), Is.True);
        }

        [Test]
        public void The_pve_pull_and_add_calls_are_quiet_while_realm_enemies_are_in_view()
        {
            Assert.That(AutonomousBotCombatCalls.PveCallFits("pull", true), Is.False);
            Assert.That(AutonomousBotCombatCalls.PveCallFits("add", true), Is.False);
            Assert.That(AutonomousBotCombatCalls.PveCallFits("pull", false), Is.True);
            Assert.That(AutonomousBotCombatCalls.PveCallFits("wipe", true), Is.True);
            Assert.That(AutonomousBotCombatCalls.PveCallFits(null, false), Is.False);
        }

        // ---- step 3: the field inc -------------------------------------------------------------------------------------

        private static RvrContact Contact(long target, eRealm realm, int x, int y, long seen, RvrContactSource source = RvrContactSource.Noticed,
            long party = 0, RvrPerceivedKind kind = RvrPerceivedKind.EnemyBot, ushort region = 51, RvrContactSource? last = null) =>
            new(1, (int)eRealm.Albion, target, party, (int)realm, kind, region, x, y, 0, seen, seen, source, last ?? source, null);

        [Test]
        public void A_contact_seen_once_and_since_only_called_by_a_mate_is_no_field_inc()
        {
            // PR #980 review: Sources keeps every way it was known; the time and place were moved by the mate's call.
            RvrFrontierPoi[] spots = [Spot("MMG, Hadrian's Wall", 10_000, 10_000)];
            RvrContact told = Contact(1, eRealm.Midgard, 10_000, 10_000, T0, RvrContactSource.Noticed | RvrContactSource.Called,
                last: RvrContactSource.Called);
            Assert.That(AutonomousChatFieldTalk.FieldSighting([told], 51, eRealm.Albion, T0, spots, null), Is.Null);
            RvrContact seen = told with { LastSource = RvrContactSource.Noticed };
            Assert.That(AutonomousChatFieldTalk.FieldSighting([seen], 51, eRealm.Albion, T0, spots, null), Is.Not.Null, "its own last sight");
        }

        [Test]
        public void A_field_inc_comes_only_from_fresh_first_hand_contacts_of_an_enemy_realm_with_a_place()
        {
            RvrFrontierPoi[] spots = [Spot("MMG, Hadrian's Wall", 10_000, 10_000)];
            Assert.That(AutonomousChatFieldTalk.FieldSighting([], 51, eRealm.Albion, T0, spots, null), Is.Null, "nothing seen");
            Assert.That(AutonomousChatFieldTalk.FieldSighting([Contact(1, eRealm.Midgard, 10_000, 10_000, T0, RvrContactSource.Called)], 51,
                eRealm.Albion, T0, spots, null), Is.Null, "told, not seen");
            Assert.That(AutonomousChatFieldTalk.FieldSighting([Contact(1, eRealm.Midgard, 10_000, 10_000, T0 - 20_000)], 51,
                eRealm.Albion, T0, spots, null), Is.Null, "stale");
            Assert.That(AutonomousChatFieldTalk.FieldSighting([Contact(1, eRealm.Albion, 10_000, 10_000, T0)], 51, eRealm.Albion, T0, spots, null),
                Is.Null, "own realm");
            Assert.That(AutonomousChatFieldTalk.FieldSighting([Contact(1, eRealm.Midgard, 10_000, 10_000, T0, kind: RvrPerceivedKind.EnemyBotPet)],
                51, eRealm.Albion, T0, spots, null), Is.Null, "a pet");
            Assert.That(AutonomousChatFieldTalk.FieldSighting([Contact(1, eRealm.Midgard, 60_000, 60_000, T0)], 51, eRealm.Albion, T0, spots, null),
                Is.Null, "no check spot names it");
            var keep = new AutonomousChatFieldTalk.KeepAttack("Caer Benowyc", eRealm.Midgard, 10, 51, 10_500, 10_000);
            Assert.That(AutonomousChatFieldTalk.FieldSighting([Contact(1, eRealm.Midgard, 10_000, 10_000, T0)], 51, eRealm.Albion, T0, spots, [keep]),
                Is.Null, "at an attacked keep: the keep's inc says it");
        }

        [Test]
        public void A_field_inc_calls_the_realm_with_most_heads_its_full_groups_and_a_fuzzed_count()
        {
            RvrFrontierPoi[] spots = [Spot("Bledmeer road", 10_000, 10_000)];
            var contacts = new List<RvrContact> { Contact(900, eRealm.Hibernia, 10_000, 10_000, T0) };
            for (int i = 0; i < 14; i++)
                contacts.Add(Contact(100 + i, eRealm.Midgard, 10_000 + i * 10, 10_000, T0 - 1_000, party: i < 7 ? 1 : 2));
            contacts.Add(Contact(100, eRealm.Midgard, 10_000, 10_000, T0, RvrContactSource.Hit, party: 1));
            AutonomousChatFieldTalk.FieldSight sight = AutonomousChatFieldTalk.FieldSighting(contacts, 51, eRealm.Albion, T0, spots, null);
            Assert.That(sight, Is.Not.Null);
            Assert.That(sight.Realm, Is.EqualTo(eRealm.Midgard));
            Assert.That(sight.Heads, Is.EqualTo(14), "each head once");
            Assert.That(sight.Groups, Is.EqualTo(2));
            Assert.That(sight.Place, Is.EqualTo("bledmeer road"));
            for (int seed = 0; seed < 20; seed++)
            {
                AutonomousChatFieldTalk.Said said = AutonomousChatFieldTalk.FieldInc(sight, new Random(seed));
                Assert.That(said.Kind, Is.EqualTo("inc"));
                Assert.That(said.Text, Does.Contain("bledmeer road"));
                Assert.That(said.FieldInc.SaidCount, Is.InRange(10, 18));
                Assert.That(said.Text, Does.Contain("mid").Or.Contain("2fg"));
                Assert.That(said.Text, Does.Not.Contain("hib"), "only the realm seen most");
                Assert.That(said.Answers, Has.None.Contains("omw"), "no promise to come");
            }
        }

        // ---- step 4: the battlegroup chat ------------------------------------------------------------------------------

        [Test]
        public void A_battlegroup_invites_once_in_ten_minutes_a_player_near_it_in_no_chat_group()
        {
            Assert.That(RvrBattlegroupChat.InviteGapMilliseconds, Is.EqualTo(10 * 60_000), "owner 108A");
            Assert.That(RvrBattlegroupChat.InviteDue(T0, long.MinValue / 2), Is.True);
            Assert.That(RvrBattlegroupChat.InviteDue(T0 + 9 * 60_000, T0), Is.False);
            Assert.That(RvrBattlegroupChat.InviteDue(T0 + 10 * 60_000, T0), Is.True);
            Assert.That(RvrBattlegroupChat.Invitable(true, true, 3_000, true, false), Is.True);
            Assert.That(RvrBattlegroupChat.Invitable(false, true, 3_000, true, false), Is.False, "another realm");
            Assert.That(RvrBattlegroupChat.Invitable(true, false, 3_000, true, false), Is.False, "another region");
            Assert.That(RvrBattlegroupChat.Invitable(true, true, RvrBattlegroupChat.InviteRadius + 1, true, false), Is.False, "too far");
            Assert.That(RvrBattlegroupChat.Invitable(true, true, 3_000, false, false), Is.False, "dead");
            Assert.That(RvrBattlegroupChat.Invitable(true, true, 3_000, true, true), Is.False, "already in a chat group");
            Assert.That(RvrBattlegroupChat.ChatLine("Lead", "regroup at mmg"), Is.EqualTo("[Chat] Lead: \"regroup at mmg\""), "as /cg shows a line");
        }

        [Test]
        public void An_ended_battlegroup_is_forgotten()
        {
            RvrBattlegroupChat.ResetForTests();
            RvrBattlegroupChat.Sweep(["bg-1"]);
            Assert.That(RvrBattlegroupChat.Count, Is.Zero);
        }

        // ---- the rows and the wiring -----------------------------------------------------------------------------------

        [Test]
        public void A_said_call_writes_its_row_with_the_channel_speaker_and_said_count()
        {
            RvrFightBoard board = Board(T0, [Head(eRealm.Albion, eCharacterClass.Armsman)], []);
            var inc = new RvrVoiceEvent(RvrVoiceKind.Inc) { Realm = eRealm.Midgard, Count = 5 };
            string row = RvrFightVoice.Describe(7, board, inc, 0, "faction", 1234, 6);
            Assert.That(row, Does.Contain("kind=Inc channel=faction"));
            Assert.That(row, Does.Contain("enemyRealm=Midgard count=5"));
            Assert.That(row, Does.EndWith("said=1 speakerId=1234 saidCount=6"));
            Assert.That(RvrFightVoice.Describe(7, board, inc, 2), Does.EndWith("skipped=2"), "a sampled row is as before");
        }

        [Test]
        public void The_calls_are_wired_into_the_group_calls_the_board_and_the_faction_talk_through_the_say_gate()
        {
            string calls = Code("bots", "autonomous", "AutonomousBotCombatCalls.cs");
            Assert.That(calls, Does.Contain("RvrFightCalls.ObserveGroup(bot, group, state.Rvr, now)"));
            Assert.That(calls, Does.Contain("PveCallFits(topic, state.Rvr.EnemiesInView)"));
            string boards = Code("bots", "autonomous", "RvrFightBoards.cs");
            Assert.That(boards, Does.Contain("RvrBattlegroupChat.OnLeadBoard(asker, battlegroup, board)"));
            string own = Code("bots", "autonomous", "RvrFightCalls.cs");
            Assert.That(own, Does.Contain("AutonomousBotGroupChatter.Send(speaker, picked.Text, \"none\", act: \"rvr_call\""));
            string chat = Code("bots", "autonomous", "RvrBattlegroupChat.cs");
            int gate = chat.IndexOf("BotSayGate.Say(new BotSayGate.Utterance(\"chatgroup\"", StringComparison.Ordinal);
            int send = chat.IndexOf("player.Out.SendMessage(line, eChatType.CT_Chat", StringComparison.Ordinal);
            Assert.That(gate, Is.GreaterThan(0));
            Assert.That(send, Is.GreaterThan(gate), "the chat-group line is sent inside the say gate");
            string coordinator = Code("bots", "autonomous", "AutonomousBotChatCoordinator.cs");
            Assert.That(coordinator, Does.Contain("RvrFightCalls.LogFieldInc(starter, said.FieldInc)"));
            string talk = Code("bots", "autonomous", "AutonomousChatFieldTalk.cs");
            Assert.That(talk, Does.Contain("options.Add((() => FieldInc(f.SawField, random), 5))"));
        }

        // ---- PR #980 review ------------------------------------------------------------------------------------------

        [Test]
        public void A_player_who_said_no_or_left_is_not_asked_again_and_never_in_a_fight()
        {
            RvrBattlegroupChat.ResetForTests();
            try
            {
                Assert.That(RvrBattlegroupChat.MayAsk("Player1", T0, false), Is.True);
                Assert.That(RvrBattlegroupChat.MayAsk("Player1", T0, true), Is.False, "never in a fight");
                RvrBattlegroupChat.NoteInvited("Player1", T0);
                Assert.That(RvrBattlegroupChat.MayAsk("Player1", T0 + 5 * 60_000, false), Is.False,
                    "one invite per player in ten minutes, whichever battlegroup asks");
                Assert.That(RvrBattlegroupChat.MayAsk("Player1", T0 + RvrBattlegroupChat.PlayerInviteGapMilliseconds, false), Is.True);
                RvrBattlegroupChat.NoteRefused("Player1");
                Assert.That(RvrBattlegroupChat.MayAsk("Player1", T0 + 24 * 3_600_000L, false), Is.False, "a no stands for the session");
                Assert.That(RvrBattlegroupChat.MayAsk("Player2", T0, false), Is.True, "per player");
                Assert.That(RvrBattlegroupChat.PlayerMayBeAsked(false, T0, long.MinValue / 2, false), Is.True);
                Assert.That(RvrBattlegroupChat.PlayerMayBeAsked(true, T0, long.MinValue / 2, false), Is.False);
            }
            finally
            {
                RvrBattlegroupChat.ResetForTests();
            }
            string chat = Code("bots", "autonomous", "RvrBattlegroupChat.cs");
            Assert.That(chat, Does.Contain("NoteRefused(who?.Name);"), "a declined dialog is remembered");
            Assert.That(chat, Does.Contain("AskedOf(gone.Name).Refused = true;"), "a /cg leave is remembered");
            Assert.That(chat, Does.Contain("MayAskLocked(invite.Name, now, invite.InCombat)"));
        }

        [Test]
        public void No_bot_calls_a_target_in_a_group_the_player_leads()
        {
            Assert.That(RvrFightCalls.BotCallsTarget(leaderIsGamebot: false, leaderAutonomous: false, leaderAlive: true), Is.False, "the player leads");
            Assert.That(RvrFightCalls.BotCallsTarget(true, false, true), Is.False, "a companion leads");
            Assert.That(RvrFightCalls.BotCallsTarget(true, true, false), Is.False, "a dead leader");
            Assert.That(RvrFightCalls.BotCallsTarget(true, true, true), Is.True, "a gamebot leads the party hosting the player");
            string code = Code("bots", "autonomous", "RvrFightCalls.cs");
            Assert.That(code, Does.Contain("GameLiving living = group?.LivingLeader;"), "the leader, never another member");
            Assert.That(code, Does.Contain("if (!BotCallsTarget(leaderBot != null, leaderBot?.IsAutonomousWorldBot == true, living?.IsAlive == true))"));
            Assert.That(code, Does.Contain("RvrFightPlan.None with { MainAssist = leader, CalledTarget = target }"));
        }

        [Test]
        public void A_class_is_called_by_its_spoken_name()
        {
            Assert.That(RvrFightCalls.ClassWord(eCharacterClass.MaulerAlb), Is.EqualTo("mauler"));
            Assert.That(RvrFightCalls.ClassWord(eCharacterClass.MaulerHib), Is.EqualTo("mauler"));
            Assert.That(RvrFightCalls.ClassWord(eCharacterClass.AlbionRogue), Is.EqualTo("rogue"));
            Assert.That(RvrFightCalls.ClassWord(eCharacterClass.MidgardRogue), Is.EqualTo("rogue"));
            Assert.That(RvrFightCalls.ClassWord(eCharacterClass.Runemaster), Is.EqualTo("runemaster"));
        }

        [Test]
        public void Pve_and_rvr_calls_share_one_budget_in_rvr()
        {
            var budget = new RvrFightCalls.Budget();
            Assert.That(RvrFightCalls.AllowsPve(budget, T0), Is.True);
            RvrFightCalls.NotePve(budget, T0);
            Assert.That(budget.SaidInWindow, Is.Zero, "out of RvR nothing is booked");
            budget.InRvr = true;
            RvrFightCalls.Book(budget, new RvrVoiceEvent(RvrVoiceKind.Kill), T0);
            Assert.That(RvrFightCalls.AllowsPve(budget, T0 + 1_000), Is.False, "a PvE call waits the gap after an RvR call");
            Assert.That(RvrFightCalls.AllowsPve(budget, T0 + RvrFightCalls.GapMilliseconds), Is.True);
            for (int i = 1; i < RvrFightCalls.BudgetPerMinute; i++)
                RvrFightCalls.NotePve(budget, T0 + i * RvrFightCalls.GapMilliseconds);
            long next = T0 + RvrFightCalls.BudgetPerMinute * RvrFightCalls.GapMilliseconds;
            Assert.That(RvrFightCalls.Allows(budget, new RvrVoiceEvent(RvrVoiceKind.Kill), next), Is.False, "12 in the minute, both kinds");
            Assert.That(RvrFightCalls.AllowsPve(budget, next), Is.False);

            var state = new AutonomousBotCombatCalls.GroupState();
            state.Rvr.InRvr = true;
            for (int i = 0; i < RvrFightCalls.BudgetPerMinute; i++)
                RvrFightCalls.NotePve(state.Rvr, T0 + i * RvrFightCalls.GapMilliseconds);
            Assert.That(AutonomousBotCombatCalls.Gate(state, new AutonomousBotCombatCalls.BotState(), "kill", next), Is.False,
                "the PvE gate keeps the shared budget");
            Assert.That(AutonomousBotCombatCalls.Gate(state, new AutonomousBotCombatCalls.BotState(), "wipe", next), Is.True,
                "a wipe call still goes out");
        }

        [Test]
        public void Regroup_on_me_is_said_only_by_a_lead_at_the_rally_point()
        {
            Assert.That(RvrFightCalls.RegroupLineFits("regroup on me", null), Is.False, "no rally point");
            Assert.That(RvrFightCalls.RegroupLineFits("regroup on me", 900), Is.False, "away from it");
            Assert.That(RvrFightCalls.RegroupLineFits("regroup on me", 300), Is.True);
            Assert.That(RvrFightCalls.RegroupLineFits("regroup at {spot}", null), Is.True);
        }

        [Test]
        public void A_row_is_written_only_for_a_line_a_player_saw()
        {
            string calls = Code("bots", "autonomous", "RvrFightCalls.cs");
            Assert.That(calls, Does.Contain("if (!AutonomousBotGroupChatter.Send(speaker, picked.Text, \"none\", act: \"rvr_call\", lineId: \"rvr:\" + voice.Kind))\n                continue;"));
            string chat = Code("bots", "autonomous", "RvrBattlegroupChat.cs");
            Assert.That(chat, Does.Contain("if (shown != null)\n                RvrFightCalls.LogChatGroupCall(lead, board, voice, count);"));
        }
    }
}
