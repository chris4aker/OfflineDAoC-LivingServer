using System;
using System.Collections.Generic;
using DOL.Database;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>#1047: the gear generator's item template lists are read once per query and forgotten on a GM item change.
    /// Tests only.</summary>
    [TestFixture, NonParallelizable]
    public class UT_BotGearLists1047
    {
        private int _reads;

        private Func<IList<DbItemTemplate>> Reader() => () =>
        {
            _reads++;
            return new List<DbItemTemplate> { new() };
        };

        private static string Key(string name) => $"test1047|{name}|{Guid.NewGuid()}";

        [SetUp]
        public void Reset() => _reads = 0;

        [Test]
        public void AListIsReadOnceAndKept()
        {
            string key = Key("melee");
            IList<DbItemTemplate> first = BotEquipment.KeptTemplates(key, Reader());
            IList<DbItemTemplate> second = BotEquipment.KeptTemplates(key, Reader());
            Assert.Multiple(() =>
            {
                Assert.That(_reads, Is.EqualTo(1), "before #1047 every piece of every bot read the table again");
                Assert.That(second, Is.SameAs(first));
            });
        }

        [Test]
        public void AnotherQueryIsReadOnItsOwn()
        {
            BotEquipment.KeptTemplates(Key("armor"), Reader());
            BotEquipment.KeptTemplates(Key("armor"), Reader());
            Assert.That(_reads, Is.EqualTo(2));
        }

        [Test]
        public void AGmItemChangeForgetsTheLists()
        {
            string key = Key("shield");
            IList<DbItemTemplate> before = BotEquipment.KeptTemplates(key, Reader());
            BotEquipment.ForgetTemplateLists();
            IList<DbItemTemplate> after = BotEquipment.KeptTemplates(key, Reader());
            Assert.Multiple(() =>
            {
                Assert.That(_reads, Is.EqualTo(2), "the next bot picks from the table as the GM left it");
                Assert.That(after, Is.Not.SameAs(before));
            });
        }
    }
}
