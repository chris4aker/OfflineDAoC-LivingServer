using System.Linq;
using DOL.Database;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1222: the client's condition display (ConditionPercent) rounds up, so an item worn by less than 1% still shows
    /// 100% while the smith charges for it. The smith now says each item's real condition, rounded down to one decimal.
    /// </summary>
    [TestFixture]
    public class UT_BlacksmithCondition
    {
        [Test]
        public void Display_rounds_up_so_small_wear_shows_full()
        {
            var item = new GameInventoryItem(new DbItemTemplate { Id_nb = "ut-1222-sword", Name = "Sword", MaxCondition = 50000, Price = 100000 });
            item.Condition = 49_800; // 99.6%

            Assert.That(item.ConditionPercent, Is.EqualTo(100), "the client still shows 100%");
            Assert.That(item.RepairCost, Is.GreaterThan(0), "while the smith charges for the wear");
            Assert.That(Blacksmith.ExactCondition(item.Condition, item.MaxCondition), Is.EqualTo("99.6%"));
        }

        [TestCase(50000, 50000, "100.0%")]
        [TestCase(49999, 50000, "99.9%")]
        [TestCase(49975, 50000, "99.9%")]
        [TestCase(49950, 50000, "99.9%")]
        [TestCase(49949, 50000, "99.8%")]
        [TestCase(25000, 50000, "50.0%")]
        [TestCase(1, 50000, "0.0%")]
        [TestCase(0, 50000, "0.0%")]
        [TestCase(-5, 50000, "0.0%")]
        [TestCase(60000, 50000, "100.0%")]
        [TestCase(10, 0, "0.0%")]
        public void Exact_condition_rounds_down_and_never_reads_full_when_worn(int condition, int max, string expected)
        {
            Assert.That(Blacksmith.ExactCondition(condition, max), Is.EqualTo(expected));
        }

        [Test]
        public void Repair_all_names_each_worn_item()
        {
            Assert.That(Blacksmith.RepairAllListText(["Sword (99.6%)", "Helm (98.0%)"]),
                Is.EqualTo("These have some wear on them: Sword (99.6%), Helm (98.0%)."));
        }

        [Test]
        public void Repair_all_list_is_capped()
        {
            var worn = Enumerable.Range(1, Blacksmith.REPAIR_ALL_LIST_MAX + 3).Select(i => $"Item{i} (99.9%)").ToList();
            string text = Blacksmith.RepairAllListText(worn);

            Assert.That(text, Does.Contain($"Item{Blacksmith.REPAIR_ALL_LIST_MAX} (99.9%)"));
            Assert.That(text, Does.Not.Contain($"Item{Blacksmith.REPAIR_ALL_LIST_MAX + 1} "));
            Assert.That(text, Does.EndWith(", and 3 more."));
        }
    }
}
