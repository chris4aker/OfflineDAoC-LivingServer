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
        /// same-realm death, or when the region's rate cap is used up; the caller then sends the plain "X dies!" line.
        /// </summary>
        internal static bool TryAnnounce(GameBot victim, GameObject killer)
        {
            if (victim?.CurrentRegion is not { } region || killer is not GameLiving living)
                return false;

            bool playerLikeKiller = IsPlayerLike(living);
            if (RvrChannel(victim.Realm, living.Realm, playerLikeKiller || living is GameKeepGuard) is not { } channel)
                return false;

            if (!TryTakeLine(region.ID, GameLoop.GameLoopTime, living is GamePlayer))
                return false;

            bool allRealms = Properties.DEATH_MESSAGES_ALL_REALMS;
            foreach (GamePlayer viewer in ClientService.Instance.GetPlayersOfRegion(region))
            {
                if (!IsAudience(viewer.Realm, victim.Realm, living.Realm, playerLikeKiller, allRealms))
                    continue;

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
