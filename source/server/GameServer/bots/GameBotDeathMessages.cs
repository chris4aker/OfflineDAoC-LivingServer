using System.Collections.Generic;
using DOL.AI.Brain;
using DOL.GS.Keeps;
using DOL.GS.PacketHandler;
using DOL.GS.ServerProperties;
using DOL.Language;

namespace DOL.GS
{
    /// <summary>
    /// The classic realm-coloured RvR kill line for a gamebot or companion that dies to an enemy realm
    /// ("Saracen was just killed by Ollanie."), sent on CT_KilledByAlb / CT_KilledByMid / CT_KilledByHib to the
    /// same audience as a player's death: the victim's realm, the killer's realm when the killer is a player or a
    /// gamebot, and every realm when <c>DEATH_MESSAGES_ALL_REALMS</c> is on. Each viewer reads the names through
    /// <see cref="AutonomousNameMask"/>. PvE deaths and same-realm deaths keep the plain "X dies!" line.
    /// Players' own deaths are unchanged (GamePlayer.Die).
    /// #1169 (owner decision A, 2026-12-07): of that audience, only a viewer standing in an RvR zone (a classic frontier
    /// zone, New Frontiers, a battleground or an RvR dungeon) or one who took part in the kill reads the line. With about
    /// 3,300 bot RvR kills an hour, the region-wide line was a red line every 3 seconds for a player levelling in Camelot
    /// Hills, whose region the classic Albion frontier shares.
    /// </summary>
    public static class GameBotDeathMessages
    {
        /// <summary>Region-wide lines a region may send at once (burst), before the refill rate applies.</summary>
        public const int RegionBurst = 8;

        /// <summary>One more region-wide line is allowed every this many milliseconds (20 a minute, sustained).</summary>
        public const long RegionRefillMs = 3_000;

        private static readonly Dictionary<ushort, RegionBucket> Buckets = new();
        private static readonly object BucketLock = new();

        /// <summary>The chat type for a kill, or null when it is not an RvR kill (no enemy-realm killer).</summary>
        public static eChatType? RvrChannel(eRealm victimRealm, eRealm killerRealm, bool rvrKiller)
        {
            if (!rvrKiller || victimRealm == eRealm.None || killerRealm == eRealm.None || victimRealm == killerRealm)
                return null;

            return killerRealm switch
            {
                eRealm.Albion => eChatType.CT_KilledByAlb,
                eRealm.Midgard => eChatType.CT_KilledByMid,
                eRealm.Hibernia => eChatType.CT_KilledByHib,
                _ => null,
            };
        }

        /// <summary>Who reads the line: the player death rule (GamePlayer.Die), with gamebots counted as players.</summary>
        public static bool IsAudience(eRealm viewer, eRealm victim, eRealm killer, bool playerLikeKiller, bool allRealms) =>
            viewer == victim || playerLikeKiller && viewer == killer || allRealms;

        /// <summary>
        /// An RvR place: an RvR zone (the classic frontier zones, battleground zones, RvR dungeons), an RvR region (New
        /// Frontiers, the battlegrounds, Darkness Falls), or a shared frontier dungeon the bots fight in (Summoner's Hall is
        /// region 248 here, which neither flag lists; AutonomousDungeonPolicy).
        /// </summary>
        public static bool IsRvrPlace(ushort regionId, ushort zoneId) =>
            Zone.IsRvRZoneId(zoneId) || Region.IsRvRRegionId(regionId) || AutonomousDungeonPolicy.IsSharedCombatDungeon(regionId);

        /// <summary>The viewer stands in an RvR place (<see cref="IsRvrPlace"/>).</summary>
        public static bool IsInRvr(GameObject viewer) =>
            viewer?.CurrentRegion != null && viewer.CurrentZone != null && IsRvrPlace(viewer.CurrentRegionID, viewer.CurrentZone.ID);

