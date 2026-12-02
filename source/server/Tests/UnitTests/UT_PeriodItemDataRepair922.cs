using System;
using System.Collections.Generic;
using System.Linq;
using DOL.Database;
using NUnit.Framework;
using static DOL.GS.PeriodItemDataRepair;

namespace DOL.GS.Tests;

/// <summary>
/// #922: period corrections to item rows, shipped as the one-time start-up repair "item-data-1.2.3"
/// (PeriodItemDataRepair). One case per corrected row, written out here independently of the code's table: the row
/// holding its broken values is corrected, a second run changes nothing, and a row someone changed is left alone.
/// The sources of each row are on the issue and beside the row in PeriodItemDataRepair.
/// </summary>
[TestFixture]
public class UT_PeriodItemDataRepair922
{
    /// <summary>Every corrected row: "item id | Field:old>new, ..." ("!" after the old value: a spell that must be missing).</summary>
    private static readonly string[] Rows =
    [
        "rowan_tower_shield3 | Type_Damage:0>3",
        "heartwood_tower_shield3 | Type_Damage:0>3",
        "runewood_reinforced_tower_shield3 | Type_Damage:0>3",
        "black_enamel2 | Color:0>74",
        "blue_enamel2 | Color:0>52",
        "rust_enamel2 | Color:0>49",
        "rust_enamel3 | Color:0>49",
        "green_cloth_dye2 | Color:59>69",
        "Shimmering_Mushroom_Cap | SpellID:0>311340, Charges:0>10, MaxCharges:0>10",
        "Shimmering_Ravaging_Chaos_Helm | SpellID:0>92220",
        "2_Guthlac_Great_Shield | SpellID:0>31233, SpellID1:31233>0",
        "Guthlac_Great_Shield | SpellID:32151!>31233",
        "Warshadow_Staff_of_the_Void | SpellID:0>31114",
        "Warshadow_Staff_of_Mentalism | SpellID:0>31115",
        "Warshadow Staff of the Enchantments | SpellID:0>32032",
        "Shimmering_Warshadow_Staff_of_the_Enchantments | SpellID:0>32032",
        "Exquisite_Avernal_Malison_Quarterstaff | Condition:1>50000, MaxCondition:1>50000, Durability:1>50000, MaxDurability:1>50000",
        "Gilded_Sea_Spear | Condition:1>50000, MaxCondition:1>50000, Durability:1>50000, MaxDurability:1>50000",
        "Guardians_Bow | Condition:1>50000, MaxCondition:1>50000, Durability:1>50000, MaxDurability:1>50000",
        "Nokkvis_Vile_Slayer | ProcSpellID:32012!>31124",
        "Baln`s Mephitic Bludgeoner | ProcSpellID:32230!>0",
        "Dread_Bone_Spear | ProcSpellID:32158!>0",
        "Exquisite_Avernal_Malison_Quarterstaff | ProcSpellID:16000!>0",
        "Fate_Sealer | ProcSpellID:32031!>0",
        "Shimmering_Fate_Stealer | ProcSpellID:32031!>0",
        "Icy_War_Spear | ProcSpellID:32151!>0",
        "Legions_Flawless_Soul_Crusher | ProcSpellID:32181!>0",
        "Ancient Vitriolic Fang | SpellID:4075!>0, Charges:10>0, MaxCharges:10>0",
        "Bane_of_Life | SpellID:33333!>0, Charges:10>0, MaxCharges:10>0",
        "Blackened_Granite_Shield | SpellID:32190!>0, Charges:5>0, MaxCharges:5>0",
        "Burr's_Prey_Seeker | SpellID:40003!>0, Charges:10>0, MaxCharges:10>0",
        "Seething_Ember | SpellID:32171!>0, Charges:10>0, MaxCharges:10>0",
        "cq_charm | Item_Type:40>24",
        "cq_bandit_tunic | Item_Type:40>25",
        "cq_ring_av_den_dode | Item_Type:40>35",
        "cq_tomte_tooth_earring | Item_Type:40>24",
        "cq_morvalt_finger_bone_charm | Item_Type:40>29",
        "cq_druid_s_necklace | Item_Type:40>29",
        "cq_finished_skalklan_amulet | Item_Type:40>29",
    ];

    /// <summary>Spells the world has (the targets of the corrections); every "missing" spell above is absent.</summary>
    private static readonly int[] WorldSpells = [31233, 31114, 31115, 32032, 31124, 92220];

