using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using DOL.Database;
using DOL.Events;
using DOL.GS.Keeps;
using DOL.GS.PacketHandler;
using DOL.GS.ServerProperties;
using DOL.Logging;

namespace DOL.GS;

/// <summary>
/// The Living Server (docs/LIVING-SERVER.md): autonomous gamebots remember you, congratulate dings,
/// celebrate server firsts, ask for and give rezzes, raise frontier alarms and keep nemeses. Every
/// part has its own server setting (category "bots"), all on by default since 1.2, and only autonomous
/// gamebots speak; companion bots and real players are never changed. Lines come from the voices
/// corpus (living_server.lines and memory.lines) and are only said where a real player can hear.
/// </summary>
public static partial class AutonomousLivingServer
{
    private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

    public static bool MemoryOn => Properties.BOT_LIVING_MEMORY;
    public static bool GratsOn => Properties.BOT_LIVING_GRATS;
    public static bool FirstsOn => Properties.BOT_LIVING_FIRSTS;
    public static bool DeathOn => Properties.BOT_LIVING_DEATH;
    public static bool AlarmsOn => Properties.BOT_LIVING_ALARMS;
    public static bool NemesisOn => Properties.BOT_LIVING_NEMESIS;

    public static bool AnyOn => MemoryOn || GratsOn || FirstsOn || DeathOn || AlarmsOn || NemesisOn ||
                                AutonomousBotSchedule.Active;

    public const int FlushIntervalMs = 5_000;

    internal static readonly LivingServerTable<(long BotId, string Player), OfflineBotMemoryRecord> Memories =
        new("memory", row => (row.BotId, row.PlayerName), new BotNameComparer());
    internal static readonly LivingServerTable<(long BotId, string Killer), OfflineBotNemesisRecord> Nemeses =
        new("nemesis", row => (row.BotId, row.KillerName), new BotNameComparer());
    internal static readonly LivingServerTable<string, OfflineServerFirstRecord> Firsts =
        new("server first", row => row.Title, StringComparer.OrdinalIgnoreCase);

    private static Timer _flushTimer;
    private static long _nextPulse;

    private sealed class BotNameComparer : IEqualityComparer<(long, string)>
    {
        public bool Equals((long, string) a, (long, string) b) =>
            a.Item1 == b.Item1 && string.Equals(a.Item2, b.Item2, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((long, string) key) =>
            HashCode.Combine(key.Item1, StringComparer.OrdinalIgnoreCase.GetHashCode(key.Item2 ?? string.Empty));
    }

    #region Server lifecycle

    [GameServerStartedEvent]
    public static void OnServerStarted(DOLEvent e, object sender, EventArgs args)
    {
        Load("memory", () => Memories.Load(GameServer.Database.SelectAllObjects<OfflineBotMemoryRecord>()));
        Load("nemesis", () => Nemeses.Load(GameServer.Database.SelectAllObjects<OfflineBotNemesisRecord>()));
        Load("server firsts", () => Firsts.Load(GameServer.Database.SelectAllObjects<OfflineServerFirstRecord>()));
        Load("server firsts reached before records began", () => SeedFirstsOnce(FirstsOn));
        // One-kill nemesis rows older than a week are forgotten, so the table stays small (review 2026-10-16).
        if (NemesisOn)
            Load("old nemesis rows", () => PruneOldNemeses(Nemeses));
        // Rows of characters that were deleted are forgotten too (audit 2026-10-17). Once, at start-up.
        if (MemoryOn && Memories.Count > 0 || NemesisOn && Nemeses.Count > 0)
            Load("rows of deleted characters", PruneDeletedCharacters);
        // #1084: the gamebots' roster rows (personality and skill tier for the launcher), so a save updates its row.
        Load("bot roster profiles", () => BotRosterProfile.Load(GameServer.Database.SelectAllObjects<OfflineBotRosterProfileRecord>()));
        // A seam (Crafting 2.0 WP0): the economy packages' stores load here (none registered by default).
        DOL.GS.CraftingEconomy.EconomyLifecycle.LoadAll(Load);
        GameEventMgr.AddHandler(GamePlayerEvent.LevelUp, new DOLEventHandler(OnPlayerLevelUp));
        GameEventMgr.AddHandler(GamePlayerEvent.RRLevelUp, new DOLEventHandler(OnPlayerRealmRankUp));
        GameEventMgr.AddHandler(GameLivingEvent.Dying, new DOLEventHandler(OnLivingDying));
        GameEventMgr.AddHandler(GamePlayerEvent.GameEntered, new DOLEventHandler(OnPlayerEnteredEngage));
        _nextNemesisPrune = Environment.TickCount64 + NemesisPruneIntervalMs;
        _flushTimer = new Timer(_ =>
        {
            PruneOldNemesesIfDue();
            FlushAll();
        }, null, FlushIntervalMs, FlushIntervalMs);
        if (Log.IsInfoEnabled)
            Log.Info($"Living Server: {Memories.Count} memories, {Nemeses.Count} nemesis rows, {Firsts.Count} server firsts " +
                     $"(memory {MemoryOn}, grats {GratsOn}, firsts {FirstsOn}, death {DeathOn}, alarms {AlarmsOn}, " +
                     $"nemesis {NemesisOn}, schedule {Properties.BOT_SCHEDULE_MODE}, breaks {Properties.BOT_LIVING_BREAKS}).");
    }

