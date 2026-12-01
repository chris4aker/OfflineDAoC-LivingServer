using System;
using System.Collections.Generic;

namespace DOL.GS;

/// <summary>
/// Bot-led groups, step B4 (docs/BOT-LED-GROUPS.md, "B4 as built"): a gamebot party that hosts the player (or did until
/// the player left) looks for a replacement when a member leaves. The leader asks in /lfg for the missing role ("lf 1
/// more, need a healer"), takes a free gamebot of that role and a fitting level that is waiting for a group, through the
/// duty lease (a gamebot someone else holds is never taken), and the recruit travels to the party on its own, as any
/// party member does. After <see cref="GiveUpAfterMs"/> the leader gives up: the party carries on short-handed when it
/// still has a tank, a healer and a damage dealer, and ends otherwise. The pure rules; the glue is in
/// AutonomousBotGroupCoordinator.Replacement.cs.
/// </summary>
public static class AutonomousPartyReplacement
{
    /// <summary>The leader looks for a recruit this often.</summary>
    public const long SearchEveryMs = 15_000;
    /// <summary>The leader gives up after five minutes.</summary>
    public const long GiveUpAfterMs = 5 * 60_000L;
    /// <summary>A recruit is at most this many minutes' travel from the leader (the formation's own limit).</summary>
    public const double MaximumTravelMinutes = AutonomousBotGroupCoordinator.MaximumPveRecruitmentMinutes;

    /// <summary>The phases in which a party takes a recruit: on its way or at its camp, not while meeting up or ending.</summary>
    private static readonly HashSet<string> RecruitingPhases = new(StringComparer.Ordinal) { "Choosing group target", "Traveling", "Grinding" };

    /// <summary>
    /// A replacement is looked for when a member left a PvE party that hosts the player, or the player left it (the design:
    /// "the group carries on without you and looks for a replacement"); not for a raid's party (the raid refills its own),
    /// not for bot-only parties (they keep today's rules), not while meeting up or ending, and only with a seat free.
    /// </summary>
    public static bool Wanted(bool hostsOrHostedPlayer, bool raidParty, bool ending, string phase, int members, int maxMembers) =>
        hostsOrHostedPlayer && !raidParty && !ending && phase != null && RecruitingPhases.Contains(phase) && members < maxMembers;

    /// <summary>
    /// 1.2.1 (#423): a party on its way or at its camp with a seat free looks for one more member now and then, as 2003
    /// groups picked people up on the way. The first look comes this long after the party sets off...
    /// </summary>
    public const long OpenSeatFirstMs = 2 * 60_000L;
    /// <summary>...and the next this long after the last search ended (a recruit found or not).</summary>
    public const long OpenSeatEveryMs = 10 * 60_000L;

    /// <summary>
    /// 1.2.1 (#423): a PvE party, bot-only or hosting the player, takes a new member on the way or at its camp (not a raid's
    /// party, not while meeting up, regrouping after a wipe or ending, not while a search already runs) when a seat is free.
    /// Whether it is time for a look is <see cref="OpenSeatDue"/>.
    /// </summary>
    public static bool OpenSeatWanted(bool pve, bool raidParty, bool ending, bool regrouping, string phase, int members, int maxMembers,
        bool searching) =>
        pve && !raidParty && !ending && !regrouping && !searching && phase != null && RecruitingPhases.Contains(phase) && members < maxMembers;

    /// <summary>It is time for the next open-seat look (<paramref name="nextAt"/> is 0 before the first look was timed).</summary>
    public static bool OpenSeatDue(long now, long nextAt) => nextAt > 0 && now >= nextAt;

    /// <summary>
    /// The role an open seat asks for, by the existing role rules: a healer when the party has none, else a tank when it
    /// has none, else a damage dealer (the player's own role counts).
    /// </summary>
    public static BotPveGroupRole OpenSeatRole(int tanks, int healers) =>
        healers == 0 ? BotPveGroupRole.Healer : tanks == 0 ? BotPveGroupRole.Tank : BotPveGroupRole.Attacker;

    /// <summary>The role as the /lfg market's recruit post says it ("healer", "tank", "dps").</summary>
    public static string PostNeed(BotPveGroupRole role) => role switch
    {
        BotPveGroupRole.Healer => "healer",
        BotPveGroupRole.Tank => "tank",
        _ => "dps",
    };

