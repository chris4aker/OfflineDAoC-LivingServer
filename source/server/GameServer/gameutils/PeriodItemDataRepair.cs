using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.Database;

namespace DOL.GS
{
	/// <summary>
	/// Issue #922 (owner decision 98A follow-on, 2026-12-01: fold into 1.2.3): period corrections to item rows of the world.
	/// Each row was checked against Living Server's own world and a period source; the sources are on the issue and beside
	/// each row below.
	/// <para>It ships the 1.2.x way (<see cref="Keeps.FrontierKeepLevelRepair"/>, #526): a one-time repair at start, recorded
	/// as <see cref="RepairName"/> in <c>living_server_world_repairs</c>. It runs before the skills and the loot tables are
	/// loaded, so the new spell and loot rows are read by this same start. A fresh install's world comes from the frozen base
	/// files and is repaired at its first start the same way.</para>
	/// <para>A row changes only while every field it corrects still holds the broken value listed here (a missing spell
	/// counts only while that spell is still absent), so a value a player, the owner or a later fix has set is never touched.
	/// World tables written: <c>ItemTemplate</c>, a new <c>Spell</c> row and Droom's <c>LootTemplate</c> rows.</para>
	/// <para>Copies already held (owner decision 1A on #922): a copy keeps its own colour, condition, durability and charges,
	/// so the <c>Inventory</c> rows of a corrected template (players', gamebots', vaults and consignment) are repaired too,
	/// only where the copy still holds the broken value and only once the template is right (<see cref="Fix.Copy"/>): dye
	/// bottles get their colour, the three weapons stuck at condition and durability 1 become whole (1 of 50000 would read as
	/// 1% and hit at about 1%), and charges left on a cleared charge go to 0. Nothing else of a copy changes, and no charge is
	/// ever refilled.</para>
	/// </summary>
	public static class PeriodItemDataRepair
	{
		private static readonly Logging.Logger log = Logging.LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

		/// <summary>The name in <c>living_server_world_repairs</c>.</summary>
		public const string RepairName = "item-data-1.2.3";

		public const string LogTag = "ITEM_DATA_CORRECTED";

		/// <summary>The fields a row may correct, read and written on an item template.</summary>
		public enum Field
		{
			Type_Damage, Color, SpellID, SpellID1, Charges, MaxCharges, MaxCharges1, ProcSpellID, Condition, MaxCondition,
			Durability, MaxDurability, Item_Type, Object_Type, Model,
		}

		/// <summary>
		/// One field: it goes from <paramref name="Old"/> to <paramref name="New"/>. With <paramref name="OldSpellMissing"/>
		/// the old value is a spell id that must also be absent from the Spell table.
		/// </summary>
		public sealed record Change(Field Field, int Old, int New, bool OldSpellMissing = false);

		/// <summary>
		/// One corrected item template: every change applies, or none. <see cref="Copy"/>: the changes to each held copy's own
		/// fields (Color, Condition, Durability, Charges), again all or none, made while the copy holds every old value.
		/// </summary>
		public sealed record Fix(string ItemId, string Reason, string Source, params Change[] Changes)
		{
			public Change[] Copy { get; init; } = [];
		}

		private static Change To(Field field, int old, int @new) => new(field, old, @new);
		private static Change MissingSpell(Field field, int old, int @new = 0) => new(field, old, @new, true);

		private const string PrimaShields = "Prima's Revised & Expanded guide (2002) p.361: Large Tower Shield, recipes for all realms";
		private const string SameDye = "the same-named dye of every other realm and tier in the world";
		private const string Unreferenced = "the spell id is absent from the Spell table; the reference points nowhere";