    private sealed record Parsed(string Id, List<(Field Field, int Old, int New, bool Missing)> Changes);

    private static Parsed Parse(string row)
    {
        string[] parts = row.Split('|', StringSplitOptions.TrimEntries);
        var changes = parts[1].Split(',', StringSplitOptions.TrimEntries).Select(change =>
        {
            string[] nameValues = change.Split(':');
            string[] oldNew = nameValues[1].Split('>');
            bool missing = oldNew[0].EndsWith('!');
            return (Enum.Parse<Field>(nameValues[0]), int.Parse(oldNew[0].TrimEnd('!')), int.Parse(oldNew[1]), missing);
        }).ToList();
        return new Parsed(parts[0], changes);
    }

    private static string Render(Fix fix) =>
        fix.ItemId + " | " + string.Join(", ", fix.Changes.Select(c => $"{c.Field}:{c.Old}{(c.OldSpellMissing ? "!" : "")}>{c.New}"));

    private sealed class FakeStore : IStore
    {
        public readonly Dictionary<string, DbItemTemplate> Items = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<int> Spells = [.. WorldSpells];
        public readonly List<DbSpell> AddedSpells = [];
        public readonly List<DbLootTemplate> LootRows = [];
        public readonly List<DbMobXLootTemplate> MobLinks = [];
        public int Saves;

        public DbItemTemplate FindItem(string id) => Items.GetValueOrDefault(id);
        public void SaveItem(DbItemTemplate template) => Saves++;
        public bool SpellExists(int spellId) => Spells.Contains(spellId);
        public void AddSpell(DbSpell spell) { AddedSpells.Add(spell); Spells.Add(spell.SpellID); }
        public IEnumerable<DbLootTemplate> Loot(string templateName) =>
            LootRows.Where(row => string.Equals(row.TemplateName, templateName, StringComparison.OrdinalIgnoreCase)).ToList();
        public void AddLoot(DbLootTemplate row) => LootRows.Add(row);
        public IEnumerable<DbMobXLootTemplate> MobLoot(string mobName) =>
            MobLinks.Where(row => string.Equals(row.MobName, mobName, StringComparison.OrdinalIgnoreCase)).ToList();
        public void AddMobLoot(DbMobXLootTemplate row) => MobLinks.Add(row);
        public readonly List<DbInventoryItem> Copies = [];
        public int CopySaves;
        public IEnumerable<DbInventoryItem> HeldCopies(string templateId) =>
            Copies.Where(c => string.Equals(c.ITemplate_Id, templateId, StringComparison.OrdinalIgnoreCase)).ToList();
        public void SaveCopy(DbInventoryItem copy) => CopySaves++;
    }

    private static DbItemTemplate Broken(Parsed row)
    {
        var template = new DbItemTemplate { Id_nb = row.Id, Name = row.Id };
        // A template that holds only this row's broken values; every other corrected field is at its new value, so the
        // second fix on the same item (Pico's quarterstaff) finds nothing to do.
        foreach (var change in row.Changes)
            SetField(template, change.Field, change.Old);
        return template;
    }

    private static void SetField(DbItemTemplate template, Field field, int value) =>
        typeof(DbItemTemplate).GetProperty(field.ToString())!.SetValue(template, value);

    public static IEnumerable<TestCaseData> EveryRow() =>
        Rows.Select(row => new TestCaseData(row).SetName("Row_" + Parse(row).Id.Replace(' ', '_') + "_" + Parse(row).Changes[0].Field));

