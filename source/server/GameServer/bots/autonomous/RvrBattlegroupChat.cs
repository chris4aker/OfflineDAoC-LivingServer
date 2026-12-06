using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.GS.PacketHandler;
using DOL.Language;
using DOL.Logging;
using VC = DOL.GS.AutonomousBotVoiceCorpus;

namespace DOL.GS;

/// <summary>
/// #604 step 4, owner decision 108A (both parts, 2026-12-01). A: a bot battlegroup's (or zerg's) lead calls are logged
/// (RVR_VOICE_EVENT channel=bg, in RvrFightBoards.Get). B: a player of the realm near a bot battlegroup's lead is invited
/// to its chat group, the 1.65 way a multi-group force talked (/cg; /bg came only with 1.66, FH thread of 24 Oct 2003),
/// with the stock invite dialog. Accepting is the opt-in: he joins a real chat group (so /cg leave works as always) and
/// hears the lead's inc, target, regroup and retreat calls as "[Chat] Lead: ...". One invite per battlegroup per ten
/// minutes (the owner's limit), and (PR #980 review) one per player per ten minutes across every battlegroup, never in a
/// fight, never to a player in a chat group, and never again this session to a player who said no or left one with /cg
/// leave. The chat group closes when the battlegroup ends.
/// Every line goes through the say gate. Tests only until a PC log shows it.
/// </summary>
public static class RvrBattlegroupChat
{
    private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

    /// <summary>Owner, 108A: invites are limited to one per battlegroup per 10 minutes.</summary>
    public const long InviteGapMilliseconds = 10 * 60_000;
    /// <summary>A player this close to the lead (same region) is near the battlegroup.</summary>
    public const int InviteRadius = 4_000;

    /// <summary>PR #980 review: one invite per player this often, whichever battlegroups are about (their ids are serial).</summary>
    public const long PlayerInviteGapMilliseconds = 10 * 60_000;

    private sealed class Entry
    {
        public long LastInvite = long.MinValue / 2;
        public ChatGroup Chat;
        public readonly RvrFightCalls.Budget Budget = new();
        /// <summary>The players who joined through the invite: one missing from the chat group left it (/cg leave).</summary>
        public readonly HashSet<GamePlayer> Joined = new();
    }

    /// <summary>What the server remembers of one player's invites this session (by name; never logged).</summary>
    private sealed class Asked
    {
        public long LastInvite = long.MinValue / 2;
        /// <summary>Said no to an invite, or left a battlegroup's chat group: no more invites this session.</summary>
        public bool Refused;
    }

    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Asked> Players = new(StringComparer.Ordinal);
    private static readonly object Sync = new();

    /// <summary>
    /// PR #980 review: whether a player may be asked now: he never said no or left one this session, his last invite from any
    /// battlegroup is at least <see cref="PlayerInviteGapMilliseconds"/> old, and he is not in a fight. Pure.
    /// </summary>
    public static bool PlayerMayBeAsked(bool refused, long now, long lastInvite, bool inCombat) =>
        !refused && !inCombat && now - lastInvite >= PlayerInviteGapMilliseconds;

    /// <summary>Remembers that a player said no or left (tests and the dialog).</summary>
    public static void NoteRefused(string player)
    {
        if (string.IsNullOrEmpty(player))
            return;
        lock (Sync)
            AskedOf(player).Refused = true;
    }

    /// <summary>Whether a player may be asked now by the remembered state (tests and the live check).</summary>
    public static bool MayAsk(string player, long now, bool inCombat)
    {
        if (string.IsNullOrEmpty(player))
            return false;
        lock (Sync)
            return Players.TryGetValue(player, out Asked asked)
                ? PlayerMayBeAsked(asked.Refused, now, asked.LastInvite, inCombat)
                : PlayerMayBeAsked(false, now, long.MinValue / 2, inCombat);
    }

    /// <summary>Books an invite to a player (tests and the live path).</summary>
    public static void NoteInvited(string player, long now)
    {
        if (string.IsNullOrEmpty(player))
            return;
        lock (Sync)
            AskedOf(player).LastInvite = now;
    }

    private static Asked AskedOf(string player)
    {
        if (!Players.TryGetValue(player, out Asked asked))
            Players[player] = asked = new Asked();
        return asked;
    }

    /// <summary>Whether a battlegroup that last invited at <paramref name="lastInvite"/> may invite again. Pure.</summary>
    public static bool InviteDue(long now, long lastInvite) => now - lastInvite >= InviteGapMilliseconds;