		/// <summary>Every corrected row (#922). The test <c>UT_PeriodItemDataRepair922</c> pins each one.</summary>
		public static readonly Fix[] Fixes =
		[
			// Hibernian crafted tower shields without a shield size: every other tower shield, of every realm and tier, is Large.
			new("rowan_tower_shield3", "Hibernian tower shield is Large", PrimaShields, To(Field.Type_Damage, 0, 3)),
			new("heartwood_tower_shield3", "Hibernian tower shield is Large", PrimaShields, To(Field.Type_Damage, 0, 3)),
			new("runewood_reinforced_tower_shield3", "Hibernian tower shield is Large", PrimaShields, To(Field.Type_Damage, 0, 3)),

			// Crafted dyes that applied no colour (0) or another dye's (59, royal teal).
			new("black_enamel2", "black enamel applies black", SameDye + " (74)", To(Field.Color, 0, 74)) { Copy = [To(Field.Color, 0, 74)] },
			new("blue_enamel2", "blue enamel applies blue", SameDye + " (52)", To(Field.Color, 0, 52)) { Copy = [To(Field.Color, 0, 52)] },
			new("rust_enamel2", "rust enamel applies rust", SameDye + " (49)", To(Field.Color, 0, 49)) { Copy = [To(Field.Color, 0, 49)] },
			new("rust_enamel3", "rust enamel applies rust", SameDye + " (49)", To(Field.Color, 0, 49)) { Copy = [To(Field.Color, 0, 49)] },
			new("green_cloth_dye2", "green cloth dye applies green", SameDye + " (69; 59 is royal teal)", To(Field.Color, 59, 69)) { Copy = [To(Field.Color, 59, 69)] },

			// Droom's leather Mushroom Cap: its period charge (the spell is added below). Bonus level stays 35, as on the page.
			new("Shimmering_Mushroom_Cap", "Droom's leather cap has its health regeneration charge",
				"Allakhazam item 6034 (updated 2004-08-09): Health Regen 8, self, 10 min, 3.00 s, 10 charges",
				To(Field.SpellID, 0, MushroomCapSpellId), To(Field.Charges, 0, 10), To(Field.MaxCharges, 0, 10)),

			// Ravaging Chaos Helm (Kierac the Destroyer): ten charges and no spell (owner decision 2A on #922).
			new("Shimmering_Ravaging_Chaos_Helm", "Ravaging Chaos Helm's charge has its spell",
				"Allakhazam item 10648: Imp Stat Dec, str/con decrease 56, 1 min, body, 10 charges (spell 92220)",
				To(Field.SpellID, 0, 92220)),

			// Guthlac Great Shield: the dropped copy had its charge spell in the second slot, which has no charges.
			new("2_Guthlac_Great_Shield", "Guthlac Great Shield's charge is usable",
				"Camelot Herald item 21171: Physical Health Buffer, 50% absorption, self, 10 min (spell 31233)",
				To(Field.SpellID, 0, 31233), To(Field.SpellID1, 31233, 0)),
			new("Guthlac_Great_Shield", "Guthlac Great Shield's charge names its period spell",
				"Camelot Herald item 21171 (same item); 32151 is absent from the Spell table",
				MissingSpell(Field.SpellID, 32151, 31233)),

			// Warshadow staves: three charges and no spell. All four are 331 damage, range 1500, 2.0 s.
			new("Warshadow_Staff_of_the_Void", "Warshadow staff charge has its spell",
				"Allakhazam item 2906: Direct Damage 331 Cold, 2.00 s (spell 31114)", To(Field.SpellID, 0, 31114)),
			new("Warshadow_Staff_of_Mentalism", "Warshadow staff charge has its spell",
				"Allakhazam item 3269: Direct Damage 331 Spirit, 2.00 s (spell 31115)", To(Field.SpellID, 0, 31115)),
			new("Warshadow Staff of the Enchantments", "Warshadow staff charge has its spell",
				"Allakhazam item 4425 and Camelot Herald item 12289: Direct Damage 331 Heat, range 1500, 2.00 s (spell 32032)",
				To(Field.SpellID, 0, 32032)),
			new("Shimmering_Warshadow_Staff_of_the_Enchantments", "Warshadow staff charge has its spell",
				"Allakhazam item 4425 and Camelot Herald item 12289: Direct Damage 331 Heat, range 1500, 2.00 s (spell 32032)",
				To(Field.SpellID, 0, 32032)),

			// Three weapons that broke at condition and durability 1.
			BrokenCaps("Exquisite_Avernal_Malison_Quarterstaff", "Pico's quarterstaff wears as a normal weapon"),
			BrokenCaps("Gilded_Sea_Spear", "Prima p.185: Gilded Sea Spear, an ordinary weapon of quality 100"),
			BrokenCaps("Guardians_Bow", "Prima p.190: Guardian's Bow, an ordinary weapon of quality 100"),

			// Procs that name a missing spell.
			new("Nokkvis_Vile_Slayer", "Nokkvi's Vile Slayer has its 64 damage-over-time proc",
				"the dropped copy 2_Nokkvis_Vile_Slayer (Council Nokkvi) procs 31124; 32012 is absent",
				MissingSpell(Field.ProcSpellID, 32012, 31124)),
			ClearProc("Baln`s Mephitic Bludgeoner", 32230),
			ClearProc("Dread_Bone_Spear", 32158),
			ClearProc("Exquisite_Avernal_Malison_Quarterstaff", 16000),
			ClearProc("Fate_Sealer", 32031),
			ClearProc("Shimmering_Fate_Stealer", 32031),
			ClearProc("Icy_War_Spear", 32151),
			ClearProc("Legions_Flawless_Soul_Crusher", 32181),

			// Charges that name a missing spell: the charge and its counters go.
			ClearCharge("Ancient Vitriolic Fang", 4075, 10),
			ClearCharge("Bane_of_Life", 33333, 10),
			ClearCharge("Blackened_Granite_Shield", 32190, 5),
			ClearCharge("Burr's_Prey_Seeker", 40003, 10),
			ClearCharge("Seething_Ember", 32171, 10),

			// Classic quest gear the quests tell the player to wear (Allakhazam walkthroughs, archived 2003-2004).
			Wearable("cq_charm", 24, "Thane's Blood: \"You need to wear the charm when you kill her\""),
			Wearable("cq_bandit_tunic", 25, "Bandit Camp: \"Don the bandit tunic disguise and all bandits become neutral to you\""),
			Wearable("cq_ring_av_den_dode", 35, "Better Off Buried: \"you HAVE TO wear it when you kill your target\""),
			Wearable("cq_tomte_tooth_earring", 24, "Thorgil's Daughter: \"Remember to wear the tomte tooth earring\""),
			Wearable("cq_morvalt_finger_bone_charm", 29, "Dark Essence: \"You must wear the bone around your neck\""),
			Wearable("cq_druid_s_necklace", 29, "Magical Disturbances: \"Wear the necklace\""),
			Wearable("cq_finished_skalklan_amulet", 29, "Juuso's Potion: \"The Skalklan will leave you alone as long as you wear it\""),
		];

