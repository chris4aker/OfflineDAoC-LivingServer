using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.Database;

namespace DOL.GS.Keeps
{
	/// <summary>
	/// Issue #1150 (owner, 2026-12-09, decision 9A; asked by FarmVibes, 2026-12-06): archers on the walls of each realm's
	/// spawn (portal) keep in the four bracketed battlegrounds, Thidranki included, on top of the Master Wizards of #866.
	/// The central keeps get none.
	/// <para>A battleground's keep components load only their doors, so, as in <see cref="BattlegroundPortalGuards"/>, a
	/// spawn keep's archers are plain <c>mob</c> rows standing in its keep area: <see cref="GameKeepGuard.LoadFromDatabase"/>
	/// attaches a <see cref="GuardStaticArcher"/> there to the portal keep, which makes it a portal keep guard (level 255,
	/// named Bowman Commander, Master Ranger or the Midgard archer, 2,100 aggro range, never leaving its spot).</para>
	/// <para>This repair runs at start-up, before the world reads its mobs, once a world, under its own name in
	/// <c>living_server_world_repairs</c> (a world that already ran #866's repair still runs this one). For each spawn keep
	/// with no archer in its area it adds that realm's <see cref="Layout"/>, placed relative to the keep. It only adds
	/// rows; nothing is changed or removed, and archers a GM removes later stay removed.</para>
	/// <para><b>The layout is not in yet.</b> The counts come from the base world data's Cathal Valley portal keeps
	/// (<see cref="PeriodCounts"/>), but Cathal Valley's keeps are different buildings from the Thidranki-map ones (wall
	/// lines 100 to 450 units apart, wall-walks up to 96 higher), so its coordinates cannot be carried over, and the base
	/// world data has no archer on any spawn keep of regions 250-253 (findings and the open owner question on #1150). No
	/// coordinates are made up here: while <see cref="Layout"/> is empty the repair adds nothing and does not mark itself
	/// done, so it runs once when the layout lands.</para>
	/// </summary>
	public static class BattlegroundPortalArchers
	{
		private static readonly Logging.Logger log = Logging.LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

		/// <summary>The name in <c>living_server_world_repairs</c>.</summary>
		public const string RepairName = "bg-portal-archers-1.3";

		public const string LogTag = "BG_PORTAL_ARCHERS_ADDED";

		public const string StaticArcher = "DOL.GS.Keeps.GuardStaticArcher";

		/// <summary>
		/// The archers at each realm's Cathal Valley portal keep in the base world data (<c>mob</c> rows, region 165, within
		/// 4,000 of the keep): the counts option A of #1150 names. A layout never has more than these.
		/// </summary>
		public static readonly IReadOnlyDictionary<eRealm, int> PeriodCounts = new Dictionary<eRealm, int>
		{
			[eRealm.Albion] = 16,
			[eRealm.Midgard] = 16,
			[eRealm.Hibernia] = 17,
		};

		/// <summary>
		/// Each realm's archers as offsets from its spawn keep (the keep standing as in <see cref="BattlegroundPortalGuards.Anchors"/>).
		/// Empty until the wall positions are settled on #1150.
		/// </summary>
		public static readonly IReadOnlyDictionary<eRealm, BattlegroundPortalGuards.Spawn[]> Layout =
			new Dictionary<eRealm, BattlegroundPortalGuards.Spawn[]>
			{
				[eRealm.Albion] = [],
				[eRealm.Midgard] = [],
				[eRealm.Hibernia] = [],
			};

		/// <summary>Whether a layout has archers for all three realms, so the repair has its whole job to do. Pure.</summary>
		public static bool IsReady(IReadOnlyDictionary<eRealm, BattlegroundPortalGuards.Spawn[]> layout) =>
			layout != null && PeriodCounts.Keys.All(realm => layout.TryGetValue(realm, out var spawns) && spawns is { Length: > 0 });