    /// <summary>
    /// Whether a player may be invited: of the lead's realm, in its region within <see cref="InviteRadius"/>, alive, and in
    /// no chat group (his own, or this one already). Pure.
    /// </summary>
    public static bool Invitable(bool sameRealm, bool sameRegion, int distance, bool alive, bool inChatGroup) =>
        sameRealm && sameRegion && alive && !inChatGroup && distance >= 0 && distance <= InviteRadius;

    /// <summary>The line a chat-group call shows, as /cg shows a member's line. Pure.</summary>
    public static string ChatLine(string speaker, string text) => $"[Chat] {speaker}: \"{text}\"";

    /// <summary>The battlegroups with a live entry (tests).</summary>
    public static int Count
    {
        get
        {
            lock (Sync)
                return Entries.Count;
        }
    }

    /// <summary>
    /// From RvrFightBoards.Get when a battlegroup lead's board was built (once a second at most): the invite (B) and the
    /// lead's calls in the chat group from the board's events. Reads the game.
    /// </summary>
    internal static void OnLeadBoard(GameLiving asker, string battlegroupId, RvrFightBoard board)
    {
        if (!AutonomousBotVoices.Enabled || board == null || string.IsNullOrEmpty(battlegroupId) ||
            asker?.Group?.LivingLeader is not GameBot { IsAlive: true, IsAutonomousWorldBot: true, DatabaseID: > 0 } lead)
            return;
        try
        {
            long now = board.BuiltAt;
            GamePlayer invite = null;
            GamePlayer[] listeners;
            Entry entry;
            bool due;
            lock (Sync)
            {
                if (!Entries.TryGetValue(battlegroupId, out entry))
                    Entries[battlegroupId] = entry = new Entry();
                listeners = entry.Chat == null ? Array.Empty<GamePlayer>() : entry.Chat.Members.Keys.OfType<GamePlayer>().ToArray();
                // A player who joined and is no longer in the chat group left it (/cg leave): asked no more this session.
                foreach (GamePlayer gone in entry.Joined.Where(player => Array.IndexOf(listeners, player) < 0).ToList())
                {
                    entry.Joined.Remove(gone);
                    AskedOf(gone.Name).Refused = true;
                }
                due = InviteDue(now, entry.LastInvite);
            }
            // The world is read and the dialog and lines are sent outside the lock (PR #980 review).
            if (due)
            {
                invite = Nearby(lead, now);
                if (invite != null)
                    lock (Sync)
                    {
                        if (InviteDue(now, entry.LastInvite) && MayAskLocked(invite.Name, now, invite.InCombat))
                        {
                            entry.LastInvite = now;
                            AskedOf(invite.Name).LastInvite = now;
                        }
                        else
                            invite = null;
                    }
            }
            if (listeners.Length > 0)
                Calls(lead, board, entry, listeners, now);
            if (invite != null)
                Invite(invite, lead, battlegroupId);
        }
        catch (Exception exception)
        {
            Log.Warn($"Battlegroup chat for {battlegroupId} failed", exception);
        }
    }

    private static bool MayAskLocked(string player, long now, bool inCombat) =>
        Players.TryGetValue(player, out Asked asked)
            ? PlayerMayBeAsked(asked.Refused, now, asked.LastInvite, inCombat)
            : PlayerMayBeAsked(false, now, long.MinValue / 2, inCombat);

    private static GamePlayer Nearby(GameBot lead, long now)
    {
        foreach (GamePlayer player in lead.GetPlayersInRadius(InviteRadius))
        {
            if (player?.Client == null)
                continue;
            bool inChat = player.TempProperties.GetProperty<ChatGroup>(ChatGroup.CHATGROUP_PROPERTY) != null;
            if (Invitable(player.Realm == lead.Realm, player.CurrentRegionID == lead.CurrentRegionID, lead.GetDistanceTo(player),
                    player.IsAlive, inChat) && MayAsk(player.Name, now, player.InCombat))
                return player;
        }
        return null;
    }