		/// <summary>Droom's leather Mushroom Cap charge: 8 health regeneration for 10 minutes (Allakhazam 6034).</summary>
		public const int MushroomCapSpellId = 311340;

		/// <summary>The new spell row of <see cref="MushroomCapSpellId"/>. Same client effect and icon as the world's 8 regen.</summary>
		public static DbSpell MushroomCapSpell() => new()
		{
			ObjectId = MushroomCapSpellId.ToString(),
			SpellID = MushroomCapSpellId,
			ClientEffect = 8077,
			Icon = 8077,
			Name = "Mushroom Cap Health Regeneration",
			Description = "Target regenerates 8 extra health during the duration of the spell.",
			Target = "Self",
			CastTime = 3,
			Type = "HealthRegenBuff",
			Duration = 600,
			Value = 8,
			Message1 = "You feel a calmness come over you.",
			Message2 = "{0} seems calm and healthy.",
			Message3 = "Your inner peace leaves you.",
			Message4 = "{0} calmness leaves.",
			EffectGroup = 70,
			PackageID = "LivingServerItemData",
			TooltipId = 31134,
		};

		/// <summary>One loot row Droom gets when its table lacks the item.</summary>
		public sealed record Drop(string Mob, string ItemId, int Chance, string Source);

		/// <summary>
		/// Droom (Iarnvidiur's Lair) drops the leather and chain Mushroom Caps (Allakhazam bestiary 4669: Known Loot; a May
		/// 2003 comment "Dropped the Mushroom Cap"). Its loot table had no rows. The rates are the issue's source's.
		/// </summary>
		public static readonly Drop[] Drops =
		[
			new("Droom", "Shimmering_Mushroom_Cap", 25, "Allakhazam bestiary 4669 and item 6034 (leather)"),
			new("Droom", "Shimmering_Mushroom_Cap1", 12, "Allakhazam bestiary 4669 and item 9626 (chain)"),
		];

		/// <summary>The id prefix of the loot rows this repair adds, so they can be told apart (and removed).</summary>
		public const string LootIdPrefix = "ls922_";