        /// <summary>
        /// The viewer made the kill, is grouped with the killer or the victim (a companion's player included), or hurt
        /// the victim, directly or through a pet.
        /// </summary>
        public static bool TookPart(GamePlayer viewer, GameLiving victim, GameLiving killer)
        {
            if (viewer == null)
                return false;
            if (viewer == killer)
                return true;
            Group group = viewer.Group;
            if (group != null && (killer != null && group.IsInTheGroup(killer) || victim != null && group.IsInTheGroup(victim)))
                return true;
            if (victim == null)
                return false;
            // Written under this lock by hits still landing on other threads (GameLiving.AddXPGainer).
            lock (victim.XpGainersLock)
            {
                foreach (GameLiving gainer in victim.XPGainers.Keys)
                {
                    if (gainer == viewer || AutonomousBotRealmPointRewards.ResolveRootRewardOwner(gainer) == viewer)
                        return true;
                }
            }

            return false;
        }

        /// <summary>A player or a gamebot (autonomous or companion): what passes for a player in a kill.</summary>
        public static bool IsPlayerLike(GameLiving living) => StandardMobBrain.IsPlayerLikeNaturalAggroTarget(living);

        /// <summary>
        /// The per-region rate cap, as a token bucket: <see cref="RegionBurst"/> lines at once, then one every
        /// <see cref="RegionRefillMs"/>. A kill the player made himself (<paramref name="playerKill"/>) always gets its
        /// line and still uses a token. A capped kill falls back to the local "X dies!" line.
        /// </summary>
        public static bool TryTakeLine(ushort regionId, long now, bool playerKill)
        {
            lock (BucketLock)
            {
                if (!Buckets.TryGetValue(regionId, out RegionBucket bucket))
                    bucket = new RegionBucket(RegionBurst, now);

                bucket = bucket.Refilled(now);
                bool allowed = playerKill || bucket.Tokens > 0;
                if (bucket.Tokens > 0)
                    bucket = bucket with { Tokens = bucket.Tokens - 1 };
                Buckets[regionId] = bucket;
                return allowed;
            }
        }

        /// <summary>Clears the rate cap (tests).</summary>
        public static void ResetRateCap()
        {
            lock (BucketLock)
                Buckets.Clear();
        }

        internal readonly record struct RegionBucket(int Tokens, long LastRefill)
        {
            public RegionBucket Refilled(long now)
            {
                if (Tokens >= RegionBurst)
                    return new RegionBucket(RegionBurst, System.Math.Max(now, LastRefill));
                long steps = (now - LastRefill) / RegionRefillMs;
                if (steps <= 0)
                    return this;
                int tokens = (int)System.Math.Min(RegionBurst, Tokens + steps);
                long last = tokens >= RegionBurst ? now : LastRefill + steps * RegionRefillMs;
                return new RegionBucket(tokens, last);
            }
        }

        /// <summary>
        /// Sends the classic line for an RvR kill of a gamebot or companion. Returns false (nothing sent) for a PvE or
        /// same-realm death, when no viewer is in an RvR place or took part (#1169), or when the region's rate cap is
        /// used up; the caller then sends the plain "X dies!" line.
        /// </summary>
        internal static bool TryAnnounce(GameBot victim, GameObject killer)
        {
            if (victim?.CurrentRegion is not { } region || killer is not GameLiving living)
                return false;

            bool playerLikeKiller = IsPlayerLike(living);
            if (RvrChannel(victim.Realm, living.Realm, playerLikeKiller || living is GameKeepGuard) is not { } channel)
                return false;

            bool allRealms = Properties.DEATH_MESSAGES_ALL_REALMS;
            List<GamePlayer> audience = null;
            foreach (GamePlayer viewer in ClientService.Instance.GetPlayersOfRegion(region))
            {
                if (IsAudience(viewer.Realm, victim.Realm, living.Realm, playerLikeKiller, allRealms) &&
                    (IsInRvr(viewer) || TookPart(viewer, victim, living)))
                    (audience ??= new List<GamePlayer>()).Add(viewer);
            }

            // #1169: no one near the war reads it, so no line is used up; nearby players get the local "X dies!" line.
            if (audience == null || !TryTakeLine(region.ID, GameLoop.GameLoopTime, living is GamePlayer))
                return false;

            foreach (GamePlayer viewer in audience)
            {
                string language = viewer.Client?.Account?.Language;
                string message = LanguageMgr.GetTranslation(language, "GamePlayer.Die.KilledBy",
                    AutonomousNameMask.NameFor(viewer, victim, 0, true, language),
                    AutonomousNameMask.NameFor(viewer, living, 1, false, language));
                viewer.Out.SendMessage(message, channel, eChatLoc.CL_SystemWindow);
            }

            return true;
        }
    }
}