    [TestCaseSource(nameof(EveryRow))]
    public void Row_IsCorrectedOnce_AndLeftAloneWhenChanged(string row)
    {
        Parsed parsed = Parse(row);
        var store = new FakeStore();
        DbItemTemplate template = Broken(parsed);
        store.Items[parsed.Id] = template;

        Apply(store);
        Assert.Multiple(() =>
        {
            foreach (var change in parsed.Changes)
                Assert.That(Get(template, change.Field), Is.EqualTo(change.New), $"{parsed.Id} {change.Field}");
        });
        int saves = store.Saves;

        List<Result> again = Apply(store);
        Assert.That(store.Saves, Is.EqualTo(saves), "a second run saves nothing");
        Assert.That(again.Where(r => r.What == parsed.Id).Select(r => r.Outcome), Has.None.EqualTo(Outcome.Corrected));

        // A row someone changed: its first field holds another value. Nothing of the row is touched.
        var changed = new FakeStore();
        DbItemTemplate other = Broken(parsed);
        var first = parsed.Changes[0];
        int otherValue = first.Old + 7 == first.New ? first.Old + 8 : first.Old + 7;
        SetField(other, first.Field, otherValue);
        changed.Items[parsed.Id] = other;
        Apply(changed);
        Assert.Multiple(() =>
        {
            Assert.That(Get(other, first.Field), Is.EqualTo(otherValue), "the changed field stays");
            foreach (var change in parsed.Changes.Skip(1))
                Assert.That(Get(other, change.Field), Is.EqualTo(change.Old), $"{change.Field} stays with the changed row");
        });

        // A "missing" spell that the world has after all is a real reference: left alone.
        if (parsed.Changes.Any(change => change.Missing))
        {
            var present = new FakeStore();
            DbItemTemplate kept = Broken(parsed);
            present.Items[parsed.Id] = kept;
            foreach (var change in parsed.Changes.Where(change => change.Missing))
                present.Spells.Add(change.Old);
            Apply(present);
            foreach (var change in parsed.Changes)
                Assert.That(Get(kept, change.Field), Is.EqualTo(change.Old), $"{change.Field}: spell {change.Old} exists, kept");
        }
    }

    [Test]
    public void TheCodesRows_AreExactlyTheRowsAbove()
    {
        Assert.That(Fixes.Select(Render), Is.EquivalentTo(Rows.Select(row =>
        {
            Parsed parsed = Parse(row);
            return parsed.Id + " | " + string.Join(", ", parsed.Changes.Select(c => $"{c.Field}:{c.Old}{(c.Missing ? "!" : "")}>{c.New}"));
        })));
    }

    [Test]
    public void EveryCorrectedSpell_IsInTheWorld_OrAddedByTheRepair()
    {
        var targets = Fixes.SelectMany(fix => fix.Changes)
            .Where(c => c.Field is Field.SpellID or Field.SpellID1 or Field.ProcSpellID && c.New != 0)
            .Select(c => c.New).Distinct();
        Assert.That(targets, Is.SubsetOf(WorldSpells.Append(MushroomCapSpellId)));
    }

    [Test]
    public void MushroomCapSpell_IsAddedOnce_WithThePeriodValues()
    {
        var store = new FakeStore();
        store.Items["Shimmering_Mushroom_Cap"] = new DbItemTemplate { Id_nb = "Shimmering_Mushroom_Cap" };
        Apply(store);
        Apply(store);
        Assert.That(store.AddedSpells, Has.Count.EqualTo(1));
        DbSpell spell = store.AddedSpells[0];
        Assert.Multiple(() =>
        {
            Assert.That(spell.SpellID, Is.EqualTo(311340));
            Assert.That(spell.Type, Is.EqualTo("HealthRegenBuff"));
            Assert.That(spell.Value, Is.EqualTo(8), "Allakhazam 6034: Health Regen 8");
            Assert.That(spell.Duration, Is.EqualTo(600), "10 min");
            Assert.That(spell.CastTime, Is.EqualTo(3), "3.00 sec");
            Assert.That(spell.Target, Is.EqualTo("Self"));
        });
    }

    [Test]
    public void Droom_GetsBothCaps_InItsOwnTable_Once()
    {
        var store = new FakeStore();
        store.Items["Shimmering_Mushroom_Cap"] = new DbItemTemplate { Id_nb = "Shimmering_Mushroom_Cap" };
        store.Items["Shimmering_Mushroom_Cap1"] = new DbItemTemplate { Id_nb = "Shimmering_Mushroom_Cap1" };
        store.MobLinks.Add(new DbMobXLootTemplate { MobName = "Droom", LootTemplateName = "Droom", DropCount = 1 });

        Apply(store);
        Apply(store);
        Assert.That(store.LootRows.Select(r => (r.TemplateName, r.ItemTemplateID, r.Chance)),
            Is.EquivalentTo(new[] { ("Droom", "Shimmering_Mushroom_Cap", 25), ("Droom", "Shimmering_Mushroom_Cap1", 12) }));
        Assert.That(store.LootRows.Select(r => r.ObjectId), Has.All.StartWith(LootIdPrefix));
        Assert.That(store.MobLinks, Has.Count.EqualTo(1), "the existing link is used");
    }