		private static Fix BrokenCaps(string id, string source) =>
			new(id, "condition and durability are a normal weapon's", source,
				To(Field.Condition, 1, 50000), To(Field.MaxCondition, 1, 50000),
				To(Field.Durability, 1, 50000), To(Field.MaxDurability, 1, 50000))
			{
				Copy = [To(Field.Condition, 1, 50000), To(Field.Durability, 1, 50000)],
			};

		private static Fix ClearProc(string id, int spell) =>
			new(id, "proc names a missing spell", Unreferenced, MissingSpell(Field.ProcSpellID, spell));

		private static Fix ClearCharge(string id, int spell, int charges) =>
			new(id, "charge names a missing spell", Unreferenced,
				MissingSpell(Field.SpellID, spell), To(Field.Charges, charges, 0), To(Field.MaxCharges, charges, 0))
			{
				Copy = [To(Field.Charges, charges, 0)],
			};

		private static Fix Wearable(string id, int slot, string source, params Change[] more) =>
			new(id, "quest gear the quest tells you to wear", "Allakhazam walkthrough, " + source,
				new[] { To(Field.Item_Type, 40, slot) }.Concat(more).ToArray());

		/// <summary>The world rows the repair reads and writes (the world database, or a test's).</summary>
		public interface IStore
		{
			DbItemTemplate FindItem(string id);
			void SaveItem(DbItemTemplate template);
			bool SpellExists(int spellId);
			void AddSpell(DbSpell spell);
			IEnumerable<DbLootTemplate> Loot(string templateName);
			void AddLoot(DbLootTemplate row);
			IEnumerable<DbMobXLootTemplate> MobLoot(string mobName);
			void AddMobLoot(DbMobXLootTemplate row);
			/// <summary>The held copies (Inventory rows) of an item template: players', gamebots', vaults, consignment.</summary>
			IEnumerable<DbInventoryItem> HeldCopies(string templateId);
			void SaveCopy(DbInventoryItem copy);
		}

		/// <summary>What happened to one fix: corrected, already right, changed by someone (left), or not in this world.</summary>
		public enum Outcome { Corrected, AlreadyRight, Left, Missing }

		public sealed record Result(string What, Outcome Outcome, string Detail);

		public static int Get(DbItemTemplate t, Field field) => field switch
		{
			Field.Type_Damage => t.Type_Damage,
			Field.Color => t.Color,
			Field.SpellID => t.SpellID,
			Field.SpellID1 => t.SpellID1,
			Field.Charges => t.Charges,
			Field.MaxCharges => t.MaxCharges,
			Field.MaxCharges1 => t.MaxCharges1,
			Field.ProcSpellID => t.ProcSpellID,
			Field.Condition => t.Condition,
			Field.MaxCondition => t.MaxCondition,
			Field.Durability => t.Durability,
			Field.MaxDurability => t.MaxDurability,
			Field.Item_Type => t.Item_Type,
			Field.Object_Type => t.Object_Type,
			Field.Model => t.Model,
			_ => throw new ArgumentOutOfRangeException(nameof(field)),
		};

		public static int GetCopy(DbInventoryItem c, Field field) => field switch
		{
			Field.Color => c.Color,
			Field.Condition => c.Condition,
			Field.Durability => c.Durability,
			Field.Charges => c.Charges,
			_ => throw new ArgumentOutOfRangeException(nameof(field), "a copy keeps only Color, Condition, Durability and Charges"),
		};

		private static void SetCopy(DbInventoryItem c, Field field, int value)
		{
			switch (field)
			{
				case Field.Color: c.Color = value; break;
				case Field.Condition: c.Condition = value; break;
				case Field.Durability: c.Durability = value; break;
				case Field.Charges: c.Charges = value; break;
				default: throw new ArgumentOutOfRangeException(nameof(field));
			}
		}

		/// <summary>Whether a held copy is repaired: it holds every old value of the fix's copy changes. Pure.</summary>
		public static bool CopyNeedsRepair(Fix fix, DbInventoryItem copy) =>
			copy != null && fix.Copy.Length > 0 && fix.Copy.All(change => GetCopy(copy, change.Field) == change.Old);

