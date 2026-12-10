using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using DOL.Database;

namespace DOL.GS.ServerProperties
{
	/// <summary>
	/// New Living Server defaults for worlds that already ran an earlier build. The server keeps a stored row as it is, so a
	/// changed default would never reach such a world. Once per build, on its first start, rows the server itself wrote with
	/// the old default and never changed (Value and DefaultValue both the old default) get the new one. Rows the launcher
	/// wrote (DefaultValue empty) and rows with any other value are the player's choice and are left alone. The version row
	/// records the last build whose changes ran.
	/// - Beta 1.1 (the talking update): bot voices, bot memory and grats on.
	/// - Beta 1.1.2 (a r/daoc report, owner 2026-11-03): power regeneration 1.5 times the classic rate, and no halving below
	///   50% power, for players and bots alike.
	/// - Beta 1.1.2, raid sizing revision (PR #75, 2026-11-05): the win-rate sizing defaults changed between test builds
	///   (step 5 -> 10, largest 100 or 150 -> 200, smallest 60 -> 70), and a test copy kept the old step from its first
	///   build. "1.1.2.1" because worlds that ran any 1.1.2 build have already recorded "1.1.2".
	/// - 1.2 (owner 2026-11-12): a realm's automatic raids every 240 minutes instead of 150 (the tale, then the call).
	/// - 1.2, every feature on (owner 2026-11-16: "all our living server features should be in by default if someone
	///   downloads our installer"): bot guilds, personalities, the Server life parts that were off (firsts, death, alarms,
	///   nemesis, breaks, body language), the real-clock bot schedule, and Crafting 2.0's gamebot side (crafters, craft
	///   orders, upkeep, luxury spending, siege supply, commerce, crafting social life). "1.2.0.1" because worlds that ran
	///   an earlier 1.2 build have already recorded "1.2". A player who had switched one of these on and back off in the
	///   launcher, on a row the server wrote, can't be told from an untouched row (the launcher kept the server's
	///   DefaultValue until 1.2): that row moves once, and the player's next choice in the tab is kept from then on, because
	///   the launcher now clears DefaultValue on every save.
	/// - 1.2, Galladoria's Earthmenders (owner 2026-11-18, "Mutual heal off"): they no longer heal each other by default.
	///   "1.2.0.2" because worlds that ran an earlier 1.2 build have already recorded "1.2.0.1".
	/// - 1.2.1 (owner 2026-11-21: "set the server settings so the 'bot schedule' based on time or sessions is off by
	///   default"): the bot schedule is off again, so the whole roster is online. A world whose row the server wrote as clock
	///   (1.2.0.1's change, or a fresh 1.2 world) moves to off; a mode the player chose in the launcher is kept.
	/// - 1.2.3 (owner 2026-11-24, #598 option A): the Bot Goals default shares. Levels 1-19 go from 60/40/0/0 to 55/35/0/10
	///   (solo/group/RvR/battlegrounds) and levels 20-49 from 35/35/15/15 to 30/30/15/25. They live in a file
	///   (bot-goals.json), not a database row: a world whose saved file still holds exactly the 1.2.2 defaults moves once
	///   (<see cref="FileChanges"/>); a file with any other values is the player's choice and is left alone, and a world with
	///   no file already uses the new defaults.
	/// - 1.2.3 raid auto-size (#858, owner 2026-11-29 and 2026-12-01, 2A/3A): a win trims 5 points instead of 10 (a loss
	///   adds 10 and a win that needed the Special Forces adds 5, two new settings), and the smallest size is 100% of the
	///   period size instead of 70%. "1.2.3.1" because worlds that ran a 1.2.3 release candidate have already recorded
	///   "1.2.3". The auto-size itself carries on from the world's raid ledger (RealmRaidRecord).
	/// - 1.2.3, the core living world locked on (#1096, owner 2026-12-04, 1A and 2A): the launcher no longer shows these
	///   switches, and a world where any of them is off (whoever wrote the row, the player's choice included) gets it back on
	///   once (<see cref="Locks"/>). "1.2.3.2" because worlds that ran an earlier 1.2.3 build have already recorded "1.2.3.1".
	///   The code behind each "off" stays (3A).
	/// - 1.2.3, Setup's frozen rows (#1124, owner decision A 2026-12-05): Setup's recommended settings (Living Server 1.2 to
	///   1.2.3 rc) wrote every Living Server row with DefaultValue '', the player's-choice mark, so none of the changes above
	///   reached an installer world. Once, the rows of Setup's own write (strictly identified, <see cref="PlanSetupRepair"/>;
	///   any doubt leaves the world alone) get their DefaultValue back: a row holding the current default is marked
	///   untouched, and a row holding an earlier shipped default (this table's history) moves to the current default. "1.2.3.3" because worlds that ran an earlier 1.2.3 build have already recorded "1.2.3.2".
	/// - 1.2.3, the suggested XP ranges by default (#1144, owner 2026-12-05, A): xp_rate_by_level and bot_xp_rate_by_level
	///   move from the untouched empty default to the suggested ranges. "1.2.3.4" because rc.7 worlds recorded "1.2.3.3".
	/// - 1.3, release at the battleground spawn keep (#1149, owner 2026-12-09, 8A): bg_release_to_portal_keep goes on, so a
	///   player under the level cap who dies in a battleground releases at their realm's spawn keep there. A world whose row
	///   still holds the untouched off moves once; a row someone set is kept.
	/// A key can change in more than one build. The changes are applied in order, each one seeing the rows as the earlier
	/// ones left them, so a world that skipped builds ends on the newest default (a 1.1.4 world's untouched off schedule
	/// goes off -> clock -> off and so stays off).
	/// </summary>
	public static class LivingServerSettingsUpgrade
	{
		private static readonly Logging.Logger log = Logging.LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

