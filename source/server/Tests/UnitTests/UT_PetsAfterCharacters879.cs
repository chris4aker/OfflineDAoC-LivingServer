using DOL.Database;
using NUnit.Framework;
using P = DOL.GS.BotBuffTargetPolicy;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #879 item 1 (pets buffed instead of players): in a player's group (companions, and gamebots grouped with a player)
    /// a pet takes a buff only once no character within reach still lacks a buff the caster can give. Before, pets came last
    /// for one buff only, so a pet took the top buff (and its concentration) before a character got the next one. Tests
    /// only until seen in a PC log.
    /// </summary>
    [TestFixture]
    public class UT_PetsAfterCharacters879
    {
        private static Spell Buff(string type, string target, int level = 20, int pulse = 0) =>
            new(new DbSpell { Type = type, Target = target, Pulse = pulse, Name = type }, level);

        [Test]
        public void APetWaitsWhileACharacterLacksABuff() => Assert.Multiple(() =>
        {
            Assert.That(P.PetMayTake(P.TargetKind.Pet, eSpellTarget.REALM, true, true), Is.False,
                "a player still lacks a buff: the pet's str/con waits");
            Assert.That(P.PetMayTake(P.TargetKind.Pet, eSpellTarget.REALM, true, false), Is.True, "every character has its buffs");
        });

        [Test]
        public void CharactersGroupBuffsAndOtherCastersAreUnchanged() => Assert.Multiple(() =>
        {
            Assert.That(P.PetMayTake(P.TargetKind.Character, eSpellTarget.REALM, true, true), Is.True, "a character never waits");
            Assert.That(P.PetMayTake(P.TargetKind.Other, eSpellTarget.REALM, true, true), Is.True);
            Assert.That(P.PetMayTake(P.TargetKind.Pet, eSpellTarget.GROUP, true, true), Is.True,
                "a group buff is one cast for everyone");
            Assert.That(P.PetMayTake(P.TargetKind.Pet, eSpellTarget.REALM, false, true), Is.True,
                "a gamebot group without a player keeps the #491 rules");
        });

        [Test]
        public void TheBuffsAPetWaitsFor() => Assert.Multiple(() =>
        {
            Assert.That(P.CountsForCharacters(Buff("StrengthConstitutionBuff", "Realm"), 50), Is.True);
            Assert.That(P.CountsForCharacters(Buff("BaseArmorFactorBuff", "Group"), 50), Is.True);
            Assert.That(P.CountsForCharacters(Buff("StrengthConstitutionBuff", "Realm", level: 30), 20), Is.False, "not level for it");
            Assert.That(P.CountsForCharacters(Buff("BaseArmorFactorBuff", "Self"), 50), Is.False, "a self buff");
            Assert.That(P.CountsForCharacters(Buff("Bladeturn", "Group", pulse: 1), 50), Is.False, "a chant");
            Assert.That(P.CountsForCharacters(Buff("SpeedEnhancement", "Realm"), 50), Is.False, "speed: travel only");
            Assert.That(P.CountsForCharacters(Buff("DirectDamage", "Enemy"), 50), Is.False);
            Assert.That(P.CountsForCharacters(null, 50), Is.False);
        });

        [Test]
        public void PetsStillRankAfterEveryCharacterForOneBuff() =>
            Assert.That(P.TargetRank(P.TargetKind.Pet, eCharacterClass.Unknown, eClassType.ListCaster,
                eSpellType.StrengthConstitutionBuff, P.BuffPriorityAutomatic), Is.EqualTo(P.PetTargetRank));
    }
}
