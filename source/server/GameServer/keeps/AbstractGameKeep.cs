using System;
using System.Collections.Generic;
using System.Reflection;
using DOL.Database;
using DOL.Events;
using DOL.GS.PacketHandler;

namespace DOL.GS.Keeps
{
	/// <summary>
	/// AbstractGameKeep is the keep or a tower in game in RVR
	/// </summary>
	public abstract class AbstractGameKeep : IGameKeep
	{
		/// <summary>
		/// Defines a logger for this class.
		/// </summary>
		private static readonly Logging.Logger log = Logging.LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

		public bool HasCommander = false;
		public bool HasHastener = false;
		public bool HasLord = false;

		/// <summary>
		/// Height of the keep
		/// </summary>
		public virtual int Height
		{
			get
			{
				return GameServer.KeepManager.GetHeightFromLevel(this.Level);
			}
		}

		public FrontiersPortalStone TeleportStone;
		public KeepArea Area;

		/// <summary>
		/// The time interval in milliseconds that defines how
		/// often guild bounty points should be removed
		/// </summary>
		protected readonly int CLAIM_CALLBACK_INTERVAL = 60 * 60 * 1000;

		/// <summary>
		/// Timer to remove bounty point and add realm point to guild which own keep
		/// </summary>
		protected ECSGameTimer m_claimTimer;

		/// <summary>
		/// Timerto upgrade the keep level
		/// </summary>
		protected ECSGameTimer m_changeLevelTimer;

		protected long m_lastAttackedByEnemyTick = 0;
		public long LastAttackedByEnemyTick
		{
			get { return m_lastAttackedByEnemyTick; }
			set
			{
				// if we aren't currently in combat then treat this attack as the beginning of combat
				if (!InCombat)
				{
					bool underAttack = false;
					foreach (GameKeepDoor door in this.Doors.Values)
					{
						if (door.State == eDoorState.Open)
						{
							underAttack = true;
							break;
						}
					}

					if (!underAttack || StartCombatTick == 0)
						StartCombatTick = value;
				}

				m_lastAttackedByEnemyTick = value;
			}
		}

		protected long m_startCombatTick = 0;
		public long StartCombatTick
		{
			get { return m_startCombatTick; }
			set { m_startCombatTick = value; }
		}

		public bool InCombat
		{
			get
			{
				if (m_lastAttackedByEnemyTick == 0)
					return false;
				return CurrentRegion.Time - m_lastAttackedByEnemyTick < (5 * 60 * 1000);
			}
		}

		public virtual bool IsPortalKeep
		{
			get
			{
				return ((this is GameKeepTower && this.KeepComponents.Count > 1) || this.BaseLevel >= 100);
			}
		}

		/// <summary>
		/// The Keep Type
		/// This enum holds type of keep related to shape - Repurposed this due to game changes that eliminated melee/magic... keep types
		/// </summary>
		public enum eKeepType : byte
		{
			/*
				update keep set keeptype = 0 where keeptype = 1;
				update keep set keeptype = 1 where name = 'Dun Crauchon' or name = 'Bledmeer Faste' or name = 'Caer Benowyc';
				update keep set keeptype = 2 where name = 'Dun Crimthain' or name = 'Nottmoor Faste' or name = 'Caer Berkstead';
				update keep set keeptype = 3 where name = 'Dun Bolg' or name = 'Hlidskialf Faste' or name = 'Caer Erasleigh';
				update keep set keeptype = 4 where name = 'Dun nGed' or name = 'Glenlock Faste' or name = 'Caer Boldiam';
				update keep set keeptype = 5 where name = 'Dun Da Behnn' or name = 'Blendrake Faste' or name = 'Caer Sursbrooke';
				update keep set keeptype = 6 where name = 'Dun Scathaig' or name = 'Fensalir Faste' or name = 'Caer Renaris';
				update keep set keeptype = 7 where name = 'Dun Ailinne' or name = 'Arvakr Faste' or name = 'Caer Hurbury';
			*/
			Any = 0,
			Crauchon_Bledmeer_Benowyc = 1,
			Crimthain_Nottmoor_Berkstead = 2,
			Bolg_Hlidskialf_Erasleigh = 3,
			nGed_Glenlock_Boldiam = 4,
			DaBehnn_Blendrake_Sursbrooke = 5,
			Scathaig_Fensalir_Renaris = 6,
			Ailinne_Arvakr_Hurbury = 7,
		}

		#region Properties
		public List<GameKeepComponent> KeepComponents { get; set; } = new List<GameKeepComponent>();

		/// <summary>
		/// Get a component by its ID (the ID sent to the client), or null
		/// </summary>
		public GameKeepComponent GetComponent(int id)
		{
			foreach (GameKeepComponent component in KeepComponents)
			{
				if (component.ID == id)
					return component;
			}

			return null;
		}

		/// <summary>
		/// Keep components ( wall, tower, gate,...)
		/// </summary>
		public List<IGameKeepComponent> SentKeepComponents
		{
			get
			{
				List<IGameKeepComponent> ret = new List<IGameKeepComponent>();
				foreach (GameKeepComponent comp in KeepComponents)
					ret.Add(comp);

				return ret;
			}
			set
			{
				List<GameKeepComponent> newList = new List<GameKeepComponent>();
				foreach (IGameKeepComponent comp in value)
					newList.Add((GameKeepComponent)comp);
				KeepComponents = newList;
			}
		}