		/// <summary>The newest build with a changed default (the highest <see cref="Change.Since"/>).</summary>
		public const string Version = "1.3";

		/// <summary>One changed default: since which build, the setting, and its old and new default as the server stores them.</summary>
		public sealed record Change(string Since, string Key, string OldDefault, string NewDefault);

		// One line per changed default, oldest build first.
		public static readonly Change[] Changes =
		[
			new("1.1", "bot_voices_enabled", "False", "True"),
			new("1.1", "bot_living_memory", "False", "True"),
			new("1.1", "bot_living_grats", "False", "True"),
			new("1.1.2", "mana_regen_amount_modifier", "1", "1.5"),
			new("1.1.2", "mana_regen_amount_halved_below_50_percent", "True", "False"),
			// Owner 2026-11-04, after the playtest: at 900 bots a realm, 1 gave 6.4 lines a minute in Albion mid-morning.
			new("1.1.2", "bot_voices_chat_rate", "1", "2"),
			// Raid win-rate sizing (RealmRaidRecruitmentPolicy), every default an earlier test build wrote. Unchanged since
			// they first shipped: realm_raid_target_win_percent (67) and realm_raid_start_size_percent (125); the loss step
			// is derived from the win step, not a setting.
			new("1.1.2.1", "realm_raid_win_trim_percent", "5", "10"),
			new("1.1.2.1", "realm_raid_largest_size_percent", "100", "200"),
			new("1.1.2.1", "realm_raid_largest_size_percent", "150", "200"),
			new("1.1.2.1", "realm_raid_smallest_size_percent", "60", "70"),
			// 1.2 (owner 2026-11-12): every raid has its tale and its call, so a realm's raids come every four hours, not 2.5.
			new("1.2", "realm_raid_schedule_minutes", "150", "240"),
			// 1.2 (owner 2026-11-16): every Living Server feature on by default. Diagnostics, the classic crafting rules, the
			// epic encounter options and the Sluaghbinder edition switch keep their values (docs/CRAFTING.md, AGENTS.md).
			new("1.2.0.1", "bot_guilds_enabled", "False", "True"),
			new("1.2.0.1", "bot_personalities_enabled", "False", "True"),
			new("1.2.0.1", "bot_living_firsts", "False", "True"),
			new("1.2.0.1", "bot_living_death", "False", "True"),
			new("1.2.0.1", "bot_living_alarms", "False", "True"),
			new("1.2.0.1", "bot_living_nemesis", "False", "True"),
			new("1.2.0.1", "bot_living_breaks", "False", "True"),
			new("1.2.0.1", "bot_living_body_language", "False", "True"),
			new("1.2.0.1", "bot_schedule_mode", "off", "clock"),
			new("1.2.0.1", "bot_crafters", "False", "True"),
			new("1.2.0.1", "bot_craft_orders", "False", "True"),
			new("1.2.0.1", "bot_upkeep", "False", "True"),
			new("1.2.0.1", "bot_luxury_spending", "False", "True"),
			new("1.2.0.1", "bot_siege_supply", "False", "True"),
			new("1.2.0.1", "bot_crafter_commerce", "False", "True"),
			new("1.2.0.1", "bot_crafting_social", "False", "True"),
			// 1.2 (owner 2026-11-18, "Mutual heal off"): with the Earthmenders healing each other the bot raid can't kill them
			// (build b1b6846: 1.44M damage in 48 minutes, none below 99%). The class puzzle and the other epic options stay.
			new("1.2.0.2", "epic_earthmender_mutual_heal", "True", "False"),
			// 1.2.1 (owner 2026-11-21: "set the server settings so the 'bot schedule' based on time or sessions is off by
			// default"): the whole roster online, no time-of-day or session schedule. bot_living_breaks is a separate feature
			// and stays on.
			new("1.2.1", "bot_schedule_mode", "clock", "off"),
			// 1.2.3 (owner 2026-11-25, #641: the product is "DAoC - Living Server"): the welcome messages name it. A world
			// whose messages were edited keeps its own text.
			new("1.2.3", "motd", "Welcome back to Offline DAoC. Adventure alone or alongside autonomous player bots across the three realms.", "Welcome back to DAoC - Living Server. Adventure alone or alongside autonomous player bots across the three realms."),
			new("1.2.3", "starting_msg", "Welcome to Offline DAoC, a private Classic and Shrouded Isles world built to play alone or with player bot companions.", "Welcome to DAoC - Living Server, a private Classic and Shrouded Isles world built to play alone or with player bot companions."),
			// 1.2.3 raid auto-size (#858): -5 a win, +10 a loss (a new setting), +5 a win with the Special Forces (a new setting),
			// never under 100% of the period size (owner decision 2A, 2026-12-01).
			new("1.2.3.1", "realm_raid_win_trim_percent", "10", "5"),
			new("1.2.3.1", "realm_raid_smallest_size_percent", "70", "100"),
			// 1.2.3, the suggested XP ranges by default (#1144, owner 2026-12-05, decision A): a world whose rows still hold the
			// untouched empty default moves once; a range the player set is kept. A launcher save that cleared the ranges to
			// empty can't be told from an untouched row and moves once too (as 1.2.0.1). After SetupRepairSince, so Setup's rows
			// (already at these ranges) are never touched.
			new("1.2.3.4", SetupPlayerXpKey, "", SetupPlayerXp),
			new("1.2.3.4", SetupBotXpKey, "", SetupBotXp),
			// 1.3 (owner 2026-12-09, #1149, 8A): a player under the level cap who dies in a battleground releases at their
			// realm's spawn keep there (guarded since #878), as gamebots do, instead of porting back in from their bind.
			new("1.3", "bg_release_to_portal_keep", "False", "True"),
		];

