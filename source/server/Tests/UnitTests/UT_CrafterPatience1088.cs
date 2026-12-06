using System.IO;
using DOL.GS.CraftingEconomy;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1088: the crafter's rules read patience as 0-100 (WantsUpFront: under 50 a stranger pays up front; CrafterHaggle: how far
    /// it comes down), but the personality trait is 0-9, so every crafter bot read as very impatient. CrafterCommerce now
    /// scales the trait (CrafterCustomers.PatiencePercent). Gamebot crafters only. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_CrafterPatience1088
    {
        [TestCase(0, 0)] [TestCase(1, 11)] [TestCase(4, 44)] [TestCase(5, 56)] [TestCase(8, 89)] [TestCase(9, 100)]
        [TestCase(-3, 0)] [TestCase(12, 100)]
        public void The_trait_scales_to_a_percent(int trait, int percent) =>
            Assert.That(CrafterCustomers.PatiencePercent(trait), Is.EqualTo(percent));

        [Test]
        public void A_patient_crafter_trusts_a_stranger_and_an_impatient_one_wants_the_coin_first()
        {
            int patient = CrafterCustomers.PatiencePercent(8), impatient = CrafterCustomers.PatiencePercent(1);
            Assert.That(CrafterCustomers.WantsUpFront(CrafterCustomers.Standing.Stranger, patient, guildmate: false), Is.False, "patience 8");
            Assert.That(CrafterCustomers.WantsUpFront(CrafterCustomers.Standing.Stranger, impatient, guildmate: false), Is.True, "patience 1");
            Assert.That(CrafterCustomers.WantsUpFront(CrafterCustomers.Standing.Stranger, 8, guildmate: false), Is.True,
                "the bug: the raw 0-9 trait reads as impatient even at 8");
        }

        [Test]
        public void A_patient_crafter_comes_further_down_in_a_haggle()
        {
            // Ask 100s, floor 60s, an offer of 70s from a stranger in round 1: both counter, the patient one lower.
            CrafterHaggle.Result patient = CrafterHaggle.Answer(10_000, 7_000, 6_000, 1, friendly: false, CrafterCustomers.PatiencePercent(8));
            CrafterHaggle.Result impatient = CrafterHaggle.Answer(10_000, 7_000, 6_000, 1, friendly: false, CrafterCustomers.PatiencePercent(1));
            Assert.That(patient.Verdict, Is.EqualTo(CrafterHaggle.Verdict.Counter));
            Assert.That(impatient.Verdict, Is.EqualTo(CrafterHaggle.Verdict.Counter));
            Assert.That(patient.Price, Is.LessThan(impatient.Price), "patience 8 counters lower than patience 1");
        }

        [Test]
        public void The_crafter_facts_pass_the_scaled_trait()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GameServer", "craft", "economy", "commerce", "CrafterCommerce.cs")))
                dir = Path.GetDirectoryName(dir);
            Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
            string commerce = File.ReadAllText(Path.Combine(dir, "GameServer", "craft", "economy", "commerce", "CrafterCommerce.cs"));
            Assert.That(commerce, Does.Contain("CrafterCustomers.PatiencePercent(AutonomousBotPersonality.For(bot).Traits.Patience)"));
        }
    }
}