    [Test]
    public void Droom_WithoutALink_GetsOne_AndAnExistingDropIsNotDoubled()
    {
        var store = new FakeStore();
        store.Items["Shimmering_Mushroom_Cap"] = new DbItemTemplate { Id_nb = "Shimmering_Mushroom_Cap" };
        store.Items["Shimmering_Mushroom_Cap1"] = new DbItemTemplate { Id_nb = "Shimmering_Mushroom_Cap1" };
        store.LootRows.Add(new DbLootTemplate { TemplateName = "Droom", ItemTemplateID = "Shimmering_Mushroom_Cap", Chance = 40 });

        Apply(store);
        Assert.That(store.MobLinks.Single().LootTemplateName, Is.EqualTo("Droom"));
        Assert.That(store.LootRows.Single(r => r.ItemTemplateID == "Shimmering_Mushroom_Cap").Chance, Is.EqualTo(40), "kept");
        Assert.That(store.LootRows.Count(r => r.ItemTemplateID == "Shimmering_Mushroom_Cap1"), Is.EqualTo(1));
    }

    [Test]
    public void AWorldWithoutTheItems_ChangesNothing()
    {
        var store = new FakeStore();
        List<Result> results = Apply(store);
        Assert.That(store.Saves, Is.Zero);
        Assert.That(store.LootRows, Is.Empty);
        Assert.That(store.AddedSpells, Is.Empty, "no cap, no spell");
        Assert.That(results.Select(r => r.Outcome), Has.All.EqualTo(Outcome.Missing));
    }

    /// <summary>Owner decision 1A on #922: every held copy rule, "item id | Field:old>new, ..." on the copy's own fields.</summary>
    private static readonly string[] CopyRows =
    [
        "black_enamel2 | Color:0>74",
        "blue_enamel2 | Color:0>52",
        "rust_enamel2 | Color:0>49",
        "rust_enamel3 | Color:0>49",
        "green_cloth_dye2 | Color:59>69",
        "Exquisite_Avernal_Malison_Quarterstaff | Condition:1>50000, Durability:1>50000",
        "Gilded_Sea_Spear | Condition:1>50000, Durability:1>50000",
        "Guardians_Bow | Condition:1>50000, Durability:1>50000",
    ];

    /// <summary>Everything of a held copy the repair could touch, plus its stack count and owner.</summary>
    private static (int Color, int Condition, int Durability, int Charges, int Count, string Owner) Snapshot(DbInventoryItem c) =>
        (c.Color, c.Condition, c.Durability, c.Charges, c.Count, c.OwnerID);

    /// <summary>The snapshot with this rule's repaired fields at their new values.</summary>
    private static (int, int, int, int, int, string) Expected((int Color, int Condition, int Durability, int Charges, int Count, string Owner) before, Parsed rule)
    {
        int value(Field field, int was) => rule.Changes.FirstOrDefault(c => c.Field == field) is var c && c != default ? c.New : was;
        return (value(Field.Color, before.Color), value(Field.Condition, before.Condition), value(Field.Durability, before.Durability),
            value(Field.Charges, before.Charges), before.Count, before.Owner);
    }

    private static void SetCopyField(DbInventoryItem copy, Field field, int value) =>
        typeof(DbInventoryItem).GetProperty(field.ToString())!.SetValue(copy, value);

    public static IEnumerable<TestCaseData> EveryCopyRow() =>
        CopyRows.Select(row => new TestCaseData(row).SetName("Copy_" + Parse(row).Id.Replace(' ', '_')));