		/// <summary>
		/// #1096: a core living-world setting locked on: since which build, the key and its locked value. With <paramref name="OnlyFrom"/> set (a switch with more
		/// than one "on" value), only a row holding that value moves (owner 2A: only what was turned off comes back on).
		/// </summary>
		public sealed record Lock(string Since, string Key, string Value, string OnlyFrom = null);

		/// <summary>
		/// #1096 (owner 2026-12-04, 1A/2A): the core living world, always on. Each runs once, on a world that recorded an older
		/// build, and moves the row from any other value (unlike <see cref="Changes"/>, which only move an untouched old
		/// default). The launcher no longer shows these switches and always writes them on (LauncherSettingsCatalog.LockedOn).
		/// </summary>
		public static readonly Lock[] Locks =
		[
			new("1.2.3.2", "bot_voices_enabled", "True"),
			new("1.2.3.2", "bot_living_memory", "True"),
			new("1.2.3.2", "bot_living_grats", "True"),
			new("1.2.3.2", "bot_living_firsts", "True"),
			new("1.2.3.2", "bot_living_death", "True"),
			new("1.2.3.2", "bot_living_deeds", "True"),
			new("1.2.3.2", "bot_living_rumours", "True"),
			new("1.2.3.2", "bot_living_nemesis", "True"),
			new("1.2.3.2", "bot_living_alarms", "True"),
			new("1.2.3.2", "bot_personalities_enabled", "True"),
			new("1.2.3.2", "bot_skill_profiles", "True"),
			new("1.2.3.2", "bot_place_knowledge", "True"),
			new("1.2.3.2", "bot_movement_habits", "True"),
			new("1.2.3.2", "bot_living_milestones", "True"),
			new("1.2.3.2", "bot_living_body_language", "True"),
			new("1.2.3.2", "bot_era_class_shares", "True"),
			new("1.2.3.2", "bot_era_builds", "True"),
			new("1.2.3.2", "bot_nolifer_buffbot_era_conc_range", "True"),
			new("1.2.3.2", "bot_guild_social", "True"),
			new("1.2.3.2", "bot_guild_recruit_player", "True"),
			new("1.2.3.2", "bot_guild_claims_keeps", "True"),
			new("1.2.3.2", "bot_guild_economy", "True"),
			new("1.2.3.2", "bot_guild_alliances", "True"),
			new("1.2.3.2", "bot_player_guild_economy", "True"),
			new("1.2.3.2", "bot_crafters", "True"),
			new("1.2.3.2", "bot_craft_orders", "True"),
			// Classic and Doubled are both "on" and stay a choice; only Off comes back on, to the default (owner review of #1101).
			new("1.2.3.2", "realm_commissions", "doubled", OnlyFrom: "off"),
			new("1.2.3.2", "bot_death_animation", "True"),
		];

