using DOL.GS;
using NUnit.Framework;
using Kind = DOL.GS.BotChatStyleCheck.LineKind;

namespace DOL.UnitTests
{
    /// <summary>
    /// Realism 2d (#481): the writing contract's style check. Pure tests.
    /// </summary>
    [TestFixture]
    public class UT_BotChatStyleCheck
    {
        [Test]
        public void Lore_lines_reject_game_terms()
        {
            Assert.That(BotChatStyleCheck.Check("the npc guards the gate", Kind.Lore), Does.Contain("game term"), "npc");
            Assert.That(BotChatStyleCheck.Check("the server restarted", Kind.Lore), Does.Contain("game term"), "server");
            Assert.That(BotChatStyleCheck.Check("bots everywhere", Kind.Lore), Does.Contain("game term"), "bots");
            Assert.That(BotChatStyleCheck.Check("players like this zone", Kind.Lore), Does.Contain("game term"), "players");
            Assert.That(BotChatStyleCheck.Check("the mob respawns quickly", Kind.Lore), Does.Contain("game term"), "mob");
        }

        [Test]
        public void Lore_lines_allow_normal_text()
        {
            Assert.That(BotChatStyleCheck.Check("the knight guards the gate", Kind.Lore), Is.Null);
            Assert.That(BotChatStyleCheck.Check("tales of the old wars echo through the halls", Kind.Lore), Is.Null);
        }

        [Test]
        public void Advice_lines_reject_game_terms()
        {
            Assert.That(BotChatStyleCheck.Check("the npc hits hard", Kind.Advice), Does.Contain("game term"));
        }

        [Test]
        public void HowTo_lines_allow_game_terms()
        {
            Assert.That(BotChatStyleCheck.Check("the npc is at the town center", Kind.HowTo), Is.Null, "game_guide may use game terms");
            Assert.That(BotChatStyleCheck.Check("open the server settings", Kind.HowTo), Is.Null);
        }

        [Test]
        public void Combat_calls_reject_emoticons()
        {
            Assert.That(BotChatStyleCheck.Check("inc :)", Kind.CombatCall), Does.Contain("laugh or emoticon"));
            Assert.That(BotChatStyleCheck.Check("add! lol", Kind.CombatCall), Does.Contain("laugh or emoticon"));
        }

        [Test]
        public void Combat_calls_allow_clean_text()
        {
            Assert.That(BotChatStyleCheck.Check("inc 3 from west", Kind.CombatCall), Is.Null);
            Assert.That(BotChatStyleCheck.Check("mez the caster", Kind.CombatCall), Is.Null);
        }

        [Test]
        public void Idle_chat_passes_through()
        {
            Assert.That(BotChatStyleCheck.Check("nice day for some hunting lol", Kind.IdleChat), Is.Null);
            Assert.That(BotChatStyleCheck.Check("brb phone", Kind.IdleChat), Is.Null);
        }

        [Test]
        public void Null_and_empty_pass()
        {
            Assert.That(BotChatStyleCheck.Check(null, Kind.Lore), Is.Null);
            Assert.That(BotChatStyleCheck.Check("", Kind.CombatCall), Is.Null);
            Assert.That(BotChatStyleCheck.Check("  ", Kind.Advice), Is.Null);
        }

        [TestCase("anyone seen the tank? lol", Kind.Question)]
        [TestCase("pull to the hallway lol", Kind.Direction)]
        [TestCase("sorry for your loss :)", Kind.Condolence)]
        [TestCase("the boat leaves from the dock haha", Kind.Fact)]
        [TestCase("inc :D", Kind.CombatCall)]
        public void No_laugh_or_emoticon_on_a_question_call_direction_condolence_or_fact(string line, Kind kind)
        {
            Assert.That(BotChatStyleCheck.Serious(kind), Is.True);
            Assert.That(BotChatStyleCheck.Check(line, kind), Does.Contain("laugh or emoticon"));
        }