		public Dictionary<string, GameKeepDoor> Doors { get; set; } = new Dictionary<string, GameKeepDoor>();

		public DbKeep DBKeep { get; set; }

		public Dictionary<string, GameKeepGuard> Guards { get; } = new Dictionary<string, GameKeepGuard>();

		public Dictionary<string, GameKeepBanner> Banners { get; set; } = new Dictionary<string, GameKeepBanner>();

		public Dictionary<string, Patrol> Patrols { get; set; } = new Dictionary<string, Patrol>();

		public Region CurrentRegion { get; set; }

		public Zone CurrentZone
		{
			get
			{
				if (CurrentRegion != null)
				{
					return CurrentRegion.GetZone(X, Y);
				}
				return null;
			}
		}

		/// <summary>
		/// The guild which has claimed the keep
		/// </summary>
		public Guild Guild { get; set; } = null;

		/// <summary>
		/// The level of a battleground keep (Thidranki Faste, Dun Abermenai, Caer Caledon, ...). Battleground keeps
		/// can't be claimed (CheckForClaim: BaseLevel 50 only, as in DOL; the Herald's April 2003 realm war page lists claims
		/// for every frontier keep and none for the battleground keeps), and a keep only rises above level 1 through a
		/// guild's upgrades (Herald, New Frontiers keeps: "Keeps and Towers start out at level 1"), so a battleground keep
		/// stays at level 1, the level every release world gives it. Without this, a capture reset it to
		/// starting_keep_level (4, DOL's 2009 value for frontier keeps): Thidranki's guards went from 28 to 33 and its
		/// lord from 33 to 38 the first time the keep changed hands.
		/// </summary>
		public const byte BattlegroundKeepLevel = 1;

		/// <summary>The level an unclaimed keep falls back to: <see cref="BattlegroundKeepLevel"/> for a battleground
		/// keep (base level below 50, not a portal keep), starting_keep_level otherwise.</summary>
		public static byte UnclaimedLevelFor(int baseLevel, bool portalKeep, int startingKeepLevel) =>
			!portalKeep && baseLevel < 50 ? BattlegroundKeepLevel : (byte)startingKeepLevel;

		/// <summary>A battleground's own keep: base level below 50 (the battleground's level cap) and not a portal keep.</summary>
		public bool IsBattlegroundKeep => DBKeep != null && DBKeep.BaseLevel < 50 && !IsPortalKeep;

		/// <summary>The level this keep falls back to while no guild holds it.</summary>
		public byte UnclaimedLevel =>
			UnclaimedLevelFor(DBKeep?.BaseLevel ?? 50, DBKeep != null && IsPortalKeep, ServerProperties.Properties.STARTING_KEEP_LEVEL);

		/// <summary>
		/// On load, an unclaimed battleground keep above or below <see cref="BattlegroundKeepLevel"/> (a played world
		/// whose battleground keep a capture raised to starting_keep_level) is put back to it. Returns the level it had,
		/// or null when nothing changed. The database row is written at the keep's next save (a capture).
		/// </summary>
		public byte? RestoreBattlegroundKeepLevel()
		{
			if (Guild != null || !IsBattlegroundKeep || Level == BattlegroundKeepLevel)
				return null;
			byte was = Level;
			Level = BattlegroundKeepLevel;
			return was;
		}

		/// <summary>
		/// Difficulty level of keep for each realm
		/// the keep is more difficult the guild which have claimed gain more bonus
		/// </summary>
		protected int[] m_difficultyLevel = new int[3];

		/// <summary>
		/// Difficulty level of keep for each realm
		/// the keep is more difficult the guild which have claimed gain more bonus
		/// </summary>
		public int DifficultyLevel
		{
			get
			{
				return m_difficultyLevel[(int)Realm - 1];
			}
		}

		public virtual int RealmPointsValue()
		{
			return GameServer.ServerRules.GetRealmPointsForKeep(this);
		}

		public virtual int BountyPointsValue()
		{
			return GameServer.ServerRules.GetBountyPointsForKeep(this);
		}

		public virtual long ExperiencePointsValue()
		{
			return GameServer.ServerRules.GetExperienceForKeep(this);
		}

		public virtual double ExceedXPCapAmount()
		{
			return GameServer.ServerRules.GetExperienceCapForKeep(this);
		}

		public virtual long MoneyValue()
		{
			return GameServer.ServerRules.GetMoneyValueForKeep(this);
		}


		/// <summary>
		/// Respawn time for the lord of this keep (milliseconds)
		/// </summary>
		public virtual int LordRespawnTime
		{
			get
            {
				if (this.Realm == eRealm.None && (GameServer.Instance.Configuration.ServerType == EGameServerType.GST_PvE ||
					GameServer.Instance.Configuration.ServerType == EGameServerType.GST_PvP))
				{
					// In PvE & PvP servers, lords are really just mobs farmed for seals.
					int iVariance = 1000 * Math.Abs(ServerProperties.Properties.GUARD_RESPAWN_VARIANCE);
					int iRespawn = 60 * ((Math.Abs(ServerProperties.Properties.GUARD_RESPAWN) * 1000) +
						(Util.Random(-iVariance, iVariance)));

					return (iRespawn > 1000) ? iRespawn : 1000; // Make sure we don't end up with an impossibly low respawn interval.
				}
				return 1000;
            }
		}