		/// <summary>The locked keys, each once.</summary>
		public static readonly string[] LockedOn = Locks.Select(entry => entry.Key).Distinct().ToArray();

		/// <summary>The locks to apply on a world that recorded <paramref name="doneVersion"/>: each key whose stored row holds anything
		/// but its locked value (or, for a lock with <see cref="Lock.OnlyFrom"/>, holds that value). A key with no row already reads
		/// its (on) default. Pure.</summary>
		public static Lock[] PlanLocks(string doneVersion, IReadOnlyDictionary<string, (string Value, string DefaultValue)> rows)
		{
			System.Version done = Parse(doneVersion);
			return Locks.Where(entry => Parse(entry.Since) > done && rows.TryGetValue(entry.Key, out var row) &&
			                            Moves(entry, row.Value)).ToArray();
		}

		/// <summary>Whether a lock moves a row holding <paramref name="stored"/>. Pure.</summary>
		public static bool Moves(Lock entry, string stored) =>
			entry.OnlyFrom != null ? SameStoredValue(stored, entry.OnlyFrom) : !SameStoredValue(stored, entry.Value);

		/// <summary>#1124: the build whose start repairs the rows Setup wrote with DefaultValue '' (once).</summary>
		public const string SetupRepairSince = "1.2.3.3";

		/// <summary>The XP-by-level ranges Setup's recommended settings write (the launcher's SocialExpansionSettings.Suggested*):
		/// Setup's fingerprint, since a launcher save writes these rows only when they change.</summary>
		public const string SetupPlayerXpKey = "xp_rate_by_level", SetupBotXpKey = "bot_xp_rate_by_level";
		public const string SetupPlayerXp = "1-19:3;20-34:5;35-50:12", SetupBotXp = "1-19:1.5;20-34:2.5;35-50:6";

		/// <summary>Setup in 1.2 to 1.2.2 wrote 67 or 68 rows: about 38 once the two XP ranges and the locked keys are left out.</summary>
		public const int SetupBatchMinimum = 30;

		/// <summary>At least this share of the counted rows must hold a shipped default (Setup's recommended settings are the defaults).</summary>
		public const double SetupBatchKnownShare = 0.9;

		/// <summary>A stored row as the Setup repair reads it.</summary>
		public sealed record StoredRow(string Value, string DefaultValue, DateTime Updated);

		/// <summary>One repaired row: its new Value and DefaultValue, and the value it held.</summary>
		public sealed record SetupRepair(string Key, string Value, string DefaultValue, string Was);