    [TestCaseSource(nameof(EveryCopyRow))]
    public void HeldCopy_IsRepairedOnce_AndAChangedCopyStays(string copyRow)
    {
        Parsed copyRule = Parse(copyRow);
        // The template row(s) of this item, broken.
        var store = new FakeStore();
        DbItemTemplate template = null;
        foreach (string row in Rows.Where(r => Parse(r).Id == copyRule.Id))
        {
            Parsed parsed = Parse(row);
            template ??= new DbItemTemplate { Id_nb = parsed.Id, Name = parsed.Id };
            foreach (var change in parsed.Changes) SetField(template, change.Field, change.Old);
        }
        Assert.That(template, Is.Not.Null, "the copy rule's item is a corrected row");
        store.Items[copyRule.Id] = template;

        var broken = new DbInventoryItem { ITemplate_Id = copyRule.Id, Color = 7, Condition = 3, Durability = 3, Charges = 2, Count = 4, OwnerID = "player-a" };
        foreach (var change in copyRule.Changes) SetCopyField(broken, change.Field, change.Old);
        var changed = new DbInventoryItem { ITemplate_Id = copyRule.Id, Color = 7, Condition = 3, Durability = 3, Charges = 2, Count = 4, OwnerID = "bot-b" };
        foreach (var change in copyRule.Changes) SetCopyField(changed, change.Field, change.Old);
        var first = copyRule.Changes[0];
        int otherValue = first.Old + 7 == first.New ? first.Old + 8 : first.Old + 7;
        SetCopyField(changed, first.Field, otherValue);
        var other = new DbInventoryItem { ITemplate_Id = "someone_elses_item", Color = 0, Condition = 1, Durability = 1, Charges = 10 };
        store.Copies.AddRange([broken, changed, other]);
        var brokenBefore = Snapshot(broken);
        var changedBefore = Snapshot(changed);
        var otherBefore = Snapshot(other);

        Apply(store);
        Assert.Multiple(() =>
        {
            Assert.That(Snapshot(broken), Is.EqualTo(Expected(brokenBefore, copyRule)),
                "the held copy: the repaired fields at their new values, colour, condition, durability, charges, count and owner otherwise unchanged");
            Assert.That(Snapshot(changed), Is.EqualTo(changedBefore), "a copy someone changed stays exactly as it was");
            Assert.That(Snapshot(other), Is.EqualTo(otherBefore), "another item's copy");
            Assert.That(store.CopySaves, Is.EqualTo(1), "one copy saved");
        });

        Apply(store);
        Assert.That(store.CopySaves, Is.EqualTo(1), "a second run saves no copy");
    }

    /// <summary>Held copies of the five cleared charges keep their own charges (outside the owner's 1A).</summary>
    [TestCase("Ancient Vitriolic Fang", 10)]
    [TestCase("Bane_of_Life", 10)]
    [TestCase("Blackened_Granite_Shield", 5)]
    [TestCase("Burr's_Prey_Seeker", 10)]
    [TestCase("Seething_Ember", 10)]
    public void HeldCopies_OfClearedCharges_KeepTheirCharges(string id, int charges)
    {
        var store = new FakeStore();
        Parsed row = Parse(Rows.Single(r => Parse(r).Id == id));
        var template = new DbItemTemplate { Id_nb = id };
        foreach (var change in row.Changes) SetField(template, change.Field, change.Old);
        store.Items[id] = template;
        var copy = new DbInventoryItem { ITemplate_Id = id, Charges = charges, Count = 1, OwnerID = "player-a" };
        store.Copies.Add(copy);
        var before = Snapshot(copy);
        Apply(store);
        Assert.That(template.MaxCharges, Is.Zero, "the template's charge is cleared");
        Assert.That(Snapshot(copy), Is.EqualTo(before), "the held copy keeps its charges and everything else");
        Assert.That(store.CopySaves, Is.Zero);
    }

    [Test]
    public void HeldCopies_StayWhenSomeoneChangedTheTemplate()
    {
        var store = new FakeStore();
        store.Items["black_enamel2"] = new DbItemTemplate { Id_nb = "black_enamel2", Color = 12 };
        var copy = new DbInventoryItem { ITemplate_Id = "black_enamel2", Color = 0 };
        store.Copies.Add(copy);
        Apply(store);
        Assert.That(copy.Color, Is.Zero, "the template was not corrected (someone set 12), so its copies are left");
        Assert.That(store.CopySaves, Is.Zero);
    }

    [Test]
    public void EveryCopyRule_IsTheCodes()
    {
        Assert.That(Fixes.Where(f => f.Copy.Length > 0).Select(f => f.ItemId + " | " +
                string.Join(", ", f.Copy.Select(c => $"{c.Field}:{c.Old}>{c.New}"))),
            Is.EquivalentTo(CopyRows));
    }

    [Test]
    public void RepairList_RecordsItOnce()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AlreadyRan(""), Is.False);
            Assert.That(AlreadyRan("buffbot-copies,hib-keep-levels-1.2.3"), Is.False);
            Assert.That(WithRepair(""), Is.EqualTo("item-data-1.2.3"));
            Assert.That(WithRepair("buffbot-copies"), Is.EqualTo("buffbot-copies,item-data-1.2.3"));
            Assert.That(AlreadyRan(WithRepair("buffbot-copies")), Is.True);
            Assert.That(WithRepair("item-data-1.2.3"), Is.EqualTo("item-data-1.2.3"));
        });
    }
}