		/// <summary>Whether this world's repair list already has the repair. Pure.</summary>
		public static bool AlreadyRan(string repairs) =>
			(repairs ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Contains(RepairName, StringComparer.OrdinalIgnoreCase);

		/// <summary>The repair list with this repair added. Pure.</summary>
		public static string WithRepair(string repairs) =>
			AlreadyRan(repairs) ? repairs : string.IsNullOrWhiteSpace(repairs) ? RepairName : repairs.Trim() + "," + RepairName;

		/// <summary>Inside the keep's area, where a keep guard row is attached to the keep. Pure.</summary>
		public static bool InKeepArea(DbKeep keep, int x, int y) =>
			keep != null && (long)(x - keep.X) * (x - keep.X) + (long)(y - keep.Y) * (y - keep.Y) <=
			(long)BattlegroundPortalGuards.PortalKeepRadius * BattlegroundPortalGuards.PortalKeepRadius;

		/// <summary>An archer guard row (<c>GuardArcher</c> or <c>GuardStaticArcher</c>) inside the keep's area. Pure.</summary>
		public static bool IsArcherOf(DbKeep keep, DbMob mob) =>
			keep != null && mob != null && mob.Region == keep.Region &&
			(mob.ClassType is "DOL.GS.Keeps.GuardArcher" or StaticArcher) && InKeepArea(keep, mob.X, mob.Y);

		/// <summary>
		/// The archer rows to add for this keep, or none. Rows are added only for a battleground's realm spawn keep
		/// (<see cref="BattlegroundPortalGuards.IsSpawnKeep"/>: never a central keep, also when a realm holds it), standing
		/// with the heading the layout was taken at, that has no archer yet; the other guards it has (the Master Wizards)
		/// don't count. A layout spawn that would fall outside the keep's area is left out: it would not be the keep's guard.
		/// Pure.
		/// </summary>
		public static List<DbMob> MissingRows(DbKeep keep, IEnumerable<DbMob> regionMobs,
			IReadOnlyDictionary<eRealm, BattlegroundPortalGuards.Spawn[]> layout)
		{
			var rows = new List<DbMob>();
			if (!BattlegroundPortalGuards.IsSpawnKeep(keep) || layout == null ||
			    !BattlegroundPortalGuards.Anchors.TryGetValue((eRealm)keep.Realm, out BattlegroundPortalGuards.Anchor anchor) ||
			    keep.Heading != anchor.Heading || !layout.TryGetValue((eRealm)keep.Realm, out var spawns) || spawns == null)
				return rows;
			if ((regionMobs ?? []).Any(mob => IsArcherOf(keep, mob)))
				return rows;
			foreach (BattlegroundPortalGuards.Spawn spawn in spawns)
			{
				if (!InKeepArea(keep, keep.X + spawn.Dx, keep.Y + spawn.Dy))
					continue;
				rows.Add(new DbMob
				{
					ClassType = StaticArcher,
					Name = "new mob", // the guard template names it (Bowman Commander and so on) from its keep
					X = keep.X + spawn.Dx,
					Y = keep.Y + spawn.Dy,
					Z = keep.Z + spawn.Dz,
					Heading = spawn.Heading,
					Region = keep.Region,
					Speed = 200,
					Model = 408,
					Size = 50,
					Level = 1, // a portal keep guard is level 255 whatever the row says
					Realm = 0, // the keep's realm, from the guard template
					MeleeDamageType = 2,
					RespawnInterval = 0,
					VisibleWeaponSlots = 255,
				});
			}
			return rows;
		}

		public static string AddedLine(DbKeep keep, int added) =>
			$"{LogTag} keep=\"{keep.Name}\" id={keep.KeepID} region={keep.Region} realm={keep.Realm} added={added} " +
			"reason=no-spawn-archers";

		/// <summary>From the server start, before the world reads its mobs. Never stops the start.</summary>
		public static bool Run()
		{
			try
			{
				// No layout yet (#1150): nothing to add, and not marked done, so the repair still runs once when it lands.
				if (!IsReady(Layout) || AlreadyRan(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS))
					return true;
				foreach (ushort region in BattlegroundPortalGuards.Regions)
				{
					IList<DbKeep> keeps = DOLDB<DbKeep>.SelectObjects(DB.Column("Region").IsEqualTo(region));
					if (keeps.Count == 0)
						continue;
					IList<DbMob> mobs = DOLDB<DbMob>.SelectObjects(DB.Column("Region").IsEqualTo(region));
					foreach (DbKeep keep in keeps.Where(BattlegroundPortalGuards.IsSpawnKeep))
					{
						List<DbMob> rows = MissingRows(keep, mobs, Layout);
						if (rows.Count == 0)
						{
							log.Info($"{LogTag} keep=\"{keep.Name}\" id={keep.KeepID} region={region}: has its archers; nothing to do");
							continue;
						}
						GameServer.Database.AddObject(rows);
						log.Info(AddedLine(keep, rows.Count));
					}
				}
				MarkDone();
			}
			catch (Exception exception)
			{
				log.Error($"{LogTag} the battleground spawn keep archers could not be added; tried again next start", exception);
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
	}
}