    /// <summary>One search for a missing role.</summary>
    public sealed class Search
    {
        public Search(BotPveGroupRole role, long since, bool holdsParty)
        {
            Role = role;
            Since = since;
            NextTry = since;
            HoldsParty = holdsParty;
        }

        public BotPveGroupRole Role { get; }
        public long Since { get; }
        public long NextTry { get; set; }
        /// <summary>The party lost its tank, healer or damage dealer: it waits (no pulls) instead of ending, until the give-up.</summary>
        public bool HoldsParty { get; set; }
        public bool Asked { get; set; }
        public int Tries { get; set; }
        /// <summary>1.2.1 (#423): a look for one more member for a free seat, not a replacement for one who left.</summary>
        public bool OpenSeat { get; init; }
    }

    public enum Step { Wait, TryNow, GiveUpCarryOn, GiveUpEnd }

    /// <summary>
    /// What a search does on one pass: wait for its next try, try now, or give up after <see cref="GiveUpAfterMs"/>:
    /// carry on short-handed when the party is still viable, end it otherwise.
    /// </summary>
    public static Step Next(Search search, long now, bool viable)
    {
        if (search == null)
            return Step.Wait;
        if (now - search.Since >= GiveUpAfterMs)
            return viable || search.OpenSeat ? Step.GiveUpCarryOn : Step.GiveUpEnd;
        return now >= search.NextTry ? Step.TryNow : Step.Wait;
    }

    /// <summary>The search keeps a party that lost its core alive (no pulls) until it gives up.</summary>
    public static bool HoldsParty(Search search, long now) =>
        search != null && search.HoldsParty && now - search.Since < GiveUpAfterMs;

    /// <summary>
    /// A gamebot as the recruit search sees it. <paramref name="Free"/>: alive, in no group, not fighting, not on a stable
    /// route or a corpse run. <paramref name="LeaseAllows"/>: the duty lease would give it to this party (nothing that
    /// outranks the party holds it). <paramref name="WaitingForGroup"/>: its own goal is a group (it is not taken from a
    /// solo task, a raid, the frontier or a battleground).
    /// </summary>
    public readonly record struct Candidate(bool Free, bool LeaseAllows, bool WaitingForGroup, bool SameRealm, int Level, bool FillsRole,
        double TravelMinutes);

    /// <summary>The recruit fits the party's level: within five levels of its average, or both at 50 (the formation's rule).</summary>
    public static bool LevelFits(int partyLevel, int level) => AutonomousBotGroupCoordinator.LevelsCompatible(partyLevel, level);