		/// <summary>
		/// #1124 (owner decision A, 2026-12-05): the rows Setup wrote with DefaultValue '' and nobody changed since, given every
		/// stored row and each setting's code default (as a fresh row stores it). Pure. Any doubt leaves the world alone, and
		/// <paramref name="verdict"/> says why (logged as SETTINGS_SETUP_REPAIR).
		/// - The rows looked at: DefaultValue '' and a non-empty code default (an empty DefaultValue is the untouched default of
		///   a setting whose default is empty), plus the two XP-range rows; never a locked key (<see cref="LockedOn"/>: every
		///   launcher save since #1096 rewrites those, and the lock pass handles them).
		/// - Only the group at the earliest LastTimeRowUpdated among those rows is a candidate, never a later group: Setup is
		///   always the first writer, so a later save of the player's is never taken for it.
		/// - That group must hold both XP-range rows at Setup's suggested ranges (Setup writes both in the same transaction),
		///   at least <see cref="SetupBatchMinimum"/> other rows, and at least <see cref="SetupBatchKnownShare"/> of those at a
		///   shipped default (the current code default, or an old or new default of <see cref="Changes"/>).
		/// - Then a row holding the current default gets it as DefaultValue, and a row holding an earlier default gets the
		///   current default as Value and DefaultValue. Any other value, the XP ranges and every row outside the group are kept.
		/// </summary>
		public static SetupRepair[] PlanSetupRepair(string doneVersion, IReadOnlyDictionary<string, StoredRow> rows,
			IReadOnlyDictionary<string, string> codeDefaults, out string verdict)
		{
			if (Parse(SetupRepairSince) <= Parse(doneVersion))
			{
				verdict = "already ran";
				return [];
			}
			var locked = new HashSet<string>(LockedOn, StringComparer.OrdinalIgnoreCase);
			var candidates = rows
				.Where(row => !locked.Contains(row.Key) && codeDefaults.TryGetValue(row.Key, out string current) &&
				              string.IsNullOrWhiteSpace(row.Value.DefaultValue) && (!string.IsNullOrWhiteSpace(current) || IsXpKey(row.Key)))
				.ToArray();
			if (candidates.Length == 0)
			{
				verdict = "left alone: no rows marked as the player's choice";
				return [];
			}
			DateTime first = candidates.Min(row => row.Value.Updated);
			var group = candidates.Where(row => row.Value.Updated == first).ToArray();
			bool playerXp = group.Any(row => string.Equals(row.Key, SetupPlayerXpKey, StringComparison.OrdinalIgnoreCase) && row.Value.Value?.Trim() == SetupPlayerXp);
			bool botXp = group.Any(row => string.Equals(row.Key, SetupBotXpKey, StringComparison.OrdinalIgnoreCase) && row.Value.Value?.Trim() == SetupBotXp);
			if (!playerXp || !botXp)
			{
				verdict = $"left alone: the earliest group ({group.Length} rows) lacks Setup's two XP ranges";
				return [];
			}
			var counted = group.Where(row => !IsXpKey(row.Key)).ToArray();
			int known = counted.Count(row => IsShippedDefault(row.Key, row.Value.Value, codeDefaults[row.Key]));
			if (counted.Length < SetupBatchMinimum || known < SetupBatchKnownShare * counted.Length)
			{
				verdict = $"left alone: the earliest group has {counted.Length} counted rows, {known} at a shipped default " +
				          $"(needs {SetupBatchMinimum} and {SetupBatchKnownShare:P0})";
				return [];
			}
			var repairs = new List<SetupRepair>();
			foreach (var (key, row) in counted.OrderBy(row => row.Key, StringComparer.Ordinal))
			{
				string current = codeDefaults[key];
				if (!IsShippedDefault(key, row.Value, current))
					continue;
				repairs.Add(SameStoredValue(row.Value, current)
					? new SetupRepair(key, row.Value, current, row.Value)
					: new SetupRepair(key, current, current, row.Value));
			}
			verdict = $"Setup write of {counted.Length} counted rows, {known} at a shipped default";
			return repairs.ToArray();
		}

		private static bool IsXpKey(string key) =>
			string.Equals(key, SetupPlayerXpKey, StringComparison.OrdinalIgnoreCase) || string.Equals(key, SetupBotXpKey, StringComparison.OrdinalIgnoreCase);

		/// <summary>The current default, or a default this table records as shipped earlier (an old or a new default of a change).</summary>
		public static bool IsShippedDefault(string key, string value, string currentDefault) =>
			SameStoredValue(value, currentDefault) ||
			Changes.Any(change => string.Equals(change.Key, key, StringComparison.OrdinalIgnoreCase) &&
			                      (SameStoredValue(value, change.OldDefault) || SameStoredValue(value, change.NewDefault)));

		/// <summary>A changed default kept in a settings file rather than a database row: since which build, and the file.</summary>
		public sealed record FileChange(string Since, string File, string Description);

