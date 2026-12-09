using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.GS.ServerProperties;
using NUnit.Framework;
using Upgrade = DOL.GS.ServerProperties.LivingServerSettingsUpgrade;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1144 (owner 2026-12-05: "it should be defaulted to all my suggestions", decision A): the suggested XP ranges are the
    /// server's default, not only Setup's, and a world whose rows still hold the untouched empty default moves to them once.
    /// Tests only.
    /// </summary>
    [TestFixture]
    public class UT_XpDefaults1144
    {
        private static string CodeDefault(string field) =>
            (string)typeof(Properties).GetField(field, BindingFlags.Public | BindingFlags.Static)!
                .GetCustomAttribute<ServerPropertyAttribute>()!.DefaultValue;

        [Test]
        public void TheServerDefaultIsTheSuggestedRanges()
        {
            Assert.That(CodeDefault(nameof(Properties.XP_RATE_BY_LEVEL)), Is.EqualTo(Upgrade.SetupPlayerXp));
            Assert.That(CodeDefault(nameof(Properties.BOT_XP_RATE_BY_LEVEL)), Is.EqualTo(Upgrade.SetupBotXp));
        }

        private static Dictionary<string, (string Value, string DefaultValue)> Rows(string player, string playerDefault, string bot, string botDefault) =>
            new()
            {
                [Upgrade.SetupPlayerXpKey] = (player, playerDefault),
                [Upgrade.SetupBotXpKey] = (bot, botDefault),
            };

        [Test]
        public void AnUntouchedEmptyRowMovesOnce()
        {
            var planned = Upgrade.PlanChanges("1.2.3.3", Rows("", "", "", ""));
            Assert.That(planned.Select(change => (change.Key, change.NewDefault)), Is.EquivalentTo(new[]
            {
                (Upgrade.SetupPlayerXpKey, Upgrade.SetupPlayerXp),
                (Upgrade.SetupBotXpKey, Upgrade.SetupBotXp),
            }));
            Assert.That(Upgrade.PlanChanges("1.2.3.4", Rows("", "", "", "")), Is.Empty, "once only");
        }

        [Test]
        public void ARangeThePlayerSetIsKept()
        {
            Assert.That(Upgrade.PlanChanges("1.2.3.3", Rows("1-19:2;20-50:4", "", "1-50:1", "")), Is.Empty);
        }

        [Test]
        public void SetupsRowsAreLeftAsTheyAre()
        {
            Assert.That(Upgrade.PlanChanges("1.2.3.3", Rows(Upgrade.SetupPlayerXp, "", Upgrade.SetupBotXp, "")), Is.Empty);
        }

        [Test]
        public void AWorldWithNoRowsGetsTheCodeDefault()
        {
            Assert.That(Upgrade.PlanChanges("1.2.3.3", new Dictionary<string, (string Value, string DefaultValue)>()), Is.Empty,
                "no row to move: the server writes its (suggested) code default");
        }
    }
}
