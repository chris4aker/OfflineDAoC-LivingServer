using System;
using System.Collections.Generic;
using DOL.GS.PropertyCalc;

namespace DOL.GS;

/// <summary>
/// The raid reference gear (#1243, part of #1236): what the Epic Special Forces wear, and what the raid sims take as "a raid in
/// full endgame gear". Owner, 2026-12-17 and 2026-12-18: the reference is the period standard, <b>26% resist from items in
/// every damage type</b> (one fixed set for every boss) and <b>capped armour</b>. Stats and hit points stay as each member's
/// pieces roll them (owner, 2026-12-18); bosses are never adjusted.
///
/// This class is the one definition and holds no game object: a later sim "gear axis" reads the same numbers. Before 1.3 the
/// Special Forces' resist lines were random rolls (about 9.6% a type on average, by the #1243 findings' estimate).
///
/// Resist: the figure is the game's own item cap, <see cref="ResistCalculator.ItemBonusCap"/>. It is the item layer only. Buffs
/// and racial resist add on top of it as they do for any character (<c>ResistCalculator.CalcValueInternal</c>).
/// Armour: the generated pieces are already at the item cap; the figures below restate them so a sim can read them, and a test
/// pins them against the generator (<c>BotEquipment.CreateEndgameCompanionItem</c>).
/// </summary>
public static class RaidReferenceGear
{
    /// <summary>The level of the Special Forces and of the reference set.</summary>
    public const int ReferenceLevel = 50;

    /// <summary>The quality of the Special Forces' generated pieces (<c>BotEquipment.PrepareEndgameItem</c> and <c>CreateCompanionItem</c>).</summary>
    public const int ArmourQuality = 99;

    /// <summary>Every damage type an item resist covers: the nine resist properties, <c>eProperty.Resist_First</c> to
    /// <c>Resist_Last</c> (body, cold, crush, energy, heat, matter, slash, spirit, thrust).</summary>
    public static readonly IReadOnlyList<eProperty> ResistProperties = BuildResistProperties();

    private static eProperty[] BuildResistProperties()
    {
        var all = new eProperty[eProperty.Resist_Last - eProperty.Resist_First + 1];
        for (int i = 0; i < all.Length; i++)
            all[i] = eProperty.Resist_First + i;
        return all;
    }

    /// <summary>The resist from items, the same in every damage type: the game's item cap at this level (26 at level 50).</summary>
    public static int ItemResist(int level = ReferenceLevel) => ResistCalculator.ItemBonusCap(level);

    /// <summary>The nine (resist property, item resist) pairs a Special Force's items give at this level.</summary>
    public static IEnumerable<(eProperty Property, int Value)> ItemResists(int level = ReferenceLevel)
    {
        int value = ItemResist(level);
        foreach (eProperty property in ResistProperties)
            yield return (property, value);
    }

    /// <summary>The armour types a class can wear (cloth, leather, studded, reinforced, chain, scale, plate).</summary>
    public static readonly IReadOnlyList<eObjectType> ArmourTypes =
        [eObjectType.Cloth, eObjectType.Leather, eObjectType.Studded, eObjectType.Reinforced, eObjectType.Chain, eObjectType.Scale, eObjectType.Plate];

    /// <summary>The armour factor of a capped item: twice the level, the level for cloth (<c>GameBot.GetArmorFactorCap</c> and
    /// <c>GeneratedUniqueItem</c> use the same rule). At level 50 that is 100, cloth 50.</summary>
    public static int ItemArmourFactor(eObjectType armour, int level = ReferenceLevel) => armour == eObjectType.Cloth ? level : level * 2;

    /// <summary>The armour factor a piece gives when worn, before buffs: the item's factor at quality
    /// <see cref="ArmourQuality"/> (99 for plate at level 50, 49.5 for cloth). Never above twice the level.</summary>
    public static double WornArmourFactor(eObjectType armour, int level = ReferenceLevel) =>
        Math.Min(ItemArmourFactor(armour, level) * ArmourQuality * 0.01, level * 2);

    /// <summary>The absorb of a capped armour piece, in percent: cloth 0, leather 10, studded and reinforced 19, chain and scale
    /// 27, plate 34. The generator's own table.</summary>
    public static int Absorb(eObjectType armour) => GeneratedUniqueItem.GetAbsorb(armour);
}
