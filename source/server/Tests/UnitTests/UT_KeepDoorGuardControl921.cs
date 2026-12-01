using System.IO;
using DOL.AI.Brain;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #921 step 2: bot groups crowd-control enemy keep guards while on a closed door (KeepDoorGuardControl). Pure rules,
    /// plus pins on the wiring: the three add-control filters, the door as the group's fight, and the server rules' gate.
    /// </summary>
    [TestFixture]
    public sealed class UT_KeepDoorGuardControl921
    {
        // DoorFightHolds(enemyDoor, attackable, closed, standing, hitting, crewsRam)
        [Test]
        public void ADoorFightIsAClosedStandingEnemyDoorThatAGroupmateIsHittingOrRamming() => Assert.Multiple(() =>
        {
            Assert.That(KeepDoorGuardControl.DoorFightHolds(true, true, true, true, true, false), Is.True, "hitting it");
            Assert.That(KeepDoorGuardControl.DoorFightHolds(true, true, true, true, false, true), Is.True, "crewing a ram on it");
            Assert.That(KeepDoorGuardControl.DoorFightHolds(true, true, false, true, true, true), Is.False, "an open door");
            Assert.That(KeepDoorGuardControl.DoorFightHolds(true, true, true, false, true, true), Is.False, "a broken door");
            Assert.That(KeepDoorGuardControl.DoorFightHolds(true, true, true, true, false, false), Is.False, "nobody on it");
            Assert.That(KeepDoorGuardControl.DoorFightHolds(false, true, true, true, true, true), Is.False, "an own-realm door");
            Assert.That(KeepDoorGuardControl.DoorFightHolds(true, false, true, true, true, true), Is.False,
                "a door that cannot be attacked (a postern)");
        });

        // AddEligible(realmless, keepGuard, lord, enemyRealm, doorFight)
        [Test]
        public void AnEnemyKeepGuardIsAnAddOnlyDuringADoorFightAndNeverTheLord() => Assert.Multiple(() =>
        {
            Assert.That(KeepDoorGuardControl.AddEligible(false, true, false, true, true), Is.True, "enemy guard, door fight");
            Assert.That(KeepDoorGuardControl.AddEligible(false, true, false, true, false), Is.False, "no door fight");
            Assert.That(KeepDoorGuardControl.AddEligible(false, true, true, true, true), Is.False, "the lord");
            Assert.That(KeepDoorGuardControl.AddEligible(false, true, false, false, true), Is.False, "an own-realm guard");
            Assert.That(KeepDoorGuardControl.AddEligible(false, false, false, true, true), Is.False,
                "an enemy NPC that is not a keep guard (a player's pet, a gamebot)");
        });

        [Test]
        public void RealmlessAddsAreUnchanged() => Assert.Multiple(() =>
        {
            Assert.That(KeepDoorGuardControl.AddEligible(true, false, false, true, false), Is.True, "a monster, no door");
            Assert.That(KeepDoorGuardControl.AddEligible(true, false, false, true, true), Is.True, "a monster at a door");
            Assert.That(KeepDoorGuardControl.AddEligible(true, true, false, true, false), Is.True,
                "a neutral battleground keep's guard, as before");
        });

        [Test]
        public void AnImmuneGuardIsNotCrowdControlled() => Assert.Multiple(() =>
        {
            bool eligible = KeepDoorGuardControl.AddEligible(false, true, false, true, true);
            Assert.That(eligible, Is.True);
            // The server's guard immunity (ImmunityEffectSpellHandler) shows as MezImmunity / StunImmunity on the guard.
            Assert.That(BotBrain.RefusesAddControl(false, true, true, false, true), Is.True, "mez on a mez-immune guard");
            Assert.That(BotBrain.RefusesAddControl(false, false, false, true, true), Is.True, "stun on a stun-immune guard");
            Assert.That(BotBrain.RefusesAddControl(false, true, false, false, true), Is.False, "a guard without immunity");
        });

        // MezzedGuardHeld(keepGuard, lord, enemyRealm, mezzed, attackerIsBot, playerAttacksIt, doorFight)
        [Test]
        public void AMezzedGuardIsHeldWhileTheDoorFightHoldsAndNotAfter() => Assert.Multiple(() =>
        {
            Assert.That(KeepDoorGuardControl.MezzedGuardHeld(true, false, true, true, true, false, true), Is.True);
            Assert.That(KeepDoorGuardControl.MezzedGuardHeld(true, false, true, true, true, false, false), Is.False,
                "the door fight is over");
            Assert.That(KeepDoorGuardControl.MezzedGuardHeld(true, false, true, false, true, false, true), Is.False, "not mezzed");
            Assert.That(KeepDoorGuardControl.MezzedGuardHeld(true, true, true, true, true, false, true), Is.False, "the lord");
            Assert.That(KeepDoorGuardControl.MezzedGuardHeld(true, false, true, true, false, false, true), Is.False,
                "a real player decides for himself");
            Assert.That(KeepDoorGuardControl.MezzedGuardHeld(true, false, true, true, true, true, true), Is.False,
                "the companion's player is attacking that guard");
            Assert.That(KeepDoorGuardControl.MezzedGuardHeld(false, false, true, true, true, false, true), Is.False,
                "not a keep guard (players and gamebots keep their own rule)");
        });

        [Test]
        public void TheAddControlPathsAndTheServerRulesUseTheDoorRule()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Dawn of Light.sln")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "repository root");
            string bots = Path.Combine(dir, "GameServer", "bots");
            string Read(string name) => File.ReadAllText(Path.Combine(bots, name)).Replace("\r\n", "\n");
            string adds = Read("BotBrain.PveAddControl.cs");
            string bard = Read("BotBrain.BardPveCrowdControl.cs");
            string shaman = Read("BotBrain.ShamanPveRoot.cs");
            string rules = Read("BotPvpCrowdControl.cs");
            Assert.Multiple(() =>
            {
                Assert.That(adds, Does.Contain("KeepDoorGuardControl.AddEligible(bot, npc, doorFight)"));
                Assert.That(bard, Does.Contain("KeepDoorGuardControl.AddEligible(bard, npc, doorFight)"));
                Assert.That(shaman, Does.Contain("KeepDoorGuardControl.AddEligible(shaman, npc, doorFight)"));
                foreach (string path in new[] { adds, bard, shaman })
                {
                    Assert.That(path, Does.Contain("bool doorFight = KeepDoorGuardControl.InDoorFight("));
                    Assert.That(path, Does.Contain("doorFight && KeepDoorGuardControl.OnDoor("), "the door is the group's fight");
                    Assert.That(path, Does.Not.Contain("npc.Realm == eRealm.None"), "the old realm-less-only filter");
                }
                Assert.That(adds, Does.Contain("!(doorFight && target is DOL.GS.Keeps.GameKeepDoor)"),
                    "an area mez is not refused for reaching the door");
                Assert.That(rules, Does.Contain("if (target is GameKeepGuard guard) return KeepDoorGuardControl.Held(attacker, guard);"));
            });
        }
    }
}