    /// <summary>The talking update audit: a real player died; groupmate gamebots react (AutonomousBotGroupChatter).</summary>
    private static void OnLivingDying(DOLEvent e, object sender, EventArgs args)
    {
        // Deeds (bot_living_deeds): a named kill, an enemy kill or the player's own death a bot may have seen.
        if (sender is GameLiving dead)
            AutonomousPlayerDeeds.OnDeath(dead, (args as DyingEventArgs)?.Killer);
        // 1.1.3: a solo player's death is seen by the bots standing by (AutonomousLivingServer.Engage.cs).
        if (sender is GamePlayer { Group: null } solo)
        {
            try
            {
                EngagePlayerDeath(solo);
            }
            catch (Exception exception)
            {
                Log.Warn("Living Server: a bystander's reaction to a death", exception);
            }
        }
        if (sender is not GamePlayer { Group: not null } player)
            return;
        try
        {
            AutonomousBotGroupChatter.OnPlayerDying(player);
        }
        catch (Exception exception)
        {
            Log.Warn("Bot voices: groupmate reaction to a death", exception);
        }
    }

    [GameServerStoppedEvent]
    public static void OnServerStopped(DOLEvent e, object sender, EventArgs args)
    {
        GameEventMgr.RemoveHandler(GamePlayerEvent.LevelUp, new DOLEventHandler(OnPlayerLevelUp));
        GameEventMgr.RemoveHandler(GamePlayerEvent.RRLevelUp, new DOLEventHandler(OnPlayerRealmRankUp));
        GameEventMgr.RemoveHandler(GameLivingEvent.Dying, new DOLEventHandler(OnLivingDying));
        GameEventMgr.RemoveHandler(GamePlayerEvent.GameEntered, new DOLEventHandler(OnPlayerEnteredEngage));
        _flushTimer?.Dispose();
        _flushTimer = null;
        FlushAll(wait: true);
    }

    public static void FlushAll(bool wait = false)
    {
        Memories.Flush(wait);
        Nemeses.Flush(wait);
        Firsts.Flush(wait);
        BotRosterProfile.Flush(wait);
        DOL.GS.CraftingEconomy.EconomyLifecycle.FlushAll(wait);
    }

    #region Pruning (start-up and the flush timer, never the game loop; deletes go through the batched writer)

    public static readonly TimeSpan OldNemesisAge = TimeSpan.FromDays(7);
    /// <summary>A long-running server also forgets old one-kill nemeses, not only at start-up (audit 2026-10-17).</summary>
    public const long NemesisPruneIntervalMs = 6 * 60 * 60_000L;
    private static long _nextNemesisPrune;

    /// <summary>Removes one-kill nemesis rows older than a week. Returns how many.</summary>
    public static int PruneOldNemeses(LivingServerTable<(long BotId, string Killer), OfflineBotNemesisRecord> table) =>
        table.RemoveWhere(row => row.Kills <= 1 && IsOlderThan(row.LastUtc, OldNemesisAge));