		/// <summary>One line per changed file default, oldest build first. Each runs once, on a world that recorded an older build.</summary>
		public static readonly FileChange[] FileChanges =
		[
			// 1.2.3 (#598 option A): 1-19 60/40/0/0 -> 55/35/0/10, 20-49 35/35/15/15 -> 30/30/15/25 (BotGoalSettings).
			new("1.2.3", DAoCLivingServer.Configuration.BotGoalSettings.FileName, "Bot Goals default shares (battlegrounds 10% at 15-19, 25% at 20-35)"),
		];

		/// <summary>The file changes still to run on a world that recorded <paramref name="doneVersion"/>. Pure.</summary>
		public static FileChange[] PlanFileChanges(string doneVersion)
		{
			System.Version done = Parse(doneVersion);
			return FileChanges.Where(change => Parse(change.Since) > done).ToArray();
		}

		/// <summary>The 1.1 keys (switched on), kept for callers of the first version.</summary>
		public static readonly string[] TurnedOn = Changes.Where(change => change.Since == "1.1").Select(change => change.Key).ToArray();

		/// <summary>
		/// The changes to apply, in order, given the version row's value and each key's stored (Value, DefaultValue). Pure. A
		/// build is applied when it is newer than the recorded one; an empty or unreadable record means none has run yet.
		/// Each change is checked against a working copy of the rows as the earlier planned changes left them (a planned
		/// change sets that key's Value and DefaultValue to its new default), so a key changed by two builds can be planned
		/// twice; its last planned change gives its final value.
		/// </summary>
		public static Change[] PlanChanges(string doneVersion, IReadOnlyDictionary<string, (string Value, string DefaultValue)> rows)
		{
			System.Version done = Parse(doneVersion);
			// The same key matching as the rows given (the server's own dictionary may ignore case).
			var working = new Dictionary<string, (string Value, string DefaultValue)>(
				rows is Dictionary<string, (string Value, string DefaultValue)> given ? given.Comparer : StringComparer.Ordinal);
			foreach (var stored in rows)
				working[stored.Key] = stored.Value;
			var planned = new List<Change>();
			foreach (Change change in Changes)
			{
				if (Parse(change.Since) <= done || !working.TryGetValue(change.Key, out var row) ||
				    !SameStoredValue(row.Value, change.OldDefault) || !SameStoredValue(row.DefaultValue, change.OldDefault))
					continue;
				planned.Add(change);
				working[change.Key] = (change.NewDefault, change.NewDefault);
			}
			return planned.ToArray();
		}

		/// <summary>The keys <see cref="PlanChanges"/> would change, each once, in the order first planned. Pure.</summary>
		public static string[] Plan(string doneVersion, IReadOnlyDictionary<string, (string Value, string DefaultValue)> rows) =>
			PlanChanges(doneVersion, rows).Select(change => change.Key).Distinct().ToArray();

		/// <summary>The same stored setting: equal text ignoring case, or the same number ("1" and "1.0").</summary>
		public static bool SameStoredValue(string stored, string expected)
		{
			if (stored == null || expected == null) return false;
			if (string.Equals(stored.Trim(), expected, StringComparison.OrdinalIgnoreCase)) return true;
			return double.TryParse(stored.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double a) &&
			       double.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out double b) && a == b;
		}

		private static System.Version Parse(string version) =>
			System.Version.TryParse(version?.Trim(), out System.Version parsed) ? parsed : new System.Version(0, 0);

		/// <summary>#1124: <see cref="PlanSetupRepair"/> on the loaded rows, before the default changes (so they see the repaired rows).</summary>
		private static void ApplySetupRepair(IDictionary<string, Tuple<ServerPropertyAttribute, FieldInfo, DbServerProperty>> properties, string doneVersion)
		{
			if (Parse(SetupRepairSince) <= Parse(doneVersion))
				return;
			var rows = properties.Where(entry => entry.Value.Item3.IsPersisted)
				.ToDictionary(entry => entry.Key, entry => new StoredRow(entry.Value.Item3.Value, entry.Value.Item3.DefaultValue, entry.Value.Item3.LastTimeRowUpdated));
			var defaults = properties.Where(entry => entry.Value.Item1.DefaultValue != null)
				.ToDictionary(entry => entry.Key, entry => Properties.NewDefaultRow(entry.Value.Item1).DefaultValue);
			SetupRepair[] repairs = PlanSetupRepair(doneVersion, rows, defaults, out string verdict);
			log.Info($"SETTINGS_SETUP_REPAIR rows={repairs.Length} moved={repairs.Count(r => r.Value != r.Was)} ({verdict}; #1124)");
			var provider = new CultureInfo("en-US", false).NumberFormat;
			foreach (SetupRepair repair in repairs)
			{
				var (attribute, field, row) = properties[repair.Key];
				row.Value = repair.Value;
				row.DefaultValue = repair.DefaultValue;
				GameServer.Database.SaveObject(row);
				if (repair.Value != repair.Was)
				{
					field.SetValue(null, Convert.ChangeType(repair.Value, attribute.DefaultValue.GetType(), provider));
					log.Info($"Living Server {SetupRepairSince}: {repair.Key} set to the current default {repair.Value} (Setup wrote the earlier " +
					         $"default {repair.Was} and it was never changed; change it in the launcher's Settings tab)");
				}
			}
		}