		private static void Set(DbItemTemplate t, Field field, int value)
		{
			switch (field)
			{
				case Field.Type_Damage: t.Type_Damage = value; break;
				case Field.Color: t.Color = value; break;
				case Field.SpellID: t.SpellID = value; break;
				case Field.SpellID1: t.SpellID1 = value; break;
				case Field.Charges: t.Charges = value; break;
				case Field.MaxCharges: t.MaxCharges = value; break;
				case Field.MaxCharges1: t.MaxCharges1 = value; break;
				case Field.ProcSpellID: t.ProcSpellID = value; break;
				case Field.Condition: t.Condition = value; break;
				case Field.MaxCondition: t.MaxCondition = value; break;
				case Field.Durability: t.Durability = value; break;
				case Field.MaxDurability: t.MaxDurability = value; break;
				case Field.Item_Type: t.Item_Type = value; break;
				case Field.Object_Type: t.Object_Type = value; break;
				case Field.Model: t.Model = value; break;
				default: throw new ArgumentOutOfRangeException(nameof(field));
			}
		}

		/// <summary>
		/// What this fix does to this template: <see cref="Outcome.Corrected"/> only when every change still holds its old
		/// value (and every missing spell is still missing). Pure apart from <paramref name="spellExists"/>.
		/// </summary>
		public static Outcome Plan(Fix fix, DbItemTemplate template, Func<int, bool> spellExists)
		{
			if (template == null)
				return Outcome.Missing;
			if (fix.Changes.All(change => Get(template, change.Field) == change.New))
				return Outcome.AlreadyRight;
			bool allOld = fix.Changes.All(change =>
				Get(template, change.Field) == change.Old && (!change.OldSpellMissing || !spellExists(change.Old)));
			return allOld ? Outcome.Corrected : Outcome.Left;
		}

		/// <summary>Applies every fix, the new spell and Droom's drops to the store. Returns what each did. Running it again
		/// changes nothing.</summary>
		public static List<Result> Apply(IStore store)
		{
			var results = new List<Result>();

			if (store.FindItem("Shimmering_Mushroom_Cap") == null)
				results.Add(new($"spell {MushroomCapSpellId}", Outcome.Missing, "no Shimmering_Mushroom_Cap in this world; not added"));
			else if (store.SpellExists(MushroomCapSpellId))
				results.Add(new($"spell {MushroomCapSpellId}", Outcome.AlreadyRight, "already in the Spell table"));
			else
			{
				store.AddSpell(MushroomCapSpell());
				results.Add(new($"spell {MushroomCapSpellId}", Outcome.Corrected, "added: Mushroom Cap Health Regeneration, 8 for 10 min"));
			}

			foreach (Fix fix in Fixes)
			{
				DbItemTemplate template = store.FindItem(fix.ItemId);
				Outcome outcome = Plan(fix, template, store.SpellExists);
				string detail = string.Join(" ", fix.Changes.Select(change =>
					$"{change.Field}={(template == null ? "?" : Get(template, change.Field).ToString())}" +
					(outcome == Outcome.Corrected ? $"->{change.New}" : string.Empty)));
				if (outcome == Outcome.Corrected)
				{
					foreach (Change change in fix.Changes)
						Set(template, change.Field, change.New);
					store.SaveItem(template);
				}
				// Held copies, once the template is right (corrected now or before); a copy someone changed is left alone.
				int copies = 0;
				if (fix.Copy.Length > 0 && outcome is Outcome.Corrected or Outcome.AlreadyRight)
					foreach (DbInventoryItem copy in store.HeldCopies(fix.ItemId))
					{
						if (!CopyNeedsRepair(fix, copy)) continue;
						foreach (Change change in fix.Copy)
							SetCopy(copy, change.Field, change.New);
						store.SaveCopy(copy);
						copies++;
					}
				results.Add(new(fix.ItemId, outcome, detail + (fix.Copy.Length > 0 ? $" copies={copies}" : string.Empty)));
			}

			foreach (Drop drop in Drops)
			{
				string what = $"loot {drop.Mob}/{drop.ItemId}";
				if (store.FindItem(drop.ItemId) == null)
				{
					results.Add(new(what, Outcome.Missing, "no such item in this world"));
					continue;
				}
				DbMobXLootTemplate link = store.MobLoot(drop.Mob).FirstOrDefault();
				string table = link?.LootTemplateName ?? drop.Mob;
				if (store.Loot(table).Any(row => string.Equals(row.ItemTemplateID, drop.ItemId, StringComparison.OrdinalIgnoreCase)))
				{
					results.Add(new(what, Outcome.AlreadyRight, $"table {table} has it"));
					continue;
				}
				if (link == null)
					store.AddMobLoot(new DbMobXLootTemplate { ObjectId = LootIdPrefix + drop.Mob, MobName = drop.Mob, LootTemplateName = table, DropCount = 1 });
				store.AddLoot(new DbLootTemplate
				{
					ObjectId = LootIdPrefix + table + "_" + drop.ItemId,
					TemplateName = table,
					ItemTemplateID = drop.ItemId,
					Chance = drop.Chance,
					Count = 1,
				});
				results.Add(new(what, Outcome.Corrected, $"table {table} chance={drop.Chance}"));
			}
			return results;
		}