    private static void PruneOldNemesesIfDue()
    {
        if (!NemesisOn || Environment.TickCount64 < Volatile.Read(ref _nextNemesisPrune))
            return;
        Volatile.Write(ref _nextNemesisPrune, Environment.TickCount64 + NemesisPruneIntervalMs);
        try
        {
            int pruned = PruneOldNemeses(Nemeses);
            if (pruned > 0 && Log.IsInfoEnabled)
                Log.Info($"Living Server: forgot {pruned} old one-kill nemesis row(s)");
        }
        catch (Exception exception)
        {
            Log.Warn("Living Server: could not prune old nemesis rows", exception);
        }
    }

    /// <summary>
    /// Removes the rows of bots that are not in the roster (offline_world_bots). An empty roster prunes nothing,
    /// so a roster that could not be read never wipes the table. Returns how many.
    /// </summary>
    public static int PruneOrphans<TKey, TRow>(LivingServerTable<TKey, TRow> table, Func<TRow, long> botOf, IReadOnlySet<long> roster)
        where TRow : DOL.Database.DataObject, ILivingServerRow =>
        roster == null || roster.Count == 0 ? 0 : table.RemoveWhere(row => !roster.Contains(botOf(row)));

    private static void PruneDeletedCharacters()
    {
        var roster = GameServer.Database.SelectAllObjects<OfflineWorldBotRecord>().Select(bot => bot.BotId).ToHashSet();
        int memories = MemoryOn ? PruneOrphans(Memories, row => row.BotId, roster) : 0;
        int nemeses = NemesisOn ? PruneOrphans(Nemeses, row => row.BotId, roster) : 0;
        if (memories + nemeses > 0 && Log.IsInfoEnabled)
            Log.Info($"Living Server: forgot {memories} memory and {nemeses} nemesis row(s) of deleted characters");
    }

    #endregion

    /// <summary>True only for a readable time older than the age (an unreadable time is kept).</summary>
    internal static bool IsOlderThan(string utc, TimeSpan age) =>
        DateTime.TryParse(utc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind,
            out DateTime when) && DateTime.UtcNow - when.ToUniversalTime() > age;

    private static void Load(string what, Action load)
    {
        try
        {
            load();
        }
        catch (Exception exception)
        {
            Log.Error($"Living Server: could not load {what}", exception);
        }
    }

    /// <summary>Game-loop pulse (from the group coordinator's tick). Cheap when everything is off.</summary>
    public static void Pulse(long now)
    {
        if (now < _nextPulse)
            return;
        _nextPulse = now + 1_000;
        try
        {
            AutonomousBotSchedule.Pulse(now);
            if (MemoryOn)
                MemoryPulse(now);
            // Bot-led groups: a gamebot leader may invite the player (bot_group_invite_player; /lfg asks anyway).
            BotLedGroups.Pulse(now);
            EngagePulse(now);
            AutonomousLivingWorld.Pulse(now);
            // Tales: the realm's storyteller, the rumour after it, fireside tales in a resting group.
            AutonomousTales.Pulse(now);
            // The play test's sweep (/epictest sweep): nothing unless a GM started one.
            EpicPlaytestSweep.Pulse(now);
            // The economy packages' stores (Crafting 2.0 WP0 seam; none registered by default).
            DOL.GS.CraftingEconomy.EconomyLifecycle.PulseAll(now);
        }
        catch (Exception exception)
        {
            Log.Error("Living Server: pulse failed", exception);
        }
    }

    #endregion

    #region Speaking

    // A No Lifer's buffbot is a parked second character: it never joins the realm's chatter (NoLiferBuffBots has its few lines).
    // A hired companion is a speaker like any gamebot (owner 2026-11-18 09:14: "Companions should have all the same chat
    // framework and structure as any bot you interact or group with"): grats, memory, group talk, rez thanks, tells. One whose
    // player set its Speech to Formal keeps to its formal companion lines (CompanionChat165), so it has one voice too.
    internal static bool IsSpeaker(GameBot bot) => bot?.IsAutonomousWorldBot == true && !bot.IsTemporaryGroupHelper &&
        !CompanionChat165.IsFormal(bot) && !bot.IsNoLiferBuffBot && bot.ObjectState == GameObject.eObjectState.Active && bot.DatabaseID > 0;