		/// <summary>From InitProperties, after every property is loaded.</summary>
		public static void Apply(IDictionary<string, Tuple<ServerPropertyAttribute, FieldInfo, DbServerProperty>> properties)
		{
			try
			{
				if (!properties.TryGetValue(Properties.LIVING_SERVER_SETTINGS_VERSION_KEY, out var version))
					return;
				ApplySetupRepair(properties, version.Item3.Value);
				var rows = Changes.Select(change => change.Key).Distinct().Where(properties.ContainsKey)
					.ToDictionary(key => key, key => (properties[key].Item3.Value, properties[key].Item3.DefaultValue));
				var provider = new CultureInfo("en-US", false).NumberFormat;
				// One write and one log line per key: a key planned by more than one build takes its last change's new default.
				foreach (var planned in PlanChanges(version.Item3.Value, rows).GroupBy(change => change.Key))
				{
					Change first = planned.First(), last = planned.Last();
					var (attribute, field, row) = properties[planned.Key];
					string builds = string.Join(", ", planned.Select(change => change.Since));
					if (SameStoredValue(row.Value, last.NewDefault) && SameStoredValue(row.DefaultValue, last.NewDefault))
					{
						// e.g. a 1.1.4 world's untouched schedule: off -> clock (1.2.0.1) -> off (1.2.1), already the newest default.
						log.Info($"Living Server {builds}: {planned.Key} keeps {last.NewDefault}, already the newest default");
						continue;
					}
					object value = Convert.ChangeType(last.NewDefault, attribute.DefaultValue.GetType(), provider);
					row.Value = last.NewDefault;
					row.DefaultValue = last.NewDefault;
					GameServer.Database.SaveObject(row);
					field.SetValue(null, value);
					log.Info($"Living Server {builds}: {planned.Key} set to the new default {last.NewDefault} (was the untouched old default " +
					         $"{first.OldDefault}; change it in the launcher's Settings tab)");
				}
				// #1096: the locked core features back on, from any value, once.
				var lockRows = LockedOn.Where(properties.ContainsKey)
					.ToDictionary(key => key, key => (properties[key].Item3.Value, properties[key].Item3.DefaultValue));
				foreach (Lock entry in PlanLocks(version.Item3.Value, lockRows))
				{
					var (attribute, field, row) = properties[entry.Key];
					string was = row.Value;
					row.Value = entry.Value;
					row.DefaultValue = entry.Value;
					GameServer.Database.SaveObject(row);
					field.SetValue(null, Convert.ChangeType(entry.Value, attribute.DefaultValue.GetType(), provider));
					log.Info($"Living Server {entry.Since}: {entry.Key} set to {entry.Value} (was {was}); a core living-world feature, " +
					         "always on from 1.2.3 (#1096)");
				}
				foreach (FileChange change in PlanFileChanges(version.Item3.Value))
				{
					if (change.File == DAoCLivingServer.Configuration.BotGoalSettings.FileName && AutonomousBotGoalPolicy.UpgradeUntouchedDefaults())
						log.Info($"Living Server {change.Since}: {change.File} set to the new defaults ({change.Description}; the file held " +
						         "the untouched old defaults; change it in the launcher's Settings tab, Population > Bot goals)");
				}
				if (version.Item3.Value != Version)
				{
					version.Item3.Value = Version;
					GameServer.Database.SaveObject(version.Item3);
					version.Item2.SetValue(null, Version);
				}
			}
			catch (Exception exception)
			{
				log.Error("Living Server settings upgrade failed; settings keep their stored values", exception);
			}
		}
	}
}