		public static string Line(Result result) =>
			$"{LogTag} item=\"{result.What}\" outcome={result.Outcome} {result.Detail}".TrimEnd();

		/// <summary>Whether this world's repair list already has the repair. Pure.</summary>
		public static bool AlreadyRan(string repairs) =>
			(repairs ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Contains(RepairName, StringComparer.OrdinalIgnoreCase);

		/// <summary>The repair list with this repair added. Pure.</summary>
		public static string WithRepair(string repairs) =>
			AlreadyRan(repairs) ? repairs : string.IsNullOrWhiteSpace(repairs) ? RepairName : repairs.Trim() + "," + RepairName;

		/// <summary>From the server start, after the server properties and before the skills and loot load. Never stops the
		/// start: on an error nothing is recorded and it is tried again next start.</summary>
		public static bool Run()
		{
			try
			{
				if (AlreadyRan(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS))
					return true;
				List<Result> results = Apply(new WorldStore());
				foreach (Result result in results)
					log.Info(Line(result));
				log.Info($"{LogTag} done corrected={results.Count(r => r.Outcome == Outcome.Corrected)} " +
					$"alreadyRight={results.Count(r => r.Outcome == Outcome.AlreadyRight)} " +
					$"left={results.Count(r => r.Outcome == Outcome.Left)} missing={results.Count(r => r.Outcome == Outcome.Missing)}");
				MarkDone();
			}
			catch (Exception exception)
			{
				log.Error($"{LogTag} the item rows could not be corrected; tried again next start", exception);
			}
			return true;
		}

		private static void MarkDone()
		{
			string done = WithRepair(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS);
			DbServerProperty row = DOLDB<DbServerProperty>.SelectObject(DB.Column("Key").IsEqualTo(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS_KEY));
			if (row != null)
			{
				row.Value = done;
				GameServer.Database.SaveObject(row);
			}
			ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS = done;
		}

		/// <summary>The world database.</summary>
		public sealed class WorldStore : IStore
		{
			public DbItemTemplate FindItem(string id) => GameServer.Database.FindObjectByKey<DbItemTemplate>(id);
			public void SaveItem(DbItemTemplate template) => GameServer.Database.SaveObject(template);
			public bool SpellExists(int spellId) =>
				DOLDB<DbSpell>.SelectObject(DB.Column("SpellID").IsEqualTo(spellId)) != null;
			public void AddSpell(DbSpell spell) => GameServer.Database.AddObject(spell);
			public IEnumerable<DbLootTemplate> Loot(string templateName) =>
				DOLDB<DbLootTemplate>.SelectObjects(DB.Column("TemplateName").IsEqualTo(templateName));
			public void AddLoot(DbLootTemplate row) => GameServer.Database.AddObject(row);
			public IEnumerable<DbMobXLootTemplate> MobLoot(string mobName) =>
				DOLDB<DbMobXLootTemplate>.SelectObjects(DB.Column("MobName").IsEqualTo(mobName));
			public void AddMobLoot(DbMobXLootTemplate row) => GameServer.Database.AddObject(row);
			public IEnumerable<DbInventoryItem> HeldCopies(string templateId) =>
				DOLDB<DbInventoryItem>.SelectObjects(DB.Column("ITemplate_Id").IsEqualTo(templateId));
			public void SaveCopy(DbInventoryItem copy) => GameServer.Database.SaveObject(copy);
		}
	}
}
