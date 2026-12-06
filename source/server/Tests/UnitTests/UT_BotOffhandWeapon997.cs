using System.IO;
using DOL.GS;
using DOL.GS.PlayerClass;
using NUnit.Framework;

namespace DOL.UnitTests;

/// <summary>
/// #997: a Hibernian Hero gamebot carried a sword in its shield hand. Heroes have no left-hand weapon line (no Celtic Dual),
/// so the game never swings it: the bot may not put a melee weapon there, and one it already holds goes to its backpack.
/// Classes with a left-hand line (Blademaster, Ranger, Nightshade, Mercenary, Berserker ...) keep theirs. Tests only.
/// </summary>
[TestFixture]
public class UT_BotOffhandWeapon997
{
    [Test]
    public void A_class_without_a_left_hand_line_may_not_hold_a_weapon_there()
    {
        Assert.Multiple(() =>
        {
            Assert.That(BotWeaponStats.OffhandWeaponUnusable(false, eInventorySlot.LeftHandWeapon), Is.True, "Hero, Armsman, Warrior");
            Assert.That(BotWeaponStats.OffhandWeaponUnusable(true, eInventorySlot.LeftHandWeapon), Is.False, "Blademaster, Mercenary");
            Assert.That(BotWeaponStats.OffhandWeaponUnusable(false, eInventorySlot.RightHandWeapon), Is.False, "the main hand is fine");
            Assert.That(BotWeaponStats.OffhandWeaponUnusable(false, eInventorySlot.TwoHandWeapon), Is.False);
            Assert.That(BotWeaponStats.OffhandWeaponUnusable(null, eInventorySlot.LeftHandWeapon), Is.False, "no class yet: today's rule");
        });
    }

    [Test]
    public void The_game_gives_the_Hero_no_left_hand_line_and_the_dual_wielders_one()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new ClassHero().CanUseLefthandedWeapon, Is.False, "Hero: shield, large weapons, celtic spear; no Celtic Dual");
            Assert.That(new ClassChampion().CanUseLefthandedWeapon, Is.False);
            Assert.That(new ClassArmsman().CanUseLefthandedWeapon, Is.False);
            Assert.That(new ClassWarrior().CanUseLefthandedWeapon, Is.False);
            Assert.That(new ClassBlademaster().CanUseLefthandedWeapon, Is.True, "Celtic Dual");
            Assert.That(new ClassRanger().CanUseLefthandedWeapon, Is.True);
            Assert.That(new ClassMercenary().CanUseLefthandedWeapon, Is.True, "Dual Wield");
            Assert.That(new ClassBerserker().CanUseLefthandedWeapon, Is.True, "Left Axe");
        });
    }

    [Test]
    public void Only_autonomous_gamebots_stow_a_stray()
    {
        Assert.Multiple(() =>
        {
            Assert.That(BotWeaponStats.StowsStrayOffhand(autonomousGamebot: true, hiredCompanion: false, temporaryHelper: false), Is.True, "a gamebot");
            Assert.That(BotWeaponStats.StowsStrayOffhand(true, hiredCompanion: true, temporaryHelper: false), Is.False, "a hired companion");
            Assert.That(BotWeaponStats.StowsStrayOffhand(true, false, temporaryHelper: true), Is.False, "a /spawn helper made from a gamebot row");
            Assert.That(BotWeaponStats.StowsStrayOffhand(false, false, true), Is.False, "a /spawn helper");
            Assert.That(BotWeaponStats.StowsStrayOffhand(false, false, false), Is.False, "a /bot companion");
        });
        string bot = File.ReadAllText(Path.Combine(Source("bots"), "GameBot.cs"));
        Assert.That(bot, Does.Contain("if (!BotWeaponStats.StowsStrayOffhand(IsAutonomousWorldBot, IsHiredCompanion, IsTemporaryGroupHelper) || CharacterClass == null)"),
            "the stow step asks it first");
    }

    [Test]
    public void The_slot_rule_and_the_repair_are_wired()
    {
        string bots = Source("bots");
        string stats = File.ReadAllText(Path.Combine(bots, "BotWeaponStats.cs"));
        string bot = File.ReadAllText(Path.Combine(bots, "GameBot.cs"));
        Assert.That(stats, Does.Contain("if (OffhandWeaponUnusable(bot.CharacterClass?.CanUseLefthandedWeapon, slot)) return false;"),
            "FitsConfiguredSlot refuses the left hand (loot, upgrades and the economy's equip all ask it)");
        int ensure = bot.IndexOf("private bool EnsureConfiguredMeleeOffhand()", System.StringComparison.Ordinal);
        Assert.That(ensure, Is.GreaterThan(0));
        Assert.That(bot.IndexOf("if (StowStrayOffhandWeapon())", ensure, System.StringComparison.Ordinal),
            Is.GreaterThan(ensure).And.LessThan(ensure + 200), "a held stray is stowed on the bot's weapon check");
    }

    private static string Source(string folder)
    {
        string dir = TestContext.CurrentContext.TestDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "GameServer", folder)))
            dir = Path.GetDirectoryName(dir);
        Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
        return Path.Combine(dir, "GameServer", folder);
    }
}
