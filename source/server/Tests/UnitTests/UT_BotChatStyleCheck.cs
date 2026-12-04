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

        [Test]
        public void Gate_returns_false_on_failure()
        {
            Assert.That(BotChatStyleCheck.Gate("the npc guards", Kind.Lore, "faction", "TestBot"), Is.False);
            Assert.That(BotChatStyleCheck.Gate("well fought", Kind.Lore, "faction", "TestBot"), Is.True);
        }

        /// <summary>
        /// Mutation check: removing the game-term check from lore lines makes the test fail.
        /// </summary>
        [Test]
        public void Mutation_removing_game_term_check_breaks_lore()
        {
            // If game terms were not checked, this would pass. The check must reject it.
            string reason = BotChatStyleCheck.Check("the npc stands guard", Kind.Lore);
            Assert.That(reason, Is.Not.Null, "game term check must catch 'npc' in lore");
        }
    }
}