		#region DBKeep Properties
		/// <summary>
		/// The Keep ID linked to the DBKeep
		/// </summary>
		public ushort KeepID
		{
			get	{ return (ushort)DBKeep.KeepID; }
			set
			{
				SendRemoveKeep();
				DBKeep.KeepID = (ushort)value;
				SendKeepInfo();
			}
		}

		/// <summary>
		/// The Keep Level linked to the DBKeep (0 - 10)
		/// </summary>
		public byte Level
		{
			get	{ return DBKeep.Level; }
			set	{ DBKeep.Level = value; }
		}

		protected byte m_baseLevel = 0;

		/// <summary>
		/// The Base Keep Level, typically 50 or the BG cap level
		/// </summary>
		public byte BaseLevel
		{
			get
			{
				if (m_baseLevel == 0)
					m_baseLevel = DBKeep.BaseLevel;
				return m_baseLevel;
			}
			set
			{
				m_baseLevel = value;
			}
		}

		protected byte m_skinType = 0;
		public bool IsRelic
		{
			get
			{
				if (m_skinType == 0)
					m_skinType = DBKeep.SkinType;
				return m_skinType == 99;
			}
		}

		/// <summary>
		/// calculate the effective level from a keep level
		/// </summary>
		public byte EffectiveLevel(byte level)
		{
			return (byte)Math.Max(0, level - 1);
		}

		string m_name = string.Empty;

		/// <summary>
		/// The Keep Name linked to the DBKeep
		/// </summary>
		public virtual string Name
		{
			get	
			{
				if (DBKeep != null)
				{
					string name = DBKeep.Name;

					if (ServerProperties.Properties.ENABLE_DEBUG)
					{
						name += string.Format(" KID: {0}", KeepID);
					}

					m_name = name;
				}

				return m_name;
			}
			set	{ DBKeep.Name = value; }
		}

		/// <summary>
		/// The Keep Region ID linked to the DBKeep
		/// </summary>
		public ushort Region
		{
			get	{ return DBKeep.Region; }
			set	{ DBKeep.Region = value; }
		}

		/// <summary>
		/// The Keep X linked to the DBKeep
		/// </summary>
		public int X
		{
			get	{ return DBKeep.X; }
			set	{ DBKeep.X = value; }
		}

		/// <summary>
		/// The Keep Y linked to the DBKeep
		/// </summary>
		public int Y
		{
			get	{ return DBKeep.Y; }
			set	{ DBKeep.Y = value; }
		}

		/// <summary>
		/// The Keep Z linked to the DBKeep
		/// </summary>
		public int Z
		{
			get	{ return DBKeep.Z; }
			set	{ DBKeep.Z = value; }
		}

		/// <summary>
		/// The Keep Heading linked to the DBKeep
		/// </summary>
		public ushort Heading
		{
			get	{ return DBKeep.Heading; }
			set	{ DBKeep.Heading = value; }
		}

		/// <summary>
		/// The Keep Realm linked to the DBKeep
		/// </summary>
		public eRealm Realm
		{
			get	{ return (eRealm)DBKeep.Realm; }
			set	{ DBKeep.Realm = (byte)value; }
		}

		/// <summary>
		/// The Original Keep Realm linked to the DBKeep
		/// </summary>
		public eRealm OriginalRealm
		{
			get	{ return (eRealm)DBKeep.OriginalRealm; }
		}

		protected string m_InternalID;
		/// <summary>
		/// The Keep Internal ID
		/// </summary>
		public string InternalID
		{
			get { return m_InternalID; }
			set { m_InternalID = value; }
		}

		/// <summary>
		/// The Keep Type, related to shape for NF keeps, 0 for everything else
		/// </summary>
		public eKeepType KeepType
		{
			get	{ return (eKeepType)DBKeep.KeepType; }
			set
			{
				DBKeep.KeepType = (int)value;
			}
		}

		#endregion

		#endregion

		#region LOAD/UNLOAD

		/// <summary>
		/// load keep from Db object and load keep component and object of keep
		/// </summary>
		/// <param name="keep"></param>
		public virtual void Load(DbKeep keep)
		{
			CurrentRegion = WorldMgr.GetRegion((ushort)keep.Region);
			InitialiseTimers();
			LoadFromDatabase(keep);
			GameEventMgr.AddHandler(CurrentRegion, RegionEvent.PlayerEnter, new DOLEventHandler(SendKeepInit));
			KeepArea area = null;
			//see if any keep areas for this keep have already been added via DBArea
			foreach (AbstractArea a in CurrentRegion.GetAreasOfSpot(keep.X, keep.Y, keep.Z))
			{
				if (a is KeepArea && a.Description == keep.Name)
				{
					log.Debug("Found a DBArea entry for " + keep.Name + ", loading that instead of creating a new one.");
					area = a as KeepArea;
					area.Keep = this;
					break;
				}
			}

			if (area == null)
			{
				area = new KeepArea(this);
				area.CanBroadcast = true;
				CurrentRegion.AddArea(area);
			}
			area.Keep = this;
			this.Area = area;
		}