    private static void Invite(GamePlayer player, GameBot lead, string battlegroupId)
    {
        string text;
        try
        {
            text = LanguageMgr.GetTranslation(player.Client.Account.Language, "Scripts.Players.Chatgroup.JoinChatGroup", lead.Name);
        }
        catch
        {
            text = null;
        }
        if (string.IsNullOrEmpty(text) || text.StartsWith("Scripts.", StringComparison.Ordinal))
            text = $"{lead.Name} invites you to join a chat group. Do you accept?";
        player.Out.SendCustomDialog(text, (who, response) =>
        {
            if (response == 0x01)
                Join(who, battlegroupId);
            else
                // PR #980 review: a "no" is remembered; no battlegroup asks again this session.
                NoteRefused(who?.Name);
        });
        if (Log.IsInfoEnabled)
            Log.Info($"RVR_BG_CHAT_INVITE bg={battlegroupId} lead={lead.DatabaseID} realm={GlobalConstants.RealmToName(lead.Realm)} region={lead.CurrentRegionID}");
    }

    private static void Join(GamePlayer player, string battlegroupId)
    {
        if (player == null || player.TempProperties.GetProperty<ChatGroup>(ChatGroup.CHATGROUP_PROPERTY) != null)
            return;
        lock (Sync)
        {
            // The battlegroup ended while the dialog was open: nothing to join.
            if (!Entries.TryGetValue(battlegroupId, out Entry entry))
                return;
            entry.Chat ??= new ChatGroup();
            if (entry.Chat.AddPlayer(player, false))
                entry.Joined.Add(player);
        }
    }

    private static void Calls(GameBot lead, RvrFightBoard board, Entry entry, GamePlayer[] listeners, long now)
    {
        foreach (RvrVoiceEvent voice in board.Voice)
        {
            string topic = RvrFightCalls.Topic(voice, battlegroup: true);
            lock (Sync)
                if (topic == null || !RvrFightCalls.Allows(entry.Budget, voice, now))
                    continue;
            (Dictionary<string, string> slots, int count) = RvrFightCalls.Slots(voice, Random.Shared.NextDouble());
            // "regroup on me" only from a lead standing at the rally point (PR #980 review).
            double? toRally = voice.At is { } at && board.RegionId == lead.CurrentRegionID
                ? Math.Sqrt((double)(lead.X - at.X) * (lead.X - at.X) + (double)(lead.Y - at.Y) * (lead.Y - at.Y))
                : null;
            Func<VC.Line, bool> filter = voice.Kind == RvrVoiceKind.Regroup ? line => RvrFightCalls.RegroupLineFits(line.Text, toRally) : null;
            if (!AutonomousBotVoices.TryLine(lead, "combat", out VC.Picked picked, topic: topic, slots: slots,
                    flags: ["bg_chat_lead"], relax: true, filter: filter))
                continue;
            string text = AutonomousBotVoiceCorpus.ForNow(picked.Text);
            lock (Sync)
                RvrFightCalls.Book(entry.Budget, voice, now);
            string shown = BotSayGate.Say(new BotSayGate.Utterance("chatgroup", lead.Name, lead.Realm, text)
            {
                Body = lead, Listeners = listeners, Room = "bg:" + lead.DatabaseID, Act = "rvr_call", LineId = "rvr:" + voice.Kind,
            }, said =>
            {
                string line = ChatLine(lead.Name, said);
                foreach (GamePlayer player in listeners)
                    player.Out.SendMessage(line, eChatType.CT_Chat, eChatLoc.CL_ChatWindow);
                return said;
            });
            if (shown != null)
                RvrFightCalls.LogChatGroupCall(lead, board, voice, count);
        }
    }

    /// <summary>
    /// From RealmWarbandSupport.Pulse (every ten seconds): a battlegroup that is no longer led closes its chat group (each
    /// player gets the stock "You leave the chat group.").
    /// </summary>
    public static void Sweep(IEnumerable<string> liveBattlegroups)
    {
        var live = new HashSet<string>(liveBattlegroups ?? Array.Empty<string>(), StringComparer.Ordinal);
        List<ChatGroup> closing = null;
        lock (Sync)
        {
            foreach (string id in Entries.Keys.Where(id => !live.Contains(id)).ToList())
            {
                if (Entries[id].Chat is { } chat)
                    (closing ??= new List<ChatGroup>()).Add(chat);
                Entries.Remove(id);
            }
        }
        if (closing == null)
            return;
        foreach (ChatGroup chat in closing)
            foreach (GamePlayer player in chat.Members.Keys.OfType<GamePlayer>().ToList())
                try
                {
                    chat.RemovePlayer(player);
                }
                catch (Exception exception)
                {
                    Log.Warn("Battlegroup chat: closing a chat group failed", exception);
                }
    }

    /// <summary>Forgets every battlegroup chat (tests).</summary>
    public static void ResetForTests()
    {
        lock (Sync)
        {
            Entries.Clear();
            Players.Clear();
        }
    }
}