    internal static bool CanTalk(GameBot bot) => IsSpeaker(bot) && bot.IsAlive && !bot.InCombat && !bot.IsCasting;

    internal static bool PlayerHears(GameBot bot) => bot?.CurrentRegion != null &&
        ClientService.Instance.GetPlayersOfRegion(bot.CurrentRegion).Any(player =>
            player.ObjectState == GameObject.eObjectState.Active && bot.IsWithinRadius(player, WorldMgr.SAY_DISTANCE));

    /// <summary>Whether the bot is in an RvR party (on its way to or in the frontier fight), not standing about in town.</summary>
    internal static bool InRvrParty(GameBot bot)
    {
        try
        {
            return bot?.Group != null && AutonomousObjectiveAssignments.KindFor(bot) == eAutonomousObjectiveKind.RvR;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static bool GroupHasPlayer(Group group) =>
        group != null && group.GetMembersInTheGroup().Any(member => member is GamePlayer);

    internal static bool RealmHasPlayer(eRealm realm) => ClientService.Instance.GetPlayersOfRealm(realm).Count > 0;

    internal enum Channel { Say, Group, Faction, Guild }

    /// <summary>Says a line in a channel; false when it wasn't said (1.1.3: /faction may hold it at the realm's ceiling).</summary>
    internal static bool Speak(GameBot bot, Channel channel, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !IsSpeaker(bot))
            return false;
        if (channel is Channel.Group or Channel.Guild)
            text = AutonomousRoleplayers.Voice(bot, text);   // /say goes through GameBot.Say, /faction through BroadcastFaction
        switch (channel)
        {
            // PC check 2026-11-19 (build 5154cae): true only when the line went out. A /say with no player in range said nothing
            // and returned true, so LORE_PLACED was logged for a line nobody heard.
            case Channel.Say:
                if (!PlayerHears(bot))
                    return false;
                bot.Say(text);
                return true;
            case Channel.Group:
                if (!GroupHasPlayer(bot.Group))
                    return false;
                // Issue #475: out through the say gate (a pass-through).
                BotSayGate.Say(new BotSayGate.Utterance("group", bot.Name, bot.Realm, text, who: bot), said =>
                {
                    bot.Group.SendMessageToGroupMembers(bot, said, eChatType.CT_Group, eChatLoc.CL_ChatWindow);
                    return said;
                });
                return true;
            case Channel.Faction:
                // #604: the speaker goes with the line, so its CHAT_SAY row carries id= (the transcript check matches a call
                // to the speaker's own RVR_VOICE_EVENT row by it).
                return RealmHasPlayer(bot.Realm) && AutonomousBotChatCoordinator.BroadcastFaction(bot.Name, bot.Realm, text, speaker: bot);
            case Channel.Guild:
                if (bot.Guild == null || !AutonomousBotGuildSocial.HasListener(bot.Guild))
                    return false;
                AutonomousBotGuildSocial.SendGuildLine(bot.Guild, bot.Name, text);
                return true;
        }
        return false;
    }

    /// <summary>Runs an action on the bot's (or player's) timer after a delay, if it is still in the game and the condition still holds then.</summary>
    internal static void Later(GameObject bot, int delayMs, Func<bool> stillValid, Action action)
    {
        if (bot == null)
            return;
        _ = new ECSGameTimer(bot, _ =>
        {
            try
            {
                if (bot.ObjectState == GameObject.eObjectState.Active && (stillValid == null || stillValid()))
                    action();
            }
            catch (Exception exception)
            {
                Log.Warn($"Living Server: delayed line for {bot.Name} failed", exception);
            }
            return 0;
        }, Math.Max(1, delayMs));
    }

    internal static string ClassOf(GameLiving living) => living switch
    {
        GamePlayer player => player.CharacterClass?.Name ?? string.Empty,
        GameBot bot => bot.CharacterClass?.Name ?? bot.ClassName ?? string.Empty,
        _ => string.Empty,
    };

    /// <summary>A race as players say it ("troll", "half ogre", "minotaur").</summary>
    public static string RaceWord(int race)
    {
        if (race is >= 19 and <= 21)
            return "minotaur";   // chat-check: allow minotaur (races 19-21 never exist on the 1.65 client)
        eRace value = (eRace)race;
        if (value == eRace.Unknown || !Enum.IsDefined(value))
            return string.Empty;
        return value == eRace.HalfOgre ? "half ogre" : value.ToString().ToLowerInvariant();
    }

    internal static string RaceOf(GameLiving living) => living switch
    {
        GamePlayer player => RaceWord(player.Race),
        GameBot bot => RaceWord(bot.RaceId),
        _ => string.Empty,
    };

    /// <summary>How players named the other realms in chat.</summary>
    public static string RealmPlural(eRealm realm) => realm switch
    {
        eRealm.Albion => "albs",
        eRealm.Midgard => "mids",
        eRealm.Hibernia => "hibs",
        _ => string.Empty,
    };

    internal static string PlaceOf(GameLiving living) => living?.CurrentZone?.Description ?? string.Empty;

    /// <summary>The frontier keep nearest to a point in the same region (within 6,000 units), or the zone's name.</summary>
    internal static string FrontierPlaceOf(GameLiving living)
    {
        try
        {
            AbstractGameKeep nearest = GameServer.KeepManager.GetFrontierKeeps()
                .Where(keep => keep.Region == living.CurrentRegionID && !keep.IsPortalKeep && !string.IsNullOrEmpty(keep.Name))
                .OrderBy(keep => living.GetDistanceTo(new Point3D(keep.X, keep.Y, keep.Z)))
                .FirstOrDefault();
            if (nearest != null && living.GetDistanceTo(new Point3D(nearest.X, nearest.Y, nearest.Z)) <= 6_000)
                return nearest.Name;
        }
        catch
        {
            // fall back to the zone
        }
        return PlaceOf(living);
    }

    /// <summary>A real player of a class that can resurrect in 2002-2003.</summary>
    public static bool IsRezClass(GamePlayer player) => IsRezClassId(player?.CharacterClass?.ID ?? 0);

    public static bool IsRezClassId(int classId) => classId is
        (int)eCharacterClass.Cleric or (int)eCharacterClass.Friar or (int)eCharacterClass.Healer or
        (int)eCharacterClass.Shaman or (int)eCharacterClass.Druid or (int)eCharacterClass.Warden or
        (int)eCharacterClass.Bard;

    /// <summary>A real player of a rez class who has actually learned a resurrection spell.</summary>
    public static bool CanRez(GamePlayer player)
    {
        if (!IsRezClass(player))
            return false;
        try
        {
            if (player.GetAllUsableListSpells().Any(entry => entry.Item2.OfType<Spell>().Any(spell => spell.SpellType == eSpellType.Resurrect)))
                return true;
            // The usable-spell list missed a level 50 Cleric's Revive in game (2026-10-17: has_rez_spell=False),
            // so the character's own spell lines are checked too: a resurrection at or below the line's level.
            foreach (SpellLine line in player.GetSpellLines())
                if (line != null && SkillBase.GetSpellList(line.KeyName).Any(spell =>
                        spell != null && spell.SpellType == eSpellType.Resurrect && spell.Level <= line.Level))
                    return true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>A private /send from a bot to a player (shown as "Name sends, ...").</summary>
    internal static void Tell(GameBot bot, GamePlayer player, string text, string invites = null)
    {
        if (string.IsNullOrWhiteSpace(text) || !IsSpeaker(bot) || player?.Client == null)
            return;
        text = AutonomousBotVoiceCorpus.ForNow(AutonomousRoleplayers.Voice(bot, text));
        text = ChatPromises.BeforeSend(bot.Name, bot.Realm, text);   // chat 1.2 follow-up: no "omw" whose promise ended unsaid
        // Issue #475: out through the say gate (a pass-through).
        BotSayGate.Say(new BotSayGate.Utterance("tell", bot.Name, bot.Realm, text, player.Name, bot) { Listeners = [player] }, said =>
        {
            ChatUtil.SendSendMessage(player.Client, "Social.ReceiveMessage.Private.Sends", bot.Name, said);
            return said;
        });
        // The talking update: the player's next tell to this bot continues this exchange.
        AutonomousChatThreads.Log.Record(AutonomousChatThreads.Tell(player.Name, bot.Name), bot.DatabaseID, bot.Name, text, invites,
            GameLoop.GameLoopTime);
    }

    #endregion
}