    /// <summary>
    /// The recruit: a free gamebot of the realm waiting for a group, that the lease allows, of the missing role and a
    /// fitting level, within <see cref="MaximumTravelMinutes"/>; the nearest by travel, then the closest level. -1 when
    /// none fits.
    /// </summary>
    public static int Pick(IReadOnlyList<Candidate> candidates, int partyLevel)
    {
        int best = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            Candidate c = candidates[i];
            if (!c.Free || !c.LeaseAllows || !c.WaitingForGroup || !c.SameRealm || !c.FillsRole || !LevelFits(partyLevel, c.Level) ||
                c.TravelMinutes < 0 || c.TravelMinutes > MaximumTravelMinutes)
                continue;
            if (best < 0 || c.TravelMinutes < candidates[best].TravelMinutes ||
                c.TravelMinutes == candidates[best].TravelMinutes && Math.Abs(c.Level - partyLevel) < Math.Abs(candidates[best].Level - partyLevel))
                best = i;
        }
        return best;
    }

    /// <summary>The role as a 2003 /lfg line says it ({need}): "a healer", "a tank", "dps".</summary>
    public static string NeedWord(BotPveGroupRole role) => role switch
    {
        BotPveGroupRole.Healer => "a healer",
        BotPveGroupRole.Tank => "a tank",
        _ => "dps",
    };

    /// <summary>
    /// An /lfg ask goes out only while the realm's /lfg is under its ceiling (the chat budget's band), so a recruiting
    /// party never makes the channel busier than the busiest a 2003 /lfg got.
    /// </summary>
    public static bool LfgFits(double measuredPerMinute, double ceiling) => measuredPerMinute < ceiling;

    /// <summary>
    /// #853 (rc.3 PC log: 1,869 asks said with no player online): an ask is queued only when a player of the realm is online
    /// to read it (/lfg reaches every player of the realm) and the channel is under its ceiling. Otherwise the search goes on
    /// without it and may ask on a later try.
    /// </summary>
    public static bool AskWanted(bool heard, double measuredPerMinute, double ceiling) => heard && LfgFits(measuredPerMinute, ceiling);

    /// <summary>
    /// #853 (663 of 1,869 asks went out 1-3 s after the seat was filled): when the queued ask comes due it is said only if
    /// the same search is still the party's open one, the party is not ending, a seat is still free and a player of the realm is online to read it
    /// (rc.3 PC log: 1,869 asks said with no player online; /lfg reaches every player of the realm).
    /// </summary>
    public static bool AskStillDue(bool sameSearch, bool ending, int members, int maxMembers, bool heard) =>
        sameSearch && !ending && members < maxMembers && heard;

    /// <summary>A party out this long may say it has been at it "all night" (with the line's own "not daytime" need).</summary>
    public const long LongSessionMs = 2 * 60 * 60_000L;

    /// <summary>A "still lf ..." line needs an ask for the same need said this recently.</summary>
    public const long AskedBeforeMs = 30 * 60_000L;

    /// <summary>
    /// #853: the flags an /lfg ask may claim, each only when it is true (the lines that claim it need it):
    /// "replacing" a member really left (not a free seat), "last_seat" exactly one seat is free, "asked_before" the party
    /// asked for the same need in the last <see cref="AskedBeforeMs"/>, "long_session" it has been out
    /// <see cref="LongSessionMs"/> or more, "at_camp" it is at its camp now. Pure.
    /// </summary>
    public static List<string> AskFlags(bool openSeat, int members, int maxMembers, long sessionAgeMs, bool grinding,
        BotPveGroupRole role, BotPveGroupRole? lastAskRole, long sinceLastAskMs)
    {
        var flags = new List<string> { "recruiting", "in_group" };
        if (!openSeat)
            flags.Add("replacing");
        if (maxMembers - members == 1)
            flags.Add("last_seat");
        if (lastAskRole == role && sinceLastAskMs >= 0 && sinceLastAskMs < AskedBeforeMs)
            flags.Add("asked_before");
        if (sessionAgeMs >= LongSessionMs)
            flags.Add("long_session");
        if (grinding)
            flags.Add("at_camp");
        return flags;
    }

    /// <summary>The claim flags an ask must not carry over from the bot's own state when they are not true of the party.</summary>
    public static List<string> AskWithoutFlags(IReadOnlyCollection<string> flags)
    {
        var without = new List<string>();
        foreach (string flag in new[] { "replacing", "last_seat", "asked_before", "long_session", "at_camp" })
            if (!flags.Contains(flag))
                without.Add(flag);
        return without;
    }

    /// <summary>
    /// #853 (rc.3: "lfm Ardagh", "down in trained guagaran", "lfm {dungeon} run" naming a dungeon the party is not in): the
    /// ask's place slots. {camp} is the monster the party hunts (its camp, else the camp it is heading for), never the town
    /// or zone the leader stands in; {dungeon} is the camp's dungeon only when the camp is in one. A null slot keeps every
    /// line that needs it from being picked. Pure.
    /// </summary>
    public static Dictionary<string, string> AskPlaceSlots(string campMonster, bool campInDungeon, string campZone)
    {
        string camp = string.IsNullOrWhiteSpace(campMonster) ? null : campMonster;
        string dungeon = camp != null && campInDungeon && !string.IsNullOrWhiteSpace(campZone) ? campZone : null;
        return new Dictionary<string, string>(StringComparer.Ordinal) { ["camp"] = camp, ["dungeon"] = dungeon };
    }

    /// <summary>The ask when no corpus line fits: with the camp when there is one, else just the need.</summary>
    public static string FallbackAsk(bool hasCamp) => hasCamp ? "lf 1 more, need {need} for {camp}" : "lf 1 more, need {need}";
}
