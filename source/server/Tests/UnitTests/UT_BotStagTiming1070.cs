using System.IO;
using DOL.AI.Brain;
using DOL.GS.SkillHandler;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1070, the Stag timing bug: the bot path multiplied a duration that was already in milliseconds (a 30,000 s effect
    /// and a 150,000 s reuse) and never started the effect. A bot's Stag now has the player handler's 30 s and 15 minutes,
    /// and its timer starts only once the effect did.
    /// </summary>
    [TestFixture]
    public class UT_BotStagTiming1070
    {
        private static string Find(string relative)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, relative)))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, relative + " found");
            return File.ReadAllText(Path.Combine(dir!, relative)).Replace("\r\n", "\n");
        }

        [Test]
        public void ABotsStagLastsAndRechargesAsAPlayersDoes() => Assert.Multiple(() =>
        {
            Assert.That(BotBrain.BotStagTiming.Duration, Is.EqualTo(StagAbilityHandler.DURATION));
            Assert.That(BotBrain.BotStagTiming.Reuse, Is.EqualTo(StagAbilityHandler.REUSE_TIMER));
            Assert.That(BotBrain.BotStagTiming, Is.EqualTo((30_000, 900_000)), "30 seconds, 15 minutes, in milliseconds");
        });

        [Test]
        public void TheBotPathUsesThoseTimesAndStartsTheEffect()
        {
            string brain = Find(Path.Combine("GameServer", "bots", "BotBrain.cs"));
            int stag = brain.IndexOf("case Abilities.Stag:", System.StringComparison.Ordinal);
            Assert.That(stag, Is.GreaterThan(0));
            string body = brain.Substring(stag, brain.IndexOf("#endregion", stag, System.StringComparison.Ordinal) - stag);
            Assert.Multiple(() =>
            {
                Assert.That(body, Does.Not.Contain("DURATION * 1000"), "the duration is already milliseconds");
                Assert.That(body, Does.Not.Contain("DURATION * 5000"), "the reuse is the handler's, not 5,000 times the duration");
                Assert.That(body, Does.Contain("(int duration, int reuse) = BotStagTiming;"));
                Assert.That(body, Does.Contain("new ECSGameEffectInitParams(Body, duration, 1)"));
                Assert.That(body.IndexOf("if (stag.Start())", System.StringComparison.Ordinal),
                    Is.InRange(1, body.IndexOf("Body.DisableSkill(ab, reuse);", System.StringComparison.Ordinal)),
                    "the timer starts only when the effect did");
                Assert.That(body.Split("Body.DisableSkill(").Length - 1, Is.EqualTo(1), "and nowhere else");
            });
        }

        [Test]
        public void TheEffectsNameNeedsNoPlayer()
        {
            string effect = Find(Path.Combine("GameServer", "ECS-Effects", "StagECSEffect.cs"));
            Assert.That(effect, Does.Not.Contain("((GamePlayer)Owner).Client"), "a bot owner is not a GamePlayer");
        }
    }
}
