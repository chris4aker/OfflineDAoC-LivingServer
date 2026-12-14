using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DAoCLivingServer.Shared;
using DOL.AI.Brain;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1072 (part of #1071): the class kit tags and the pure read of a group's build (RvrEnemyBuild). Tests only: nothing
    /// here has been seen in a PC log, and nothing in the game decides from the read yet. Pure: combatants are plain
    /// records, no game world. The thresholds are design values (as proposed on #1072) until the owner answers; they are
    /// pinned here so a change to one is a deliberate one. The make-ups are the period's
    /// (docs/rvr-audit-1.2.3/reference.md 2.1 and 2.2).
    /// </summary>
    [TestFixture]
    public class UT_RvrEnemyBuild
    {
        private static long _nextKey = 7_200_000_000;

        private static RvrCombatant Head(eCharacterClass characterClass, eRealm realm = eRealm.None, bool attacking = false,
            bool targetsGroup = false) => new()
        {
            Key = ++_nextKey, Realm = realm == eRealm.None ? RealmOf(characterClass) : realm, Class = characterClass,
            Role = RvrRoles.For(characterClass), Level = 50, Attacking = attacking, TargetsGroup = targetsGroup,
        };

        private static RvrCombatant Pet(eRealm realm) =>
            new() { Key = ++_nextKey, Realm = realm, Role = RvrRole.Pet, IsPet = true, Level = 44 };

        private static eRealm RealmOf(eCharacterClass characterClass) =>
            EraBuildCatalog.Default.GetClass((int)characterClass)?.Realm switch
            {
                "Albion" => eRealm.Albion,
                "Midgard" => eRealm.Midgard,
                "Hibernia" => eRealm.Hibernia,
                _ => eRealm.Albion,
            };

        private static List<RvrCombatant> Group(params eCharacterClass[] classes) => classes.Select(c => Head(c)).ToList();

        private static RvrBuildSeen Seen(int ourHeads = 8) => new() { OurHeads = ourHeads };

        private static ImmutableHashSet<long> Keys(params RvrCombatant[] heads) => heads.Select(head => head.Key).ToImmutableHashSet();

        // reference.md 2.2
        private static List<RvrCombatant> HiberniaTankFotm() => Group(eCharacterClass.Bard, eCharacterClass.Bard,
            eCharacterClass.Druid, eCharacterClass.Druid, eCharacterClass.Blademaster, eCharacterClass.Blademaster,
            eCharacterClass.Hero, eCharacterClass.Hero);

        private static List<RvrCombatant> AlbionSkeleton() => Group(eCharacterClass.Cleric, eCharacterClass.Cleric,
            eCharacterClass.Sorcerer, eCharacterClass.Theurgist, eCharacterClass.Paladin, eCharacterClass.Minstrel,
            eCharacterClass.Mercenary, eCharacterClass.Mercenary);

        private static List<RvrCombatant> EnchanterGroup(int enchanters) => Group(new[]
            {
                eCharacterClass.Hero, eCharacterClass.Druid, eCharacterClass.Druid, eCharacterClass.Bard,
            }.Concat(Enumerable.Repeat(eCharacterClass.Enchanter, enchanters)).ToArray());

        // ---- the tag table ------------------------------------------------------------------------------------------------

        [Test]
        public void Every_class_the_bots_play_has_tags_and_class_63_has_none()
        {
            var eraClasses = EraBuildCatalog.Default.Classes.Select(c => (eCharacterClass)c.ClassId).ToHashSet();
            Assert.Multiple(() =>
            {
                Assert.That(eraClasses, Has.Count.EqualTo(39), "classic and Shrouded Isles");
                Assert.That(RvrClassKit.Table.Keys, Is.EquivalentTo(eraClasses), "one row per class the bots play, and no other");
                foreach (eCharacterClass characterClass in eraClasses)
                    Assert.That(RvrClassKit.For(characterClass), Is.Not.EqualTo(RvrKitTag.None), characterClass.ToString());
                Assert.That(RvrClassKit.Table.ContainsKey(eCharacterClass.Sluaghbinder), Is.False, "bots never play class 63");
                Assert.That(RvrClassKit.For(eCharacterClass.Sluaghbinder), Is.EqualTo(RvrKitTag.None));
                Assert.That(RvrClassKit.Table.Keys.All(c => BotCustomClassRule.BotsMayPlay((int)c)), Is.True);
            });
        }

        [Test]
        public void The_three_realms_are_tagged_alike()
        {
            // Each realm has its main healer, its singer, its assassin, its archer, its hybrid support and a shield tank.
            foreach (string realm in EraBuildCatalog.RealmNames)
            {
                RvrKitTag[] tags = EraBuildCatalog.Default.Classes.Where(c => c.Realm == realm)
                    .Select(c => RvrClassKit.For((eCharacterClass)c.ClassId)).ToArray();
                Assert.Multiple(() =>
                {
                    Assert.That(tags.Count(t => t == RvrKitTag.MainHealer), Is.EqualTo(1), realm + " main healer");
                    Assert.That(tags.Count(t => (t & RvrKitTag.Singer) != 0), Is.EqualTo(1), realm + " singer");
                    Assert.That(tags.Count(t => t == RvrKitTag.Stealther), Is.EqualTo(1), realm + " assassin");
                    Assert.That(tags.Count(t => (t & RvrKitTag.Archer) != 0), Is.EqualTo(1), realm + " archer");
                    Assert.That(tags.Count(t => (t & RvrKitTag.Support) != 0), Is.EqualTo(1), realm + " hybrid support");
                    Assert.That(tags.Count(t => (t & RvrKitTag.ShieldTank) != 0), Is.GreaterThanOrEqualTo(1), realm + " shield tank");
                    Assert.That(tags.Count(t => (t & RvrKitTag.Nuker) != 0), Is.GreaterThanOrEqualTo(3), realm + " nukers");
                });
            }
        }

        [Test]
        public void A_bomber_is_a_class_whose_heaviest_era_build_is_its_point_blank_build()
        {
            foreach (EraClass eraClass in EraBuildCatalog.Default.Classes)
            {
                var characterClass = (eCharacterClass)eraClass.ClassId;
                bool heaviestIsBomb = eraClass.Builds.OrderByDescending(build => build.Weight).First().Role == RvrKeepFightWizards.IceRole;
                Assert.That((RvrClassKit.For(characterClass) & RvrKitTag.Bomber) != 0, Is.EqualTo(heaviestIsBomb), eraClass.Name);
            }
            Assert.Multiple(() =>
            {
                // #603's bombers; the Ice Wizard is a Wizard, and most Wizards are Fire (the Ice build weighs 0.15).
                Assert.That(RvrClassKit.Table.Where(pair => (pair.Value & RvrKitTag.Bomber) != 0).Select(pair => pair.Key),
                    Is.EquivalentTo(new[] { eCharacterClass.Eldritch, eCharacterClass.Enchanter, eCharacterClass.Mentalist, eCharacterClass.Spiritmaster }));
                Assert.That(RvrClassKit.For(eCharacterClass.Wizard), Is.EqualTo(RvrKitTag.Nuker));
            });
        }

        [Test]
        public void The_other_tags_match_the_servers_own_class_lists_and_era_builds()
        {
            foreach (EraClass eraClass in EraBuildCatalog.Default.Classes)
            {
                var characterClass = (eCharacterClass)eraClass.ClassId;
                RvrKitTag tags = RvrClassKit.For(characterClass);
                RvrRole role = RvrRoles.For(characterClass);
                double slam = eraClass.Builds.Where(build => build.Level("Shields") >= 42).Sum(build => build.Weight);
                double rangedDamage = eraClass.Builds.Where(build => build.Role == "assist-dd").Sum(build => build.Weight);
                bool bomber = (tags & RvrKitTag.Bomber) != 0;
                string name = eraClass.Name;
                Assert.Multiple(() =>
                {
                    Assert.That((tags & RvrKitTag.MainHealer) != 0, Is.EqualTo(role == RvrRole.Healer), name + " main healer");
                    Assert.That((tags & RvrKitTag.Archer) != 0, Is.EqualTo(BotRangedCombat.IsDedicatedArcher(characterClass)), name + " archer");
                    Assert.That((tags & RvrKitTag.Stealther) != 0, Is.EqualTo(RvrStealthOpener.IsCampingStealther(characterClass)), name + " stealther");
                    Assert.That((tags & RvrKitTag.Singer) != 0, Is.EqualTo(BotBrain.IsClassicSongClass(characterClass)), name + " singer");
                    Assert.That((tags & RvrKitTag.PetClass) != 0, Is.EqualTo(AutonomousRvrPetCap.IsPetClass(characterClass)), name + " pet class");
                    Assert.That((tags & RvrKitTag.ShieldTank) != 0, Is.EqualTo(role == RvrRole.Tank && slam >= 0.5), name + " shield tank");
                    Assert.That((tags & RvrKitTag.Nuker) != 0, Is.EqualTo(role == RvrRole.Caster && !(bomber && rangedDamage < 1.0 / 3)), name + " nuker");
                    Assert.That((tags & RvrKitTag.Melee) != 0, Is.EqualTo(role is RvrRole.Tank or RvrRole.Melee ||
                        characterClass is eCharacterClass.Friar or eCharacterClass.Skald), name + " melee");
                    Assert.That((tags & RvrKitTag.Support) != 0, Is.EqualTo(characterClass is eCharacterClass.Friar or
                        eCharacterClass.Shaman or eCharacterClass.Warden), name + " support");
                });
            }
        }

        [Test]
        public void A_head_without_a_row_is_tagged_from_its_role_and_a_pet_has_no_tags()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrClassKit.Of(Head(eCharacterClass.Sluaghbinder, eRealm.Hibernia)), Is.EqualTo(RvrKitTag.Melee),
                    "a player's class 63 is still a head");
                Assert.That(RvrClassKit.Of(Head(eCharacterClass.Heretic, eRealm.Albion)), Is.EqualTo(RvrKitTag.Nuker));
                Assert.That(RvrClassKit.OfRole(RvrRole.Archer), Is.EqualTo(RvrKitTag.Archer | RvrKitTag.Stealther));
                Assert.That(RvrClassKit.OfRole(RvrRole.Healer), Is.EqualTo(RvrKitTag.MainHealer));
                Assert.That(RvrClassKit.OfRole(RvrRole.Unknown), Is.EqualTo(RvrKitTag.None));
                Assert.That(RvrClassKit.Of(Pet(eRealm.Albion)), Is.EqualTo(RvrKitTag.None));
                Assert.That(RvrClassKit.Of(null), Is.EqualTo(RvrKitTag.None));
            });
        }

        // ---- the thresholds are pinned ------------------------------------------------------------------------------------

        [Test]
        public void The_design_values_are_the_ones_proposed_on_the_issue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrEnemyBuild.ZergHeads, Is.EqualTo(8));
                Assert.That(RvrEnemyBuild.ZergRatioPercent, Is.EqualTo(150));
                Assert.That(RvrEnemyBuild.ZergRatioMinHeads, Is.EqualTo(5), "owner answer 4B");
                Assert.That(RvrEnemyBuild.StealthGroupStealthers, Is.EqualTo(3));
                Assert.That(RvrEnemyBuild.StealthGroupPercent, Is.EqualTo(60));
                Assert.That(RvrEnemyBuild.SeenMilliseconds, Is.EqualTo(30_000));
                Assert.That(RvrEnemyBuild.BombGroupBombers, Is.EqualTo(2));
                Assert.That(RvrEnemyBuild.BombGroupBombers, Is.EqualTo(RvrBombPlan.MinimumBombers), "owner answer 53A's line");
                Assert.That(RvrEnemyBuild.TankTrainHeads, Is.EqualTo(4));
                Assert.That(RvrEnemyBuild.TankTrainMeleePercent, Is.EqualTo(60));
                Assert.That(RvrEnemyBuild.TankTrainHealers, Is.EqualTo(1));
                Assert.That(RvrEnemyBuild.RangedCastersPercent, Is.EqualTo(50));
                Assert.That(RvrEnemyBuild.RangedCastersMaxMelee, Is.EqualTo(1));
                Assert.That(RvrEnemyBuild.LongBoltRange, Is.EqualTo(1_500));
                Assert.That(RvrEnemyBuild.MediumConfidenceHeads, Is.EqualTo(4));
                Assert.That(RvrEnemyBuild.HighConfidenceHeads, Is.EqualTo(8));
                Assert.That(RvrEnemyBuild.LogGapMilliseconds, Is.EqualTo(2_000));
                Assert.That(RvrEnemyBuild.Precedence, Is.EqualTo(new[]
                {
                    RvrGroupBuild.Zerg, RvrGroupBuild.BombGroup, RvrGroupBuild.TankTrain, RvrGroupBuild.StealthGroup,
                    RvrGroupBuild.RangedCasters,
                }), "owner answer 2B");
            });
        }

        // ---- the period make-ups (reference.md 2.2) -----------------------------------------------------------------------

        [Test]
        public void The_Hibernian_tank_fotm_reads_as_a_tank_train()
        {
            RvrBuildRead read = RvrEnemyBuild.Read(HiberniaTankFotm(), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.TankTrain));
                Assert.That(read.Confidence, Is.EqualTo(RvrBuildConfidence.High), "the whole eight is in view");
                Assert.That(read.Counts.Heads, Is.EqualTo(8));
                Assert.That(read.Counts.Healers, Is.EqualTo(2));
                Assert.That(read.Counts.Melee, Is.EqualTo(4), "four of the six who are not main healers");
                Assert.That(read.Counts.ShieldTanks, Is.EqualTo(2));
                Assert.That(read.Counts.Singers, Is.EqualTo(2));
                Assert.That(read.Matches, Is.EqualTo(new[] { RvrGroupBuild.TankTrain }));
                Assert.That(read.Reason, Is.EqualTo("melee 4 of 6 healers 2"));
            });
        }

        [Test]
        public void Midgards_healers_a_shaman_and_the_rest_tanks_reads_as_a_tank_train()
        {
            RvrBuildRead three = RvrEnemyBuild.Read(Group(eCharacterClass.Healer, eCharacterClass.Healer, eCharacterClass.Healer,
                eCharacterClass.Shaman, eCharacterClass.Savage, eCharacterClass.Savage, eCharacterClass.Berserker,
                eCharacterClass.Warrior), Seen());
            RvrBuildRead guild = RvrEnemyBuild.Read(Group(eCharacterClass.Healer, eCharacterClass.Healer, eCharacterClass.Shaman,
                eCharacterClass.Runemaster, eCharacterClass.Skald, eCharacterClass.Savage, eCharacterClass.Berserker,
                eCharacterClass.Warrior), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(three.Build, Is.EqualTo(RvrGroupBuild.TankTrain));
                Assert.That(three.Counts.Melee, Is.EqualTo(4));
                Assert.That(three.Counts.Support, Is.EqualTo(1), "the Shaman");
                Assert.That(guild.Build, Is.EqualTo(RvrGroupBuild.TankTrain), "the Skald swings too: four of six");
            });
        }

        [TestCase(3)]
        [TestCase(4)]
        public void Enchanters_behind_a_slam_tank_read_as_a_bomb_group(int enchanters)
        {
            RvrBuildRead read = RvrEnemyBuild.Read(EnchanterGroup(enchanters), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.BombGroup));
                Assert.That(read.Counts.Bombers, Is.EqualTo(enchanters));
                Assert.That(read.Counts.PetClasses, Is.EqualTo(enchanters));
                Assert.That(read.Counts.Ranged, Is.Zero, "a Mana Enchanter fights at point blank");
                Assert.That(read.Matches, Is.EqualTo(new[] { RvrGroupBuild.BombGroup }));
                Assert.That(read.Reason, Is.EqualTo($"bombers {enchanters}"));
            });
        }

        [Test]
        public void The_popular_Hibernian_group_with_two_point_blank_casters_reads_as_a_bomb_group()
        {
            RvrBuildRead read = RvrEnemyBuild.Read(Group(eCharacterClass.Druid, eCharacterClass.Druid, eCharacterClass.Bard,
                eCharacterClass.Warden, eCharacterClass.Eldritch, eCharacterClass.Mentalist, eCharacterClass.Hero,
                eCharacterClass.Blademaster), Seen());
            Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.BombGroup));
        }

        [Test]
        public void The_Albion_skeleton_reads_as_balanced()
        {
            RvrBuildRead read = RvrEnemyBuild.Read(AlbionSkeleton(), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.Balanced));
                Assert.That(read.Confidence, Is.EqualTo(RvrBuildConfidence.High));
                Assert.That(read.Matches, Is.Empty);
                Assert.That(read.Reason, Is.EqualTo("no rule matched"));
                Assert.That(read.Counts.Melee, Is.EqualTo(3), "three of the six who are not main healers: under 60%");
                Assert.That(read.Counts.Ranged, Is.EqualTo(2));
                Assert.That(read.Also, Is.EqualTo("-"));
            });
        }

        [Test]
        public void A_pug_reads_as_balanced()
        {
            // "three tanks, one healer, no speed" (reference.md 2.2), and whoever else was there.
            RvrBuildRead read = RvrEnemyBuild.Read(Group(eCharacterClass.Armsman, eCharacterClass.Paladin, eCharacterClass.Mercenary,
                eCharacterClass.Cleric, eCharacterClass.Wizard, eCharacterClass.Cabalist, eCharacterClass.Scout,
                eCharacterClass.Infiltrator), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.Balanced));
                Assert.That(read.Counts.Stealthers, Is.EqualTo(2), "two of eight is no stealth group");
                Assert.That(read.Counts.Singers, Is.Zero);
            });
        }

        [Test]
        public void An_Albion_caster_group_reads_as_ranged_casters()
        {
            List<RvrCombatant> group = Group(eCharacterClass.Cleric, eCharacterClass.Cleric, eCharacterClass.Sorcerer,
                eCharacterClass.Wizard, eCharacterClass.Wizard, eCharacterClass.Theurgist, eCharacterClass.Cabalist,
                eCharacterClass.Paladin);
            RvrBuildRead read = RvrEnemyBuild.Read(group, Seen());
            Assert.Multiple(() =>
            {
                Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.RangedCasters));
                Assert.That(read.Counts.Ranged, Is.EqualTo(5));
                Assert.That(read.Reason, Is.EqualTo("ranged 5 of 8 melee 1"));
            });
            // A second tank or melee head makes it a hybrid: "at most one tank".
            group[0] = Head(eCharacterClass.Mercenary);
            Assert.That(RvrEnemyBuild.Read(group, Seen()).Build, Is.EqualTo(RvrGroupBuild.Balanced));
        }

        [Test]
        public void Archers_count_as_fighting_from_range()
        {
            // Two Scouts, a Wizard and a Cleric: three of four at range, and only two stealth-class heads of four.
            RvrBuildRead read = RvrEnemyBuild.Read(Group(eCharacterClass.Scout, eCharacterClass.Scout, eCharacterClass.Wizard,
                eCharacterClass.Cleric), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.RangedCasters));
                Assert.That(read.Counts.Archers, Is.EqualTo(2));
                Assert.That(read.Counts.Ranged, Is.EqualTo(3));
            });
        }

        // ---- every rule at its edge -----------------------------------------------------------------------------------------

        [Test]
        public void A_zerg_is_more_than_eight_heads_or_one_and_a_half_times_ours()
        {
            List<RvrCombatant> nine = AlbionSkeleton();
            nine.Add(Head(eCharacterClass.Friar));
            List<RvrCombatant> six = AlbionSkeleton().Take(6).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(RvrEnemyBuild.Read(AlbionSkeleton(), Seen(8)).Build, Is.EqualTo(RvrGroupBuild.Balanced), "eight against eight");
                RvrBuildRead big = RvrEnemyBuild.Read(nine, Seen(8));
                Assert.That(big.Build, Is.EqualTo(RvrGroupBuild.Zerg));
                Assert.That(big.Reason, Is.EqualTo("heads 9 over 8"));
                Assert.That(big.Confidence, Is.EqualTo(RvrBuildConfidence.High));
                RvrBuildRead outnumbered = RvrEnemyBuild.Read(six, Seen(4));
                Assert.That(outnumbered.Build, Is.EqualTo(RvrGroupBuild.Zerg), "six to our four is 1.5x");
                Assert.That(outnumbered.Reason, Is.EqualTo("heads 6 to our 4"));
                Assert.That(outnumbered.Confidence, Is.EqualTo(RvrBuildConfidence.Medium));
                Assert.That(RvrEnemyBuild.Read(six, Seen(5)).Build, Is.Not.EqualTo(RvrGroupBuild.Zerg), "six to our five is 1.2x");
                Assert.That(RvrEnemyBuild.Read(six, Seen(0)).Build, Is.Not.EqualTo(RvrGroupBuild.Zerg), "our size unknown: no ratio");
                Assert.That(RvrEnemyBuild.Read(six).Build, Is.Not.EqualTo(RvrGroupBuild.Zerg), "nothing seen passed: no ratio");
            });
        }

        [Test]
        public void A_bomb_group_needs_two_bombers()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrEnemyBuild.Read(EnchanterGroup(1), Seen()).Build, Is.Not.EqualTo(RvrGroupBuild.BombGroup));
                Assert.That(RvrEnemyBuild.Read(EnchanterGroup(2), Seen()).Build, Is.EqualTo(RvrGroupBuild.BombGroup));
                // Midgard and the Mentalist bomb the same way.
                Assert.That(RvrEnemyBuild.Read(Group(eCharacterClass.Healer, eCharacterClass.Healer, eCharacterClass.Shaman,
                    eCharacterClass.Spiritmaster, eCharacterClass.Spiritmaster, eCharacterClass.Warrior), Seen()).Build,
                    Is.EqualTo(RvrGroupBuild.BombGroup));
            });
        }

        [Test]
        public void A_tank_train_needs_four_heads_a_healer_and_sixty_percent_melee_among_the_rest()
        {
            RvrBuildRead Train(params eCharacterClass[] classes) => RvrEnemyBuild.Read(Group(classes), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(Train(eCharacterClass.Druid, eCharacterClass.Hero, eCharacterClass.Blademaster, eCharacterClass.Champion).Build,
                    Is.EqualTo(RvrGroupBuild.TankTrain), "four heads, three of three");
                Assert.That(Train(eCharacterClass.Druid, eCharacterClass.Hero, eCharacterClass.Blademaster).Build,
                    Is.EqualTo(RvrGroupBuild.Balanced), "three heads are no train");
                Assert.That(Train(eCharacterClass.Hero, eCharacterClass.Blademaster, eCharacterClass.Champion, eCharacterClass.Valewalker).Build,
                    Is.EqualTo(RvrGroupBuild.Balanced), "no healer, no train");
                // Five who are not main healers: three melee is exactly 60%, two is 40%.
                Assert.That(Train(eCharacterClass.Druid, eCharacterClass.Hero, eCharacterClass.Blademaster, eCharacterClass.Champion,
                    eCharacterClass.Bard, eCharacterClass.Warden).Build, Is.EqualTo(RvrGroupBuild.TankTrain));
                Assert.That(Train(eCharacterClass.Druid, eCharacterClass.Hero, eCharacterClass.Blademaster, eCharacterClass.Nightshade,
                    eCharacterClass.Bard, eCharacterClass.Warden).Build, Is.EqualTo(RvrGroupBuild.Balanced));
            });
        }

        [Test]
        public void A_stealth_group_is_three_stealthers_or_sixty_percent_of_the_seen_heads()
        {
            RvrBuildRead Stealth(params eCharacterClass[] classes) => RvrEnemyBuild.Read(Group(classes), Seen());
            Assert.Multiple(() =>
            {
                RvrBuildRead three = Stealth(eCharacterClass.Infiltrator, eCharacterClass.Infiltrator, eCharacterClass.Scout,
                    eCharacterClass.Cleric, eCharacterClass.Paladin, eCharacterClass.Mercenary, eCharacterClass.Wizard);
                Assert.That(three.Build, Is.EqualTo(RvrGroupBuild.StealthGroup), "three stealthers, whatever else is there");
                Assert.That(three.Reason, Is.EqualTo("stealthers 3"));
                Assert.That(Stealth(eCharacterClass.Nightshade, eCharacterClass.Ranger, eCharacterClass.Druid).Build,
                    Is.EqualTo(RvrGroupBuild.StealthGroup), "two of three is 67%");
                Assert.That(Stealth(eCharacterClass.Nightshade, eCharacterClass.Ranger, eCharacterClass.Druid, eCharacterClass.Hero).Build,
                    Is.Not.EqualTo(RvrGroupBuild.StealthGroup), "two of four is 50%");
                Assert.That(Stealth(eCharacterClass.Shadowblade, eCharacterClass.Shadowblade, eCharacterClass.Hunter,
                    eCharacterClass.Shadowblade, eCharacterClass.Hunter).Confidence, Is.EqualTo(RvrBuildConfidence.Medium));
            });
        }

        // ---- mixed groups and precedence ------------------------------------------------------------------------------------

        [Test]
        public void When_two_rules_match_the_first_in_the_precedence_order_wins_and_the_rest_are_listed()
        {
            // Four Eldritches bomb and nuke: a bomb group first.
            RvrBuildRead eldritches = RvrEnemyBuild.Read(Group(eCharacterClass.Eldritch, eCharacterClass.Eldritch, eCharacterClass.Eldritch,
                eCharacterClass.Eldritch, eCharacterClass.Druid, eCharacterClass.Druid, eCharacterClass.Bard, eCharacterClass.Hero), Seen());
            // Two Spiritmasters in a Midgard tank group.
            RvrBuildRead midgard = RvrEnemyBuild.Read(Group(eCharacterClass.Healer, eCharacterClass.Spiritmaster, eCharacterClass.Spiritmaster,
                eCharacterClass.Savage, eCharacterClass.Savage, eCharacterClass.Berserker, eCharacterClass.Warrior), Seen());
            // Ten heads, mostly tanks.
            RvrBuildRead zerg = RvrEnemyBuild.Read(HiberniaTankFotm().Concat(Group(eCharacterClass.Hero, eCharacterClass.Champion)), Seen());
            // Three assassins with two bombers.
            RvrBuildRead stealth = RvrEnemyBuild.Read(Group(eCharacterClass.Nightshade, eCharacterClass.Nightshade, eCharacterClass.Ranger,
                eCharacterClass.Enchanter, eCharacterClass.Enchanter, eCharacterClass.Druid), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(eldritches.Build, Is.EqualTo(RvrGroupBuild.BombGroup));
                Assert.That(eldritches.Matches, Is.EqualTo(new[] { RvrGroupBuild.BombGroup, RvrGroupBuild.RangedCasters }));
                Assert.That(eldritches.Also, Is.EqualTo("RangedCasters"));
                Assert.That(eldritches.Reason, Is.EqualTo("bombers 4"), "the reason is the winning rule's");
                Assert.That(midgard.Build, Is.EqualTo(RvrGroupBuild.BombGroup));
                Assert.That(midgard.Matches, Is.EqualTo(new[] { RvrGroupBuild.BombGroup, RvrGroupBuild.TankTrain }));
                Assert.That(zerg.Build, Is.EqualTo(RvrGroupBuild.Zerg));
                Assert.That(zerg.Matches, Is.EqualTo(new[] { RvrGroupBuild.Zerg, RvrGroupBuild.TankTrain }));
                Assert.That(stealth.Build, Is.EqualTo(RvrGroupBuild.BombGroup), "bomb before stealth (owner answer 2B)");
                Assert.That(stealth.Matches, Is.EqualTo(new[] { RvrGroupBuild.BombGroup, RvrGroupBuild.StealthGroup }));
                Assert.That(stealth.Also, Is.EqualTo("StealthGroup"));
            });
        }

        [Test]
        public void A_tank_train_with_remembered_stealthers_reads_as_a_tank_train()
        {
            // With the stealthers in view the two rules cannot both match within eight heads (three non-melee stealthers among
            // the non-healers need at least five melee for 60%, nine heads, a zerg), so they meet only when the stealthers were
            // seen and have gone from the board. In view: a Druid and four melee heads (a tank train of five heads).
            List<RvrCombatant> assassins = Group(eCharacterClass.Nightshade, eCharacterClass.Nightshade, eCharacterClass.Nightshade);
            List<RvrCombatant> train = Group(eCharacterClass.Druid, eCharacterClass.Hero, eCharacterClass.Hero,
                eCharacterClass.Blademaster, eCharacterClass.Champion);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(assassins.Concat(train).ToList(), 1_000);
            RvrBuildRead read = RvrEnemyBuild.Read(train, memory.Note(train, 2_000).Recent(2_000, 8));
            Assert.Multiple(() =>
            {
                Assert.That(read.Counts.Remembered, Is.EqualTo(3));
                Assert.That(read.Counts.Heads, Is.EqualTo(5));
                Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.TankTrain), "tank train before stealth (owner answer 2B)");
                Assert.That(read.Matches, Is.EqualTo(new[] { RvrGroupBuild.TankTrain, RvrGroupBuild.StealthGroup }));
            });
        }

        [Test]
        public void The_zerg_ratio_counts_only_from_five_enemy_heads()
        {
            List<RvrCombatant> Heads(int n) => Enumerable.Repeat(eCharacterClass.Armsman, n).Select(c => Head(c)).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(RvrEnemyBuild.Read(Heads(3), Seen(2)).Build, Is.Not.EqualTo(RvrGroupBuild.Zerg), "three to our two");
                Assert.That(RvrEnemyBuild.Read(Heads(4), Seen(2)).Build, Is.Not.EqualTo(RvrGroupBuild.Zerg), "four to our two");
                RvrBuildRead five = RvrEnemyBuild.Read(Heads(5), Seen(3));
                Assert.That(five.Build, Is.EqualTo(RvrGroupBuild.Zerg), "five to our three");
                Assert.That(five.Reason, Is.EqualTo("heads 5 to our 3"));
                foreach (int ours in new[] { 0, 2, 8, 20 })
                    Assert.That(RvrEnemyBuild.Read(Heads(9), Seen(ours)).Build, Is.EqualTo(RvrGroupBuild.Zerg), $"nine heads, ours {ours}");
            });
        }

        // ---- unknown, low confidence, pets ----------------------------------------------------------------------------------

        [Test]
        public void Nothing_seen_reads_as_unknown()
        {
            Assert.Multiple(() =>
            {
                foreach (RvrBuildRead read in new[]
                         {
                             RvrEnemyBuild.Read((IEnumerable<RvrCombatant>)null), RvrEnemyBuild.Read(new List<RvrCombatant>(), Seen()),
                             RvrEnemyBuild.Read(new List<RvrCombatant> { null, Pet(eRealm.Albion) }, Seen()),
                         })
                {
                    Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.Unknown));
                    Assert.That(read.Confidence, Is.EqualTo(RvrBuildConfidence.Low));
                    Assert.That(read.Reason, Is.EqualTo("nothing seen"));
                    Assert.That(read.Matches, Is.Empty);
                }
            });
        }

        [Test]
        public void Three_of_eight_seen_reads_with_low_confidence()
        {
            List<RvrCombatant> fotm = HiberniaTankFotm();
            // The first three to come over the hill: a Hero, a Blademaster and a Druid.
            RvrBuildRead three = RvrEnemyBuild.Read(new[] { fotm[6], fotm[4], fotm[2] }, Seen());
            RvrBuildRead four = RvrEnemyBuild.Read(new[] { fotm[6], fotm[4], fotm[2], fotm[7] }, Seen());
            RvrBuildRead seven = RvrEnemyBuild.Read(fotm.Take(7), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(three.Confidence, Is.EqualTo(RvrBuildConfidence.Low));
                Assert.That(three.Build, Is.EqualTo(RvrGroupBuild.Balanced), "too few to call a train");
                Assert.That(four.Confidence, Is.EqualTo(RvrBuildConfidence.Medium));
                Assert.That(four.Build, Is.EqualTo(RvrGroupBuild.TankTrain));
                Assert.That(seven.Confidence, Is.EqualTo(RvrBuildConfidence.Medium));
                Assert.That(RvrEnemyBuild.Read(fotm, Seen()).Confidence, Is.EqualTo(RvrBuildConfidence.High));
            });
        }

        [Test]
        public void Pets_are_not_heads()
        {
            // Two Cabalists, a Cleric and a Paladin with six pets: four heads, not ten.
            List<RvrCombatant> group = Group(eCharacterClass.Cabalist, eCharacterClass.Cabalist, eCharacterClass.Cleric, eCharacterClass.Paladin);
            RvrBuildRead bare = RvrEnemyBuild.Read(group, Seen());
            group.AddRange(Enumerable.Range(0, 6).Select(_ => Pet(eRealm.Albion)));
            RvrBuildRead withPets = RvrEnemyBuild.Read(group, Seen());
            Assert.Multiple(() =>
            {
                Assert.That(withPets.Counts.Heads, Is.EqualTo(4));
                Assert.That(withPets.Counts.Pets, Is.EqualTo(6));
                Assert.That(withPets.Counts.PetClasses, Is.EqualTo(2));
                Assert.That(withPets.Build, Is.EqualTo(bare.Build), "ten bodies, but no zerg");
                Assert.That(withPets.Build, Is.EqualTo(RvrGroupBuild.RangedCasters));
                Assert.That(withPets.Confidence, Is.EqualTo(bare.Confidence));
                Assert.That(withPets.Counts with { Pets = 0 }, Is.EqualTo(bare.Counts));
            });
        }

        // ---- what was seen ------------------------------------------------------------------------------------------------

        [Test]
        public void A_caster_seen_bombing_counts_as_a_bomber_and_raises_the_confidence()
        {
            // Two Wizards are nukers at sight; seen casting a point-blank spell they are Ice Wizards.
            List<RvrCombatant> group = Group(eCharacterClass.Wizard, eCharacterClass.Wizard, eCharacterClass.Cleric,
                eCharacterClass.Paladin, eCharacterClass.Mercenary, eCharacterClass.Minstrel);
            RvrBuildRead atSight = RvrEnemyBuild.Read(group, Seen());
            RvrBuildRead one = RvrEnemyBuild.Read(group, Seen() with { PbaoeCasters = Keys(group[0]) });
            RvrBuildRead both = RvrEnemyBuild.Read(group, Seen() with { PbaoeCasters = Keys(group[0], group[1]) });
            RvrBuildRead tagged = RvrEnemyBuild.Read(EnchanterGroup(2), Seen());
            List<RvrCombatant> enchanters = EnchanterGroup(2);
            RvrBuildRead taggedAndSeen = RvrEnemyBuild.Read(enchanters, Seen() with { PbaoeCasters = Keys(enchanters[4]) });
            Assert.Multiple(() =>
            {
                Assert.That(atSight.Build, Is.EqualTo(RvrGroupBuild.Balanced));
                Assert.That(atSight.Counts.Bombers, Is.Zero);
                Assert.That(one.Build, Is.EqualTo(RvrGroupBuild.Balanced), "one bomber is no bomb group");
                Assert.That(one.Counts.Bombers, Is.EqualTo(1));
                Assert.That(both.Build, Is.EqualTo(RvrGroupBuild.BombGroup));
                Assert.That(both.Counts.SeenBombing, Is.EqualTo(2));
                Assert.That(both.Confidence, Is.EqualTo(RvrBuildConfidence.High), "six heads is Medium; the bombs make it High");
                Assert.That(tagged.Confidence, Is.EqualTo(RvrBuildConfidence.Medium), "six heads, by class alone");
                Assert.That(taggedAndSeen.Confidence, Is.EqualTo(RvrBuildConfidence.High));
                Assert.That(taggedAndSeen.Counts.Bombers, Is.EqualTo(2), "a tagged bomber seen bombing is still one bomber");
            });
        }

        [Test]
        public void A_strike_from_a_stealther_and_a_long_bolt_raise_the_confidence_of_their_own_build_only()
        {
            List<RvrCombatant> stealthers = Group(eCharacterClass.Infiltrator, eCharacterClass.Infiltrator, eCharacterClass.Scout);
            List<RvrCombatant> casters = Group(eCharacterClass.Wizard, eCharacterClass.Wizard, eCharacterClass.Sorcerer, eCharacterClass.Cleric);
            Assert.Multiple(() =>
            {
                Assert.That(RvrEnemyBuild.Read(stealthers, Seen()).Confidence, Is.EqualTo(RvrBuildConfidence.Low), "three heads");
                Assert.That(RvrEnemyBuild.Read(stealthers, Seen() with { StealthStrikes = Keys(stealthers[0]) }).Confidence,
                    Is.EqualTo(RvrBuildConfidence.Medium));
                Assert.That(RvrEnemyBuild.Read(stealthers, Seen() with { LongBolters = Keys(stealthers[0]) }).Confidence,
                    Is.EqualTo(RvrBuildConfidence.Low), "a bolt says nothing about a stealth group");
                Assert.That(RvrEnemyBuild.Read(casters, Seen()).Build, Is.EqualTo(RvrGroupBuild.RangedCasters));
                Assert.That(RvrEnemyBuild.Read(casters, Seen()).Confidence, Is.EqualTo(RvrBuildConfidence.Medium));
                Assert.That(RvrEnemyBuild.Read(casters, Seen() with { LongBolters = Keys(casters[1]) }).Confidence,
                    Is.EqualTo(RvrBuildConfidence.High));
                Assert.That(RvrEnemyBuild.Read(casters, Seen() with { StealthStrikes = Keys(stealthers[0]) }).Confidence,
                    Is.EqualTo(RvrBuildConfidence.Medium));
                // The signature never makes a build: only bombers seen change who is counted.
                Assert.That(RvrEnemyBuild.Read(AlbionSkeleton(), Seen() with { LongBolters = Keys(casters[0]) }).Build,
                    Is.EqualTo(RvrGroupBuild.Balanced));
            });
        }

        [Test]
        public void What_a_cast_tells()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrEnemyBuild.CastSeen(true, false, false, 0), Is.EqualTo(RvrCastSeen.Pbaoe));
                Assert.That(RvrEnemyBuild.CastSeen(false, true, true, 1_501), Is.EqualTo(RvrCastSeen.LongBolt));
                Assert.That(RvrEnemyBuild.CastSeen(false, true, true, 1_500), Is.EqualTo(RvrCastSeen.None), "beyond 1,500, not at it");
                Assert.That(RvrEnemyBuild.CastSeen(false, true, false, 1_800), Is.EqualTo(RvrCastSeen.None), "a bolt at someone else");
                Assert.That(RvrEnemyBuild.CastSeen(false, false, true, 1_800), Is.EqualTo(RvrCastSeen.None), "a nuke is no bolt");
            });
        }

        // ---- the group's memory: only what was on its board -----------------------------------------------------------------

        [Test]
        public void A_stealthed_enemy_nobody_noticed_is_never_counted()
        {
            // Six came: three walked in the open, three stayed stealthed. The board lists visible enemies only
            // (RvrFightBoards.ListsEnemy), so the read and the memory get the three it listed and nothing of the others.
            List<RvrCombatant> six = Group(eCharacterClass.Paladin, eCharacterClass.Cleric, eCharacterClass.Wizard,
                eCharacterClass.Infiltrator, eCharacterClass.Infiltrator, eCharacterClass.Scout);
            List<RvrCombatant> onBoard = six.Take(3).ToList();
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(onBoard, 1_000);
            RvrBuildRead read = RvrEnemyBuild.Read(onBoard, memory.Recent(1_000, 8));
            Assert.Multiple(() =>
            {
                Assert.That(memory.IsEmpty, Is.True, "no stealth-class head was on the board");
                Assert.That(memory, Is.SameAs(RvrBuildSightings.Empty), "nothing to remember: the same record");
                Assert.That(read.Counts.Heads, Is.EqualTo(3));
                Assert.That(read.Counts.Stealthers, Is.Zero);
                Assert.That(read.Counts.Remembered, Is.Zero);
                Assert.That(read.Build, Is.Not.EqualTo(RvrGroupBuild.StealthGroup));
            });
        }

        [Test]
        public void A_stealther_that_was_on_the_board_is_remembered_for_thirty_seconds()
        {
            List<RvrCombatant> group = Group(eCharacterClass.Shadowblade, eCharacterClass.Shadowblade, eCharacterClass.Hunter,
                eCharacterClass.Healer, eCharacterClass.Warrior, eCharacterClass.Savage, eCharacterClass.Runemaster);
            List<RvrCombatant> visibleLater = group.Skip(3).ToList();
            // At 1,000 all seven are in view; afterwards the three stealthers are gone from the board.
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(group, 1_000);
            RvrBuildRead Later(long now) => RvrEnemyBuild.Read(visibleLater, memory.Note(visibleLater, now).Recent(now, 8));
            Assert.Multiple(() =>
            {
                Assert.That(RvrEnemyBuild.Read(group, memory.Recent(1_000, 8)).Counts.Remembered, Is.Zero, "all three are on the board");
                Assert.That(RvrEnemyBuild.Read(group, memory.Recent(1_000, 8)).Counts.Stealthers, Is.EqualTo(3), "not counted twice");
                RvrBuildRead soon = Later(1_000 + RvrEnemyBuild.SeenMilliseconds);
                Assert.That(soon.Matches, Does.Contain(RvrGroupBuild.StealthGroup), "the remembered stealthers still match");
                Assert.That(soon.Build, Is.EqualTo(RvrGroupBuild.TankTrain), "the four in view are a tank train, which comes first (owner answer 2B)");
                Assert.That(soon.Counts.Heads, Is.EqualTo(4));
                Assert.That(soon.Counts.Remembered, Is.EqualTo(3));
                Assert.That(soon.Counts.SeenHeads, Is.EqualTo(7));
                RvrBuildRead late = Later(1_001 + RvrEnemyBuild.SeenMilliseconds);
                Assert.That(late.Counts.Remembered, Is.Zero, "past thirty seconds they are forgotten");
                Assert.That(late.Matches, Does.Not.Contain(RvrGroupBuild.StealthGroup));
                Assert.That(memory.Note(visibleLater, 1_001 + RvrEnemyBuild.SeenMilliseconds).IsEmpty, Is.True, "and dropped from the memory");
                Assert.That(RvrEnemyBuild.IsFresh(31_000, 1_000), Is.True);
                Assert.That(RvrEnemyBuild.IsFresh(31_001, 1_000), Is.False);
                Assert.That(RvrEnemyBuild.IsFresh(500, 1_000), Is.False, "a sighting from the future is none");
            });
        }

        [Test]
        public void The_memory_notes_strikes_and_casts_and_keeps_the_realms_apart()
        {
            RvrCombatant striker = Head(eCharacterClass.Infiltrator, attacking: true, targetsGroup: true);
            RvrCombatant lurker = Head(eCharacterClass.Infiltrator, attacking: true);   // swinging at someone else
            RvrCombatant bolter = Head(eCharacterClass.Runemaster);
            RvrCombatant bomber = Head(eCharacterClass.Wizard);
            RvrCombatant tank = Head(eCharacterClass.Armsman, attacking: true, targetsGroup: true);
            RvrCombatant pet = Pet(eRealm.Albion);
            RvrCastSeen CastOf(RvrCombatant enemy) => ReferenceEquals(enemy, bolter) ? RvrCastSeen.LongBolt :
                ReferenceEquals(enemy, bomber) || ReferenceEquals(enemy, pet) ? RvrCastSeen.Pbaoe : RvrCastSeen.None;
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(new[] { striker, lurker, bolter, bomber, tank, pet, null }, 5_000, CastOf);
            RvrBuildSeen all = memory.Recent(5_000, 6);
            RvrBuildSeen albion = memory.Recent(5_000, 6, eRealm.Albion);
            RvrBuildSeen midgard = memory.Recent(5_000, 6, eRealm.Midgard);
            Assert.Multiple(() =>
            {
                Assert.That(all.OurHeads, Is.EqualTo(6));
                Assert.That(all.Stealthers, Is.EquivalentTo(new[] { striker.Key, lurker.Key }));
                Assert.That(all.StealthStrikes, Is.EquivalentTo(new[] { striker.Key }), "a tank swinging at a member is no stealth strike");
                Assert.That(all.PbaoeCasters, Is.EquivalentTo(new[] { bomber.Key }), "a pet is skipped");
                Assert.That(all.LongBolters, Is.EquivalentTo(new[] { bolter.Key }));
                Assert.That(albion.LongBolters, Is.Empty, "the Runemaster is Midgard's");
                Assert.That(albion.PbaoeCasters, Is.EquivalentTo(new[] { bomber.Key }));
                Assert.That(midgard.LongBolters, Is.EquivalentTo(new[] { bolter.Key }));
                Assert.That(midgard.Stealthers, Is.Empty);
                Assert.That(RvrBuildSightings.Empty.Recent(5_000, 0), Is.SameAs(RvrBuildSeen.None));
                Assert.That(memory.Recent(5_000 + RvrEnemyBuild.SeenMilliseconds + 1, 6).Stealthers, Is.Empty);
            });
        }

        // ---- the board: whose build, and our own ----------------------------------------------------------------------------

        [Test]
        public void With_two_enemy_realms_in_view_the_one_with_more_heads_is_read()
        {
            List<RvrCombatant> albion = AlbionSkeleton();
            List<RvrCombatant> midgard = Group(eCharacterClass.Healer, eCharacterClass.Warrior, eCharacterClass.Savage);
            List<RvrCombatant> both = albion.Concat(midgard).Append(Pet(eRealm.Midgard)).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(RvrEnemyBuild.RealmToRead(both), Is.EqualTo(eRealm.Albion));
                Assert.That(RvrEnemyBuild.RealmToRead(midgard), Is.EqualTo(eRealm.Midgard));
                Assert.That(RvrEnemyBuild.RealmToRead(midgard.Concat(Group(eCharacterClass.Hero, eCharacterClass.Druid, eCharacterClass.Bard))),
                    Is.EqualTo(eRealm.Midgard), "a tie: Albion, Midgard, Hibernia");
                Assert.That(RvrEnemyBuild.RealmToRead(new[] { Pet(eRealm.Hibernia) }), Is.EqualTo(eRealm.None), "a pet is no head");
                Assert.That(RvrEnemyBuild.RealmToRead(null), Is.EqualTo(eRealm.None));
                Assert.That(RvrEnemyBuild.OfRealm(both, eRealm.Albion), Is.EqualTo(albion));
                Assert.That(RvrEnemyBuild.OfRealm(both, eRealm.None), Is.EqualTo(both));
                // Eleven heads of two realms are not one zerg: the eight Albions are read.
                Assert.That(RvrEnemyBuild.Read(RvrEnemyBuild.OfRealm(both, RvrEnemyBuild.RealmToRead(both)), Seen()).Build,
                    Is.EqualTo(RvrGroupBuild.Balanced));
            });
        }

        [Test]
        public void Our_own_build_is_read_by_the_same_function_from_the_members()
        {
            RvrFightBoard board = RvrFightBoard.Build(1_000, 51, eRealm.Hibernia, HiberniaTankFotm(), AlbionSkeleton());
            RvrBuildRead ours = RvrEnemyBuild.Read(board.Members);
            RvrBuildRead theirs = RvrEnemyBuild.Read(board.Enemies, new RvrBuildSeen { OurHeads = RvrEngagement.SideStrength(board).Count });
            Assert.Multiple(() =>
            {
                Assert.That(ours.Build, Is.EqualTo(RvrGroupBuild.TankTrain));
                Assert.That(ours.Counts.OurHeads, Is.Zero);
                Assert.That(theirs.Build, Is.EqualTo(RvrGroupBuild.Balanced));
                Assert.That(theirs.Counts.OurHeads, Is.EqualTo(8));
            });
        }

        // ---- no behaviour change ------------------------------------------------------------------------------------------------

        [Test]
        public void Nothing_the_fight_plan_decides_from_carries_the_read_except_through_the_counter_plan()
        {
            // The read is logged and kept in the group's log bookkeeping. The only way it reaches what the fight plan decides
            // from is #1203's counter plan, published in RvrGroupState.Counter (a plan made from the read by the counter
            // table, with the sightings its bonuses key on). So no other record the planner reads has a property of any of the
            // read's types, and RvrGroupState has exactly that one.
            Type[] readTypes =
            [
                typeof(RvrBuildRead), typeof(RvrBuildCounts), typeof(RvrBuildSeen), typeof(RvrBuildSightings), typeof(RvrBuildLedger),
                typeof(RvrGroupBuild), typeof(RvrBuildConfidence), typeof(RvrCounterPlan),
            ];
            Assert.Multiple(() =>
            {
                foreach (Type type in new[] { typeof(RvrFightPlan), typeof(RvrGroupState), typeof(RvrEngagementFacts), typeof(RvrFightBoard), typeof(RvrSizeUp) })
                {
                    string[] carriers = type.GetProperties()
                        .Where(property => readTypes.Contains(property.PropertyType) || property.PropertyType == typeof(RvrCounterRead))
                        .Select(property => property.Name).ToArray();
                    Assert.That(carriers, type == typeof(RvrGroupState) ? Is.EqualTo(new[] { "Counter" }) : Is.Empty, type.Name);
                }
                // Reading leaves its inputs as they were.
                RvrFightBoard board = RvrFightBoard.Build(10_000, 51, eRealm.Albion, AlbionSkeleton(), EnchanterGroup(3));
                RvrFightBoard copy = board with { };
                RvrBuildSightings memory = RvrBuildSightings.Empty.Note(board.Enemies, 10_000);
                Assert.That(RvrEnemyBuild.Read(board.Enemies, memory.Recent(10_000, board.Friendly.Count)).Build, Is.EqualTo(RvrGroupBuild.BombGroup));
                Assert.That(board.Plan, Is.SameAs(copy.Plan));
                Assert.That(board.Enemies, Is.EqualTo(copy.Enemies));
                Assert.That(board.Enemy, Is.EqualTo(copy.Enemy));
            });
        }

        // ---- the log row ------------------------------------------------------------------------------------------------------

        [Test]
        public void The_row_is_logged_on_a_change_and_at_most_once_in_two_seconds()
        {
            RvrBuildLedger ledger = RvrBuildLedger.Empty;
            RvrBuildStep first = RvrEnemyBuild.Track(ledger, RvrGroupBuild.Balanced, RvrBuildConfidence.Low, 1_000);
            RvrBuildStep same = RvrEnemyBuild.Track(first.Next, RvrGroupBuild.Balanced, RvrBuildConfidence.Low, 2_000);
            RvrBuildStep tooSoon = RvrEnemyBuild.Track(same.Next, RvrGroupBuild.TankTrain, RvrBuildConfidence.Medium, 2_999);
            RvrBuildStep flickered = RvrEnemyBuild.Track(tooSoon.Next, RvrGroupBuild.Balanced, RvrBuildConfidence.Low, 2_999);
            RvrBuildStep later = RvrEnemyBuild.Track(tooSoon.Next, RvrGroupBuild.TankTrain, RvrBuildConfidence.Medium, 3_000);
            RvrBuildStep surer = RvrEnemyBuild.Track(later.Next, RvrGroupBuild.TankTrain, RvrBuildConfidence.High, 6_000);
            RvrBuildStep gone = RvrEnemyBuild.Track(surer.Next, RvrGroupBuild.Unknown, RvrBuildConfidence.Low, 9_000);
            RvrBuildStep stillGone = RvrEnemyBuild.Track(gone.Next, RvrGroupBuild.Unknown, RvrBuildConfidence.Low, 10_000);
            RvrBuildStep back = RvrEnemyBuild.Track(stillGone.Next, RvrGroupBuild.TankTrain, RvrBuildConfidence.High, 12_000);
            Assert.Multiple(() =>
            {
                Assert.That(RvrEnemyBuild.Track(ledger, RvrGroupBuild.Unknown, RvrBuildConfidence.Low, 0).Log, Is.False, "nothing seen yet");
                Assert.That(first.Log, Is.True, "the first read, even at the start of the clock");
                Assert.That(first.Was, Is.EqualTo(RvrGroupBuild.Unknown));
                Assert.That(first.Next, Is.EqualTo(new RvrBuildLedger(RvrGroupBuild.Balanced, RvrBuildConfidence.Low, 1_000, 0)));
                Assert.That(same.Log, Is.False);
                Assert.That(same.Next, Is.EqualTo(first.Next));
                Assert.That(tooSoon.Log, Is.False, "inside the gap");
                Assert.That(tooSoon.Next.Build, Is.EqualTo(RvrGroupBuild.Balanced), "the ledger still holds what was logged");
                Assert.That(tooSoon.Next.Unlogged, Is.EqualTo(1));
                Assert.That(flickered.Log, Is.False, "back to what was logged: nothing to say");
                Assert.That(later.Log, Is.True);
                Assert.That(later.Was, Is.EqualTo(RvrGroupBuild.Balanced));
                Assert.That(later.Unlogged, Is.EqualTo(1));
                Assert.That(later.Next, Is.EqualTo(new RvrBuildLedger(RvrGroupBuild.TankTrain, RvrBuildConfidence.Medium, 3_000, 0)));
                Assert.That(surer.Log, Is.True, "a change of confidence is a change");
                Assert.That(surer.Was, Is.EqualTo(RvrGroupBuild.TankTrain));
                Assert.That(gone.Log, Is.False, "the enemy going out of view is not a row");
                Assert.That(gone.Next.Build, Is.EqualTo(RvrGroupBuild.Unknown));
                Assert.That(stillGone.Next, Is.EqualTo(gone.Next));
                Assert.That(back.Log, Is.True, "seen again: a new read");
                Assert.That(back.Was, Is.EqualTo(RvrGroupBuild.Unknown));
            });
        }

        [Test]
        public void The_row_names_the_group_the_build_the_confidence_the_heads_our_build_and_the_reason_and_no_one_by_name()
        {
            List<RvrCombatant> enemies = EnchanterGroup(3);
            enemies.Add(Pet(eRealm.Hibernia));
            RvrBuildRead read = RvrEnemyBuild.Read(enemies, Seen() with { PbaoeCasters = Keys(enemies[4]) });
            RvrBuildRead ours = RvrEnemyBuild.Read(AlbionSkeleton());
            string row = RvrEnemyBuild.Describe("4711", eRealm.Albion, 51, eRealm.Hibernia, read, RvrGroupBuild.Balanced, ours,
                RvrSkillTier.Veteran, 2, 17);
            Assert.That(row, Is.EqualTo(
                "RVR_ENEMY_BUILD group=4711 realm=Albion region=51 enemyRealm=Hibernia build=BombGroup was=Balanced confidence=High " +
                "heads=7 healers=2 tanks=1 melee=1 bombers=3 ranged=0 archers=0 stealthers=0 remembered=0 singers=1 support=0 " +
                "petClasses=3 pets=1 also=- ours=Balanced ourHeads=8 seenBombing=1 seenStrikes=0 seenBolts=0 reason=\"bombers 3\" " +
                "skill=Veteran unlogged=2 fight=17"));
        }
    }
}