		/// <summary>
		/// Remove a keep from the database
		/// </summary>
		/// <param name="area"></param>
		public virtual void Remove(KeepArea area)
		{
			Dictionary<string, GameKeepGuard> guards = new Dictionary<string, GameKeepGuard>(Guards); // Use a shallow copy
			foreach (GameKeepGuard guard in guards.Values)
			{
				guard.Delete();
				guard.DeleteFromDatabase();
			}

			Dictionary<string, GameKeepBanner> banners = new Dictionary<string, GameKeepBanner>(Banners); // Use a shallow copy
			foreach (GameKeepBanner banner in banners.Values)
			{
				banner.Delete();
				banner.DeleteFromDatabase();
			}

			Dictionary<string, GameKeepDoor> doors = new Dictionary<string, GameKeepDoor>(Doors); // Use a shallow copy
			foreach (GameKeepDoor door in doors.Values)
			{
				door.Delete();
				GameDoor d = new GameDoor();
				d.CurrentRegionID = door.CurrentRegionID;
				d.DoorId = door.DoorId;
				d.Heading = door.Heading;
				d.Level = door.Level;
				d.Model = door.Model;
				d.Name = "door";
				d.Realm = door.Realm;
				d.State = eDoorState.Closed;
				d.X = door.X;
				d.Y = door.Y;
				d.Z = door.Z;
				DoorMgr.RegisterDoor(door);
				d.AddToWorld();
			}

			UnloadTimers();
			GameEventMgr.RemoveHandler(CurrentRegion, RegionEvent.PlayerEnter, new DOLEventHandler(SendKeepInit));
			if (area != null)
			{
				CurrentRegion.RemoveArea(area);
			}

			RemoveFromDatabase();
			GameServer.KeepManager.UnregisterKeep(KeepID);
		}

		/// <summary>
		/// load keep from DB
		/// </summary>
		/// <param name="keep"></param>
		public virtual void LoadFromDatabase(DataObject keep)
		{
			DBKeep = keep as DbKeep;
			InternalID = keep.ObjectId;
			m_difficultyLevel[0] = DBKeep.AlbionDifficultyLevel;
			m_difficultyLevel[1] = DBKeep.MidgardDifficultyLevel;
			m_difficultyLevel[2] = DBKeep.HiberniaDifficultyLevel;
			if (DBKeep.ClaimedGuildName != null && DBKeep.ClaimedGuildName != string.Empty)
			{
				Guild myguild = GuildMgr.GetGuildByName(DBKeep.ClaimedGuildName);
				if (myguild != null)
				{
					Guild = myguild;
					Guild.ClaimedKeeps.Add(this);
					StartDeductionTimer();
				}
			}
			// Owner, 2026-11-19: battleground guards and lords at their battleground's level. Every start, so a world that
			// ran an earlier build (Caer Caledon at base 46: lord 57, guards 48) and a fresh one both end up right, and a
			// second start changes nothing (BattlegroundKeepLevels).
			byte? battlegroundBaseWas = BattlegroundKeepLevels.Repair(this);
			if (battlegroundBaseWas != null)
			{
				log.Info(BattlegroundKeepLevels.RepairLine(this, battlegroundBaseWas.Value));
				SaveBattlegroundKeepRow();
			}
			byte? battlegroundLevelWas = RestoreBattlegroundKeepLevel();
			if (battlegroundLevelWas != null)
				log.Info($"BG_KEEP_LEVEL_RESTORED keep=\"{Name}\" id={KeepID} baseLevel={DBKeep.BaseLevel} realm={Realm} from={battlegroundLevelWas} to={Level} reason=unclaimable-battleground-keep");
			if (Level < ServerProperties.Properties.MAX_KEEP_LEVEL && Guild != null)
				StartChangeLevel((byte)ServerProperties.Properties.MAX_KEEP_LEVEL);
			else if (Level <= ServerProperties.Properties.MAX_KEEP_LEVEL && Level > UnclaimedLevel && Guild == null)
				StartChangeLevel(UnclaimedLevel);
		}

		/// <summary>
		/// remove keep from DB
		/// </summary>
		public virtual void RemoveFromDatabase()
		{
			GameServer.Database.DeleteObject(DBKeep);
			log.Warn("Keep ID " + KeepID + " removed from database!");
		}

		/// <summary>
		/// save keep in DB
		/// </summary>
		/// <summary>Writes the keep's own row only (the battleground base level repair at load; components load later).</summary>
		private void SaveBattlegroundKeepRow()
		{
			try
			{
				if (GameServer.Instance != null && InternalID != null)
					GameServer.Database.SaveObject(DBKeep);
			}
			catch (Exception exception)
			{
				log.Error($"{BattlegroundKeepLevels.RepairLogTag} keep=\"{Name}\" id={KeepID}: the row could not be saved; repaired again next start", exception);
			}
		}

		public virtual void SaveIntoDatabase()
		{
			if (Guild != null)
				DBKeep.ClaimedGuildName = Guild.Name;
			else
				DBKeep.ClaimedGuildName = string.Empty;
			if(InternalID == null)
			{
				GameServer.Database.AddObject(DBKeep);
				InternalID = DBKeep.ObjectId;
			}
			else
				GameServer.Database.SaveObject(DBKeep);

			foreach (GameKeepComponent comp in this.KeepComponents)
				comp.SaveIntoDatabase();
		}


		#endregion

		#region Claim

