using System.IO;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.GS.Keeps;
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

        // AddEligible(realmless, keepGuard, lord, enemyRealm, doorFight, periodImmune)
        [Test]
        public void AnEnemyKeepGuardIsAnAddOnlyDuringADoorFightAndNeverTheLord() => Assert.Multiple(() =>
        {
            Assert.That(KeepDoorGuardControl.AddEligible(false, true, false, true, true, false), Is.True, "enemy guard, door fight");
            Assert.That(KeepDoorGuardControl.AddEligible(false, true, false, true, false, false), Is.False, "no door fight");
            Assert.That(KeepDoorGuardControl.AddEligible(false, true, true, true, true, false), Is.False, "the lord");
            Assert.That(KeepDoorGuardControl.AddEligible(false, true, false, false, true, false), Is.False, "an own-realm guard");
            Assert.That(KeepDoorGuardControl.AddEligible(false, false, false, true, true, false), Is.False,
                "an enemy NPC that is not a keep guard (a player's pet, a gamebot)");
            Assert.That(KeepDoorGuardControl.AddEligible(false, true, false, true, true, true), Is.False,
                "under the period immunity");
        });

        [Test]
        public void RealmlessAddsAreUnchanged() => Assert.Multiple(() =>
        {
            Assert.That(KeepDoorGuardControl.AddEligible(true, false, false, true, false, false), Is.True, "a monster, no door");
            Assert.That(KeepDoorGuardControl.AddEligible(true, false, false, true, true, false), Is.True, "a monster at a door");
            Assert.That(KeepDoorGuardControl.AddEligible(true, true, false, true, false, false), Is.True,
                "a neutral battleground keep's guard, as before");
            Assert.That(KeepDoorGuardControl.AddEligible(true, false, false, true, true, true), Is.True,
                "the period timer is never read for a realm-less add");
        });

        [Test]
        public void ThePeriodImmunityRunsSixtySecondsFromWhenTheControlWoreOff() => Assert.Multiple(() =>
        {
            Assert.That(KeepDoorGuardControl.PeriodImmunityMilliseconds, Is.EqualTo(60_000));
            Assert.That(KeepDoorGuardControl.PeriodImmune(100_000, 100_000), Is.True, "just wore off");
            Assert.That(KeepDoorGuardControl.PeriodImmune(159_999, 100_000), Is.True, "59.999 s after");
            Assert.That(KeepDoorGuardControl.PeriodImmune(160_000, 100_000), Is.False, "60 s after");
        });

        [Test]
        public void AMezAStunAndARootStartTheTimerAndASnareDoesNot() => Assert.Multiple(() =>
        {
            Assert.That(KeepDoorGuardControl.EndsControl(eEffect.Mez, 0), Is.True);
            Assert.That(KeepDoorGuardControl.EndsControl(eEffect.Stun, 0), Is.True);
            Assert.That(KeepDoorGuardControl.EndsControl(eEffect.MovementSpeedDebuff, 99), Is.True, "a root");
            Assert.That(KeepDoorGuardControl.EndsControl(eEffect.MovementSpeedDebuff, 100), Is.True, "a full root");
            Assert.That(KeepDoorGuardControl.EndsControl(eEffect.MovementSpeedDebuff, 40), Is.False, "a snare");
            Assert.That(KeepDoorGuardControl.EndsControl(eEffect.MezImmunity, 0), Is.False);
        });

        private static GameKeepGuard Guard(eRealm realm, bool lord = false)
        {
            var guard = (GameKeepGuard)RuntimeHelpers.GetUninitializedObject(lord ? typeof(GuardLord) : typeof(GuardFighter));
            guard.ObjectState = GameObject.eObjectState.Inactive;   // not in a world: no client update when the realm is set
            guard.Realm = realm;
            return guard;
        }

        private static GameBot Bot(eRealm realm)
        {
            var bot = (GameBot)RuntimeHelpers.GetUninitializedObject(typeof(GameBot));
            bot.ObjectState = GameObject.eObjectState.Inactive;
            bot.Realm = realm;
            return bot;
        }

        [Test]
        public void TheTimerRefusesAGuardWhileItRunsAndAllowsItAfter()
        {
            // The filter every door-fight path calls (add control, Bard mez, Shaman root), with its own timer table.
            var times = new KeepDoorGuardControl.ControlEndTimes(_ => true);
            GameBot bot = Bot(eRealm.Albion);
            GameKeepGuard guard = Guard(eRealm.Midgard);
            Assert.Multiple(() =>
            {
                Assert.That(KeepDoorGuardControl.AddEligible(bot, guard, true, 10_000, times), Is.True, "never controlled");
                times.NoteEnded(guard, 10_000);
                Assert.That(KeepDoorGuardControl.AddEligible(bot, guard, true, 10_000, times), Is.False, "it just wore off");
                Assert.That(KeepDoorGuardControl.AddEligible(bot, guard, true, 69_999, times), Is.False, "the timer runs");
                Assert.That(KeepDoorGuardControl.AddEligible(bot, guard, true, 70_000, times), Is.True, "60 s after");
                Assert.That(times.Count, Is.Zero, "an expired entry is dropped when read");
                Assert.That(KeepDoorGuardControl.AddEligible(bot, guard, false, 70_000, times), Is.False, "no door fight");
            });
        }

        [Test]
        public void AGuardUnderControlNowIsRefused()
        {
            var times = new KeepDoorGuardControl.ControlEndTimes(_ => true);
            GameBot bot = Bot(eRealm.Albion);
            GameKeepGuard mezzed = Guard(eRealm.Hibernia);
            mezzed.IsMezzed = true;
            GameKeepGuard stunned = Guard(eRealm.Hibernia);
            stunned.IsStunned = true;
            Assert.Multiple(() =>
            {
                Assert.That(KeepDoorGuardControl.AddEligible(bot, mezzed, true, 0, times), Is.False, "mezzed now");
                Assert.That(KeepDoorGuardControl.AddEligible(bot, stunned, true, 0, times), Is.False, "stunned now");
            });
        }

        [Test]
        public void TheTimerNeverTouchesOwnRealmGuardsOrTheLordOrRealmlessAdds()
        {
            var times = new KeepDoorGuardControl.ControlEndTimes(_ => true);
            GameBot bot = Bot(eRealm.Albion);
            GameKeepGuard own = Guard(eRealm.Albion);
            GameKeepGuard lord = Guard(eRealm.Midgard, lord: true);
            GameKeepGuard neutral = Guard(eRealm.None);
            times.NoteEnded(neutral, 0);
            Assert.Multiple(() =>
            {
                Assert.That(KeepDoorGuardControl.AddEligible(bot, own, true, 0, times), Is.False);
                Assert.That(KeepDoorGuardControl.AddEligible(bot, lord, true, 0, times), Is.False);
                Assert.That(KeepDoorGuardControl.AddEligible(bot, neutral, true, 0, times), Is.True,
                    "a realm-less battleground guard stays on today's rule");
            });
        }

        [Test]
        public void TheTimerTableStaysBounded()
        {
            var dead = new System.Collections.Generic.HashSet<GameLiving>();
            var times = new KeepDoorGuardControl.ControlEndTimes(living => !dead.Contains(living));
            var first = Guard(eRealm.Midgard);
            times.NoteEnded(first, 0);
            dead.Add(first);
            for (int i = 1; i < KeepDoorGuardControl.ControlEndTimes.PruneFrom; i++)
                times.NoteEnded(Guard(eRealm.Midgard), 1_000);
            times.NoteEnded(Guard(eRealm.Midgard), 1_000);   // a prune runs: the dead guard goes
            Assert.That(times.Immune(first, 1_000), Is.False, "a dead guard's entry is dropped");
            times.Prune(61_000);
            Assert.That(times.Count, Is.Zero, "every entry past its 60 s is dropped");
            for (int i = 0; i < KeepDoorGuardControl.ControlEndTimes.Capacity + 50; i++)
                times.NoteEnded(Guard(eRealm.Midgard), 100_000 + i);
            Assert.That(times.Count, Is.LessThanOrEqualTo(KeepDoorGuardControl.ControlEndTimes.Capacity), "capped");
        }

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
        public void HeldNeedsAMezzedEnemyGuardABotAttackerAndALiveDoorFight()
        {
            GameBot bot = Bot(eRealm.Albion);
            GameKeepGuard guard = Guard(eRealm.Midgard);
            guard.IsMezzed = true;
            GameKeepGuard own = Guard(eRealm.Albion);
            own.IsMezzed = true;
            GameKeepGuard lord = Guard(eRealm.Midgard, lord: true);
            lord.IsMezzed = true;
            GameKeepGuard awake = Guard(eRealm.Midgard);
            var monster = (GameNPC)RuntimeHelpers.GetUninitializedObject(typeof(GameNPC));
            Assert.Multiple(() =>
            {
                Assert.That(KeepDoorGuardControl.Held(bot, guard, _ => true), Is.True);
                Assert.That(KeepDoorGuardControl.Held(bot, guard, _ => false), Is.False, "the door fight is over");
                Assert.That(KeepDoorGuardControl.Held(bot, awake, _ => true), Is.False, "not mezzed");
                Assert.That(KeepDoorGuardControl.Held(bot, lord, _ => true), Is.False, "the lord");
                Assert.That(KeepDoorGuardControl.Held(bot, own, _ => true), Is.False, "an own-realm guard");
                Assert.That(KeepDoorGuardControl.Held(monster, guard, _ => true), Is.False, "not a bot nor a bot's pet");
                Assert.That(KeepDoorGuardControl.InDoorFight(bot), Is.False, "a bot without a group is in no door fight");
            });
        }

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
                // Each path's filter carries the time, so the period timer is read on every path.
                Assert.That(adds, Does.Contain("KeepDoorGuardControl.AddEligible(bot, npc, doorFight, now)"));
                Assert.That(bard, Does.Contain("KeepDoorGuardControl.AddEligible(bard, npc, doorFight, now)"));
                Assert.That(shaman, Does.Contain("KeepDoorGuardControl.AddEligible(shaman, npc, doorFight, now)"));
                foreach (string path in new[] { adds, bard, shaman })
                {
                    Assert.That(path, Does.Contain("bool doorFight = KeepDoorGuardControl.InDoorFight("));
                    Assert.That(path, Does.Contain("doorFight && KeepDoorGuardControl.OnDoor("), "the door is the group's fight");
                    Assert.That(path, Does.Not.Contain("npc.Realm == eRealm.None"), "the old realm-less-only filter");
                }
                Assert.That(adds, Does.Contain("!(doorFight && target is DOL.GS.Keeps.GameKeepDoor)"),
                    "an area mez is not refused for reaching the door");
                Assert.That(rules, Does.Contain("if (target is GameKeepGuard guard) return KeepDoorGuardControl.Held(attacker, guard);"));
                string effects = File.ReadAllText(Path.Combine(dir, "GameServer", "ECS-Components", "EffectListComponent.cs"));
                Assert.That(effects, Does.Contain("KeepDoorGuardControl.NoteEffectEnded(effect);"),
                    "an ending mez, stun or root starts the guard's timer");
            });
        }
    }
}