        [Test]
        public void Banter_greetings_and_trade_may_laugh()
        {
            foreach (Kind kind in new[] { Kind.IdleChat, Kind.Greeting, Kind.Farewell, Kind.Trade, Kind.GroupTalk })
            {
                Assert.That(BotChatStyleCheck.Serious(kind), Is.False, kind.ToString());
                Assert.That(BotChatStyleCheck.Check("long day lol", kind), Is.Null, kind.ToString());
            }
        }

        [TestCase("rvr_call", Kind.CombatCall)]
        [TestCase("question", Kind.Question)]
        [TestCase("direction", Kind.Direction)]
        [TestCase("lore", Kind.Lore)]
        [TestCase("howto", Kind.HowTo)]
        public void A_contract_act_names_its_kind(string act, Kind kind)
        {
            Assert.That(BotChatStyleCheck.KindOfAct(act), Is.EqualTo(kind));
        }

        [Test]
        public void No_act_or_an_unknown_one_names_no_kind()
        {
            Assert.That(BotChatStyleCheck.KindOfAct(null), Is.Null);
            Assert.That(BotChatStyleCheck.KindOfAct("something_new"), Is.Null);
        }

        [TestCase("anyone seen the tank?", Kind.Question)]
        [TestCase("anyone seen the tank? :)", Kind.Question)]
        [TestCase("pull to the hallway", Kind.Direction)]
        [TestCase("rip, sorry for your loss", Kind.Condolence)]
        [TestCase("nice day for it", Kind.IdleChat)]
        public void The_shadow_guess_reads_the_shape(string line, Kind kind)
        {
            Assert.That(BotChatStyleCheck.Infer(line), Is.EqualTo(kind));
        }
    }

    /// <summary>#481: the say gate's Style step holds a contracted line that breaks its act's style, and only counts the rest.</summary>
    [TestFixture, NonParallelizable]
    public class UT_SayGateStyle481
    {
        private readonly System.Collections.Generic.List<string> _rows = new();

        [SetUp]
        public void Listen()
        {
            BotSayGate.ResetForTests();
            _rows.Clear();
            BotSayGate.TestSink = row => { lock (_rows) _rows.Add(row); };
        }

        [TearDown]
        public void Stop()
        {
            BotSayGate.TestSink = null;
            BotSayGate.ResetForTests();
        }

        [Test]
        public void A_call_with_a_laugh_is_held_and_a_clean_call_goes_out()
        {
            string sent = null;
            string held = BotSayGate.Say(new BotSayGate.Utterance("bg", "Marelle", eRealm.Albion, "inc lol") { Act = "rvr_call" },
                text => sent = text);
            Assert.That(held, Is.Null, "held");
            Assert.That(sent, Is.Null, "never sent");
            Assert.That(BotSayGate.Counts.Held, Is.EqualTo(1));
            Assert.That(_rows, Has.Some.StartsWith("CHAT_HELD").And.Contains("rule=style"));

            string clean = BotSayGate.Say(new BotSayGate.Utterance("bg", "Marelle", eRealm.Albion, "inc 3 west") { Act = "rvr_call" },
                text => text);
            Assert.That(clean, Is.EqualTo("inc 3 west"));
        }

        [Test]
        public void A_line_with_no_contract_is_never_held_only_counted_in_shadow()
        {
            string shown = BotSayGate.Say(new BotSayGate.Utterance("group", "Marelle", eRealm.Albion, "pull to the hallway lol"),
                text => text);
            Assert.That(shown, Is.EqualTo("pull to the hallway lol"), "sent as it came");
            Assert.That(BotSayGate.Counts.Held, Is.Zero);
            Assert.That(BotSayGate.StyleShadow, Is.EqualTo(1));
            Assert.That(_rows, Has.Some.StartsWith("CHAT_STYLE").And.Contains("shadow=yes"));

            BotSayGate.Say(new BotSayGate.Utterance("group", "Marelle", eRealm.Albion, "nice day for it lol"), text => text);
            Assert.That(BotSayGate.StyleShadow, Is.EqualTo(1), "banter may laugh");
        }
    }
}
