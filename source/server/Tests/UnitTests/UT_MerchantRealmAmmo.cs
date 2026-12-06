using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DOL.Database;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// Issue #863: Albion fletchers (Braenwyn Fletcher in Cotswold and nine more) sell list 77793001 or
    /// ad273152-ace5-4faf-b805-ac52fa59b9a1, which Hibernian and Midgard traders share, so 24 of their 28 arrows were the
    /// Hibernian items (ids ending in 3) an Albion player can't put in a quiver. A merchant now sells the arrows and bolts of
    /// its own realm (MerchantTradeItems.SellerRealmAmmo); the world rows are not changed.
    /// </summary>
    [NonParallelizable]
    public class UT_MerchantRealmAmmo
    {
        private const int Arrow = (int)eObjectType.Arrow;
        private const int Bolt = (int)eObjectType.Bolt;

        private EpicTestServerScope _server;

        [SetUp]
        public void SetUp() => _server = new EpicTestServerScope();

        [TearDown]
        public void TearDown() => _server.Dispose();

        private static DbItemTemplate Item(string id, string name, int realm, int type = Arrow, long price = 19, int level = 1) =>
            new() { Id_nb = id, Name = name, Realm = realm, Object_Type = type, Price = price, Level = level };

        // The first rows of list 77793001 in the shipped world (0.36b base world, sha256 4fdb7ca4...), with their twins.
        private static readonly DbItemTemplate HibRoughBlunt = Item("rough_blunt_arrows3", "rough blunt arrows", 3);
        private static readonly DbItemTemplate AlbRoughBlunt = Item("rough_blunt_arrows", "rough blunt arrows", 1);
        private static readonly DbItemTemplate MidRoughBlunt = Item("rough_blunt_arrows2", "rough blunt arrows", 2);
        private static readonly DbItemTemplate AlbClout = Item("clout_broadhead_arrows", "clout broadhead arrows", 1, price: 280);
        private static readonly DbItemTemplate AlbBolts = Item("rough_blunt_bolts", "rough blunt bolts", 1, Bolt);

        private static IEnumerable<DbItemTemplate> World() => [HibRoughBlunt, AlbRoughBlunt, MidRoughBlunt, AlbClout, AlbBolts];

        [Test]
        public void AnAlbionMerchantSellsTheAlbionArrowForAHibernianRow()
        {
            Assert.That(MerchantTradeItems.SellerRealmAmmo(HibRoughBlunt, eRealm.Albion, World()), Is.SameAs(AlbRoughBlunt));
            Assert.That(MerchantTradeItems.SellerRealmAmmo(HibRoughBlunt, eRealm.Midgard, World()), Is.SameAs(MidRoughBlunt));
        }

        [Test]
        public void AHibernianMerchantOfTheSameListKeepsItsOwnArrows()
        {
            Assert.That(MerchantTradeItems.SellerRealmAmmo(HibRoughBlunt, eRealm.Hibernia, World()), Is.SameAs(HibRoughBlunt));
            Assert.That(MerchantTradeItems.SellerRealmAmmo(AlbRoughBlunt, eRealm.Hibernia, World()), Is.SameAs(HibRoughBlunt));
        }

        [Test]
        public void ANeutralMerchantOrAnItemWithNoTwinIsLeftAsItIs()
        {
            Assert.That(MerchantTradeItems.SellerRealmAmmo(HibRoughBlunt, eRealm.None, World()), Is.SameAs(HibRoughBlunt));
            Assert.That(MerchantTradeItems.SellerRealmAmmo(AlbBolts, eRealm.Hibernia, World()), Is.SameAs(AlbBolts),
                "Hibernia has no bolts: the Albion bolts stay.");
            Assert.That(MerchantTradeItems.SellerRealmAmmo(AlbClout, eRealm.Albion, World()), Is.SameAs(AlbClout));
            DbItemTemplate neutral = Item("arrow_summoning1", "mystical barbed footed flight broadhead arrows", 0);
            Assert.That(MerchantTradeItems.SellerRealmAmmo(neutral, eRealm.Albion, World()), Is.SameAs(neutral));
        }

        [Test]
        public void OnlyArrowsAndBoltsAreSwapped()
        {
            DbItemTemplate hibSword = Item("great_sword3", "great sword", 3, (int)eObjectType.Blades);
            DbItemTemplate albSword = Item("great_sword", "great sword", 1, (int)eObjectType.TwoHandedWeapon);
            Assert.That(MerchantTradeItems.SellerRealmAmmo(hibSword, eRealm.Albion, [hibSword, albSword]), Is.SameAs(hibSword));
        }

        [Test]
        public void TheTwinWithTheSamePriceThenLevelThenLowestIdIsChosen()
        {
            DbItemTemplate hib = Item("footed_clout_blunt_arrows3", "footed clout blunt arrows", 3, price: 80, level: 5);
            DbItemTemplate dearer = Item("a_footed", "footed clout blunt arrows", 1, price: 99, level: 5);
            DbItemTemplate otherLevel = Item("b_footed", "footed clout blunt arrows", 1, price: 80, level: 1);
            DbItemTemplate same = Item("c_footed", "Footed Clout Blunt Arrows", 1, price: 80, level: 5);
            DbItemTemplate sameToo = Item("d_footed", "footed clout blunt arrows", 1, price: 80, level: 5);
            Assert.That(MerchantTradeItems.SellerRealmAmmo(hib, eRealm.Albion, [sameToo, dearer, otherLevel, same]), Is.SameAs(same));
        }

        [Test]
        public void AMerchantsListSellsInTheMerchantsRealm()
        {
            var merchant = (GameMerchant)RuntimeHelpers.GetUninitializedObject(typeof(GameMerchant));
            merchant.ObjectState = GameObject.eObjectState.Inactive;
            merchant.Realm = eRealm.Albion;
            merchant.TradeItems = new MerchantTradeItems("77793001");
            Assert.That(merchant.TradeItems.SellerRealm, Is.EqualTo(eRealm.Albion));
            merchant.Realm = eRealm.Hibernia;
            Assert.That(merchant.TradeItems.SellerRealm, Is.EqualTo(eRealm.Hibernia), "/mob realm moves the list with it.");
            Assert.That(new MerchantTradeItems("77793001").SellerRealm, Is.EqualTo(eRealm.None), "A list on its own is neutral.");
        }
    }
}