		/// <summary>
		/// #1259: the group members standing in the keep's area, for the claim number. Players and bots count alike (owner,
		/// 2026-12-18: hired companions and grouped bots inside the keep area count toward the claim number). A player is
		/// inside when his own area list holds the keep's area; a bot (a GameBot, not a GamePlayer) keeps no list, so its
		/// areas are read from the spot it stands on, with the same area object. Nothing about life or death is checked for
		/// either, as before: a dead player in the area counted, and so does a dead bot.
		/// </summary>
		public static int CountGroupMembersInArea(Group group, KeepArea area)
		{
			if (group == null || area == null)
				return 0;

			int count = 0;
			foreach (GameLiving member in group.GetMembersInTheGroup())
			{
				if (member is GamePlayer p)
				{
					// if (GameServer.KeepManager.GetKeepCloseToSpot(p.CurrentRegionID, p, 1000) == this)
					if (p.CurrentAreas.Contains(area)) //Check if player is in keep area
						count++;
				}
				else if (member is GameBot bot && bot.CurrentZone != null && bot.CurrentAreas.Contains(area))
					count++;
				else if (member is not GameBot)
					count++;
			}

			return count;
		}

		public virtual bool CheckForClaim(GamePlayer player)
		{
			if (InCombat)
			{
				player.Out.SendMessage(Name + " is under attack and can't be claimed.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
				log.DebugFormat("KEEPWARNING: {0} attempted to claim {1} while in combat.", player.Name, Name);
				return false;
			}

			if(player.Realm != this.Realm)
			{
				player.Out.SendMessage("The keep is not owned by your realm.",eChatType.CT_System,eChatLoc.CL_SystemWindow);
				return false;
			}
			
			// Disabled check on DBKeep.BaseLevel to allow claiming of BG keeps
			if (this.DBKeep.BaseLevel != 50 && !ServerProperties.Properties.ALLOW_BG_CLAIM)
			{
			 	player.Out.SendMessage("This keep is not able to be claimed.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
			 	return false;
			}

			if (player.Guild == null)
			{
				player.Out.SendMessage("You must be in a guild to claim a keep.",eChatType.CT_System,eChatLoc.CL_SystemWindow);
				return false;
			}
			if (!player.Guild.HasRank(player, Guild.eRank.Claim))
			{
				player.Out.SendMessage("You do not have permission to claim for your guild.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
				return false;
			}
			if (this.Guild != null)
			{
				player.Out.SendMessage("The keep is already claimed.",eChatType.CT_System,eChatLoc.CL_SystemWindow);
				return false;
			}
			switch (ServerProperties.Properties.GUILDS_CLAIM_LIMIT)
			{
				case 0:
					{
						player.Out.SendMessage("Keep claiming is disabled!", eChatType.CT_System, eChatLoc.CL_SystemWindow);
						return false;
					}
				case 1:
					{
						if (player.Guild.ClaimedKeeps.Count == 1)
						{
							player.Out.SendMessage("Your guild already owns a keep.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
							return false;
						}
						break;
					}
				default:
					{
						if (player.Guild.ClaimedKeeps.Count >= ServerProperties.Properties.GUILDS_CLAIM_LIMIT)
						{
							player.Out.SendMessage("Your guild already owns the limit of keeps (" + ServerProperties.Properties.GUILDS_CLAIM_LIMIT + ")", eChatType.CT_System, eChatLoc.CL_SystemWindow);
							return false;
						}
						break;
					}
			}

			if (player.Group != null)
			{
				int count = CountGroupMembersInArea(player.Group, this.Area);

				int needed = ServerProperties.Properties.CLAIM_NUM;
				if (this is GameKeepTower)
					needed = needed / 2;
				if (player.Client.Account.PrivLevel > 1)
					needed = 0;
				if (count < needed)
				{
					player.Out.SendMessage("Not enough group members are near the keep. You have " + count + "/" + needed + ".", eChatType.CT_System, eChatLoc.CL_SystemWindow);
					return false;
				}
			}
			return true;
		}

		/// <summary>
		/// claim the keep to a guild
		/// </summary>
		/// <param name="player">the player who have claim the keep</param>
		public virtual void Claim(GamePlayer player)
		{
			ClaimForGuild(player.Guild);
		}

		/// <summary>
		/// Claims the keep for a guild. Callers check the claim rules first (CheckForClaim for a
		/// player; AutonomousBotGuildKeeps for a bot guild).
		/// </summary>
		public virtual void ClaimForGuild(Guild guild)
		{
			if (guild == null)
				return;
			Guild = guild;
			
			if (ServerProperties.Properties.GUILDS_CLAIM_LIMIT > 1)
				guild.SendMessageToGuildMembers("Your guild has currently claimed " + guild.ClaimedKeeps.Count + " keeps of a maximum of " + ServerProperties.Properties.GUILDS_CLAIM_LIMIT, eChatType.CT_Guild, eChatLoc.CL_ChatWindow);

			ChangeLevel((byte)ServerProperties.Properties.STARTING_KEEP_CLAIM_LEVEL);

			PlayerMgr.BroadcastClaim(this);

			foreach (GameKeepGuard guard in Guards.Values)
			{
				guard.ChangeGuild();
			}

			foreach (GameKeepBanner banner in Banners.Values)
			{
				banner.ChangeGuild();
			}

			// GameKeepDoor door = new GameKeepDoor();
    		this.SaveIntoDatabase();
            LoadFromDatabase(DBKeep);
            // door.BroadcastDoorStatus();
            StartDeductionTimer();
            GameEventMgr.Notify(KeepEvent.KeepClaimed, this, new KeepEventArgs(this));
		}

		/// <summary>
		/// Starts the deduction timer
		/// </summary>
		public void StartDeductionTimer()
		{
			//m_claimTimer.Start(1);
		}

		/// <summary>
		/// Stops the deduction timer
		/// </summary>
		public void StopDeductionTimer()
		{
			//m_claimTimer.Stop();
		}

		protected void InitialiseTimers()
		{
			m_changeLevelTimer = new ECSGameTimer(new GameNPC());
			m_changeLevelTimer.Callback = new ECSGameTimer.ECSTimerCallback(ChangeLevelTimerCallback);

			//Commenting out claimTimer as we dont give RPs to guilds for holding onto claimed keeps currently.
			// m_claimTimer = new ECSGameTimer(new GameNPC());
			// m_claimTimer.Callback = new ECSGameTimer.ECSTimerCallback(ClaimCallBack);
			// m_claimTimer.Interval = CLAIM_CALLBACK_INTERVAL;
		}

		protected void UnloadTimers()
		{
			m_changeLevelTimer.Stop();
			m_changeLevelTimer = null;
			// m_claimTimer.Stop();
			// m_claimTimer = null;
		}

		/// <summary>
		/// Callback method for the claim timer, it deducts bounty points and gains realm points for a guild
		/// </summary>
		/// <param name="timer"></param>
		/// <returns></returns>
		public int ClaimCallBack(ECSGameTimer timer)
		{
			if (Guild == null)
				return 0;

			var amount = CalculRP();
			this.Guild.RealmPoints+=amount;

			return timer.Interval;
		}

		public virtual int CalculRP()
		{
			return 0;
		}

		#endregion

		#region Release

		public virtual bool CheckForRelease(GamePlayer player)
		{
			if (InCombat && player.Client.Account.PrivLevel == 1)
			{
				player.Out.SendMessage(Name + " is under attack and can't be released.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
				log.DebugFormat("KEEPWARNING: {0} attempted to release {1} while in combat.", player.Name, Name);
				return false;
			}

			return true;
		}

		/// <summary>
		/// released the keep of the guild
		/// </summary>
		public virtual void Release()
		{
			Guild.ClaimedKeeps.Remove(this);
			PlayerMgr.BroadcastRelease(this);
			Guild = null;
			StopDeductionTimer();
			StopChangeLevelTimer();
			ChangeLevel(UnclaimedLevel);

			foreach (GameKeepGuard guard in Guards.Values)
			{
				guard.ChangeGuild();
			}

			foreach (GameKeepBanner banner in Banners.Values)
			{
				banner.ChangeGuild();
			}

			this.SaveIntoDatabase();
		}
		#endregion

		#region Upgrade

		/// <summary>
		/// upgrade keep to a target level
		/// </summary>
		/// <param name="targetLevel">the target level</param>
		public virtual void ChangeLevel(byte targetLevel)
		{
			this.Level = targetLevel;

			foreach (GameKeepComponent comp in this.KeepComponents)
			{
				comp.UpdateLevel();

				foreach (GamePlayer player in ClientService.Instance.GetPlayersOfRegion(CurrentRegion))
					player.Out.SendKeepComponentDetailUpdate(comp);

				comp.FillPositions();
			}

			foreach (GameKeepGuard guard in this.Guards.Values)
			{
				SetGuardLevel(guard);
			}

			foreach (Patrol p in this.Patrols.Values)
			{
				p.ChangePatrolLevel();
			}

			foreach (GameKeepDoor door in this.Doors.Values)
			{
				door.UpdateLevel();
			}

			KeepGuildMgr.SendLevelChangeMessage(this);
			ResetPlayersOfKeep();

			this.SaveIntoDatabase();
		}


		public virtual byte GetBaseLevel(GameKeepGuard guard)
		{
			if (guard.Component == null)
			{
				if (guard is GuardLord)
					return 75;
				else
					return 65;
			}

			if (guard is GuardLord)
			{
				if (guard.Component.Keep is GameKeep)
					return (byte)(guard.Component.Keep.BaseLevel + ((guard.Component.Keep.BaseLevel / 10) + 1) * 2);
				else
					return (byte)(guard.Component.Keep.BaseLevel + 2); // flat increase for tower captains
			}

			if (guard.Component.Keep is GameKeep)
				return (byte)(guard.Component.Keep.BaseLevel + 1);

			return guard.Component.Keep.BaseLevel;
		}


		public virtual void SetGuardLevel(GameKeepGuard guard)
		{
			if (guard is FrontierHastener)
			{
				guard.Level = 1;
			}
			else
			{
				guard.Level = GuardLevelFor(guard);
				guard.Health = guard.MaxHealth;
			}

			guard.StartHealthRegeneration();
		}

		/// <summary>The level <see cref="SetGuardLevel"/> gives a guard (not a hastener).</summary>
		public virtual byte GuardLevelFor(GameKeepGuard guard)
		{
			int bonusLevel = 0;
			double multiplier = ServerProperties.Properties.KEEP_GUARD_LEVEL_MULTIPLIER;

			if (guard.Component != null)
			{
				// level is usually 4 unless upgraded, BaseLevel is usually 50
				bonusLevel = guard.Component.Keep.Level;

				if (guard.Component.Keep is GameKeepTower)
					multiplier = ServerProperties.Properties.TOWER_GUARD_LEVEL_MULTIPLIER;
			}

			byte level = (byte)(GetBaseLevel(guard) + (bonusLevel * multiplier));
			// A battleground keep's guards and lord never rise above their level-1 values, whatever raised the keep (a
			// claim with allow_bg_claim, an upgrade, keep balancing, the multiplier, a GM): BattlegroundKeepLevels.
			if (guard.Component != null)
				level = BattlegroundKeepLevels.Capped(BattlegroundKeepLevels.BracketOf(guard.Component.Keep), guard is GuardLord, level);
			return level;
		}


		/// <summary>
		/// Start changing the keeps level to a target level
		/// </summary>
		/// <param name="targetLevel">The target level</param>
		public void StartChangeLevel(byte targetLevel)
		{
			if (ServerProperties.Properties.ENABLE_KEEP_UPGRADE_TIMER)
			{
				if (this.Level == targetLevel)
					return;
				//this.TargetLevel = targetLevel;
				StartChangeLevelTimer();
				if (this.Guild != null)
					KeepGuildMgr.SendChangeLevelTimeMessage(this);
			}
		}

		/// <summary>
		/// Time remaining for the single level change
		/// </summary>
		public TimeSpan ChangeLevelTimeRemaining
		{
			get
			{
				int totalsec = m_changeLevelTimer.TimeUntilElapsed / 1000;
				int min = (totalsec/60)%60;
				int hours = (totalsec/3600)%24;
				return new TimeSpan(0, hours, min + 1, totalsec%60);
			}
		}

		/// <summary>
		/// Time remaining for total level change
		/// </summary>
		public TimeSpan TotalChangeLevelTimeRemaining
		{
			get
			{
				//TODO
				return new TimeSpan();
			}
		}

		/// <summary>
		/// Starts the Change Level Timer
		/// </summary>
		public void StartChangeLevelTimer()
		{
			var newinterval = CalculateTimeToUpgrade();

			if (m_changeLevelTimer.IsAlive)
			{
				var timeelapsed = m_changeLevelTimer.Interval - m_changeLevelTimer.TimeUntilElapsed;
				//if timer has run for more then we need, run event instantly
				if (timeelapsed > m_changeLevelTimer.Interval)
					newinterval = 1;
				//change timer to the value we need
				else if (timeelapsed < newinterval)
					newinterval = m_changeLevelTimer.Interval - timeelapsed;
				m_changeLevelTimer.Interval = newinterval;
				
			}
			m_changeLevelTimer.Stop();
			m_changeLevelTimer.Start(newinterval);
		}

		/// <summary>
		/// Stops the Change Level Timer
		/// </summary>
		public void StopChangeLevelTimer()
		{
			m_changeLevelTimer.Stop();
			m_changeLevelTimer.Interval = 1;
		}

		/// <summary>
		/// Destroys the Change Level Timer
		/// </summary>
		public void DestroyChangeLevelTimer()
		{
			if (m_changeLevelTimer != null)
			{
				m_changeLevelTimer.Stop();
				m_changeLevelTimer = null;
			}
		}

		/// <summary>
		/// Change Level Timer Callback, this method handles the the action part of the change level timer
		/// </summary>
		/// <param name="timer"></param>
		/// <returns></returns>
		public int ChangeLevelTimerCallback(ECSGameTimer timer)
		{
			if (this is GameKeepTower)
			{
				foreach (GameKeepComponent component in this.KeepComponents)
				{
					/*
					 *  - A realm can claim a razed tower, and may even set it to raise to level 10,
					 * but will have to wait until the tower is repaired to 75% before 
					 * it will begin upgrading normally.
					 */
					if (component.HealthPercent < 75)
						return 5 * 60 * 1000;
				}
			}
            byte maxlevel = 0;
            if (Guild != null)
                maxlevel = (byte)ServerProperties.Properties.MAX_KEEP_LEVEL;
            else
                maxlevel = UnclaimedLevel;


            if (Level < maxlevel && Guild != null)
            {
                ChangeLevel((byte)(this.Level + 1));
            }
            else if (Level > maxlevel && Guild == null)
                ChangeLevel((byte)(this.Level - 1));

			if (this.Level != 10 && this.Level != 1)
			{
				return CalculateTimeToUpgrade();
			}
			else
			{
				this.SaveIntoDatabase();
				return 0;
			}
		}

		/// <summary>
		/// calculate time to upgrade keep, in milliseconds
		/// </summary>
		/// <returns></returns>
		public virtual int CalculateTimeToUpgrade()
		{
			//todo : relik owner to modify formulat
			/*
			0 Relics owned - Upgrade time from level 5 to level 10 is 3.2 hours
			1 Relic owned - Upgrade time from level 5 to level 10 is 8 hours
			2 Relics owned - Upgrade time from level 5 to level 10 is 24 hours
			3 or 4 Relics owned - Upgrade time from level 5 to level 10 remains unchanged (32 hours)
			5 Relics owned - Upgrade time from level 5 to level 10 is 48 hours
			6 Relics owned - Upgrade time from level 5 to level 10 is 64 hours
			*/
			return 0;
		}
		#endregion

		#region Reset

		/// <summary>
		/// reset the realm when the lord have been killed
		/// </summary>
		/// <param name="realm"></param>
		public virtual void Reset(eRealm realm)
		{
			LastAttackedByEnemyTick = 0;
			StartCombatTick = 0;

			Realm = realm;

			PlayerMgr.BroadcastCapture(this);

            Level = UnclaimedLevel;

			//if a guild holds the keep, we release it
			if (Guild != null)
			{
				Release();
			}
			//we repair all keep components, but not if it is a tower and is raised
			foreach (GameKeepComponent component in this.KeepComponents)
			{
				if (!component.IsRaized)
					component.Repair(component.MaxHealth - component.Health);
				foreach (GameKeepHookPoint hp in component.HookPoints.Values)
				{
					if (hp.Object != null)
						hp.Object.Die(null);
				}
			}

			//change realm
			foreach (GamePlayer player in ClientService.Instance.GetPlayersOfRegion(CurrentRegion))
				player.Out.SendKeepComponentUpdate(this, false);

			//we reset all doors
			foreach(GameKeepDoor door in Doors.Values)
				door.Reset(realm);

			//we make sure all players are not in the air
			ResetPlayersOfKeep();

			//we reset the guards
			foreach (GameKeepGuard guard in Guards.Values)
			{
				if (guard is GuardLord && guard.IsAlive )
				{
					guard.RefreshTemplate();
				}
				else if (guard is GuardLord == false)
				{
					guard.Die(guard);
				}
			}

			//we reset the banners
			foreach (GameKeepBanner banner in Banners.Values)
			{
				banner.ChangeRealm();
			}

			//update guard level for every keep
			if (!IsPortalKeep && ServerProperties.Properties.USE_KEEP_BALANCING)
				GameServer.KeepManager.UpdateBaseLevels();

			//update the counts of keeps for the bonuses
			if (ServerProperties.Properties.USE_LIVE_KEEP_BONUSES)
				KeepBonusMgr.UpdateCounts();

			SaveIntoDatabase();

			GameEventMgr.Notify(KeepEvent.KeepTaken, new KeepEventArgs(this));

		}

		/// <summary>
		/// This method is important, because players could fall through air
		/// if they are on the top of a keep when it is captured because
		/// the keep size will reset
		/// </summary>
		protected void ResetPlayersOfKeep()
		{
			ushort distance = 0;
			int id = 0;
			if (this is GameKeepTower)
			{
				distance = 750;
				id = 11;
			}
			else
			{
				distance = 1500;
				id = 10;
			}


			GameKeepComponent component = null;
			foreach (GameKeepComponent c in this.KeepComponents)
			{
				if (c.Skin == id)
				{
					component = c;
					break;
				}
			}
			if (component == null)
				return;

			// Port of DOL 0554bfb0: a main component without hookpoint 97 threw KeyNotFoundException here, before the capture
			// saved the keep and raised KeepTaken (keep state, keep bonuses and the bots' RvR goals fell out of step).
			if (!component.HookPoints.TryGetValue(97, out var hookpointObject) || hookpointObject is not GameKeepHookPoint hookpoint)
				return;

			//predict Z
			DbKeepHookPoint hp = DOLDB<DbKeepHookPoint>.SelectObject(DB.Column("HookPointID").IsEqualTo(97).And(DB.Column("Height").IsEqualTo(Height)));
			if (hp == null)
				return;
			int z = component.Z + hp.Z;

			foreach (GamePlayer player in component.GetPlayersInRadius(WorldMgr.VISIBILITY_DISTANCE))
			{
                int d = hookpoint.GetDistance( player as IPoint2D );
				if (d > distance)
					continue;

				if (player.Z > z)
					player.MoveTo(player.CurrentRegionID, player.X, player.Y, z, player.Heading);
			}

			// 1.2.3 (DOL sweep X2): gamebots and companions on the walls are set down too; they floated at the old wall height.
			foreach (GameNPC npc in component.GetNPCsInRadius(WorldMgr.VISIBILITY_DISTANCE))
			{
				if (npc is not GameBot bot || !bot.IsAlive)
					continue;

				if (!NeedsSettingDown(hookpoint.GetDistance(bot as IPoint2D), distance, bot.Z, z))
					continue;

				bot.StopMoving();
				bot.MoveTo(bot.CurrentRegionID, bot.X, bot.Y, z, bot.Heading);
			}
		}

		/// <summary>Whether a living this far from hookpoint 97 and this high stands above the reset wall height (pure).</summary>
		public static bool NeedsSettingDown(int distanceToHookpoint, int radius, int livingZ, int wallZ) =>
			distanceToHookpoint <= radius && livingZ > wallZ;


		#endregion

		/// <summary>
		/// send keep init when player enter in region
		/// </summary>
		/// <param name="e"></param>
		/// <param name="sender"></param>
		/// <param name="args"></param>
		protected void SendKeepInit(DOLEvent e, object sender, EventArgs args)
		{
			RegionPlayerEventArgs regionPlayerEventArgs = args as RegionPlayerEventArgs;
			GamePlayer player = regionPlayerEventArgs.Player;
			player.Out.SendKeepInfo(this);
			foreach(GameKeepComponent keepComponent in this.KeepComponents)
			{
				player.Out.SendKeepComponentInfo(keepComponent);
			}
		}
		
		/// <summary>
		/// Send Packets to Remove Keep and Components
		/// </summary>
		protected void SendRemoveKeep()
		{
			foreach (GamePlayer player in ClientService.Instance.GetPlayersOfRegion(CurrentRegion))
			{
				foreach(GameKeepComponent keepComponent in KeepComponents)
					player.Out.SendKeepComponentRemove(keepComponent);

				player.Out.SendKeepRemove(this);
			}
		}
		
		/// <summary>
		/// Send Packets to Add Keep and Components
		/// </summary>
		protected void SendKeepInfo()
		{
			foreach (GamePlayer player in ClientService.Instance.GetPlayersOfRegion(CurrentRegion))
			{
				player.Out.SendKeepInfo(this);

				foreach(GameKeepComponent keepComponent in KeepComponents)
					player.Out.SendKeepComponentInfo(keepComponent);
			}
		}
	}
}
