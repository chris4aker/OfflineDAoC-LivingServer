using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.GS.Spells;
using DOL.Logging;
using VC = DOL.GS.AutonomousBotVoiceCorpus;

namespace DOL.GS;

/// <summary>
/// Combat calls in the real player's group (the talking update). Gamebots in a player's group went silent the moment a fight
/// started, so a group of bots fought like pets. Now they call what is really happening, in /group and briefly: the pull
/// ("inc"), an add ("add, add"), their own low health or power ("need a heal", "oom"), a mez, root, stun, taunt, group heal or
/// rez they are casting right now, a wipe ("run!") and the end of the fight ("gj", "med up"). Every call comes from the
/// group's or the bot's real state; nothing is said on a guess. The decisions are pure (unit-tested); Observe reads the game.
/// </summary>
public static class AutonomousBotCombatCalls
{
    private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

    /// <summary>How often a bot looks at the fight.</summary>
    public const int CheckMs = 1_000;
    /// <summary>At most one call in the group this often (a wipe call excepted).</summary>
    public const int GroupGapMs = 3_500;
    /// <summary>At most one call by a bot this often.</summary>
    public const int BotGapMs = 8_000;
    public const int AddGapMs = 15_000;
    public const int LowHpGapMs = 45_000;
    public const int OomGapMs = 60_000;
    public const int CastGapMs = 20_000;

    public const int LowHpPercent = 30;
    public const int LowHpResetPercent = 50;
    public const int OomPercent = 15;
    public const int OomResetPercent = 40;

    /// <summary>The group's fight as one bot sees it this second.</summary>
    /// <param name="Experience">The experience the group's members hold together now (players and bots); a fight that ends
    /// with more than it started with gave someone experience.</param>
    public sealed record GroupView(bool Fighting, int Enemies, int Members, int Alive, bool Worn, bool PlayerDown = false, bool PlayerFighting = false,
        long Experience = 0);

    public sealed class GroupState
    {
        public bool WasFighting;
        public int MaxEnemies;
        public int DeadAtStart;
        public bool WipeCalled;
        public long LastAdd = long.MinValue / 2;
        public long LastCall = long.MinValue / 2;
        public long LastObserved = long.MinValue / 2;
        /// <summary>When the group's last fight ended (game time).</summary>
        public long LastFightEnded = long.MinValue / 2;
        /// <summary>Whether a player of the group has fought in the current fight.</summary>
        public bool PlayerInFight;
        /// <summary>When the group last ended a fight the player took part in, with nobody dead (game time).</summary>
        public long LastSharedKill = long.MinValue / 2;
        /// <summary>The group's experience when the current fight started.</summary>
        public long ExperienceAtStart;
        /// <summary>Whether the last fight gave anyone in the group experience (an end-of-fight "nice xp" needs it).</summary>
        public bool LastFightGaveExperience;
        /// <summary>#604 step 2: the group's RvR calls (its call board and fight budget).</summary>
        public readonly RvrFightCalls.Budget Rvr = new();
    }

    /// <summary>
    /// #604 step 2: a PvE "pull" or "add" call is not said while realm enemies are in view (the RvR inc says it, with the realm
    /// and the count); every other call is. Pure.
    /// </summary>
    public static bool PveCallFits(string topic, bool realmEnemiesInView) =>
        topic != null && !(realmEnemiesInView && topic is "pull" or "add");

    /// <summary>How long after a fight hunting talk ("nice pull", "good camp") still fits.</summary>
    public const int HuntTalkWindowMs = 10 * 60_000;

    /// <summary>
    /// Whether this group hunted together in the last ten minutes: a fight the player took part in that ended with nobody dead
    /// (RC6 on the owner's PC: a wizard grouped with the player fought alone, died, ran back and said "loot is yours", "clean pull,
    /// ty" and "you have the patience of a saint with these pulls" while the player had not fought at all).
    /// </summary>
    public static bool FoughtRecently(Group group, long now) =>
        group != null && Groups.TryGetValue(group, out GroupState state) && HuntedTogether(state, now);

    /// <summary>The rule of <see cref="FoughtRecently"/> on a group's state. Pure.</summary>
    public static bool HuntedTogether(GroupState state, long now) =>
        state != null && (state.WasFighting && state.PlayerInFight || now - state.LastSharedKill <= HuntTalkWindowMs);

    /// <summary>
    /// Hunting talk: a line about pulls, kills, the camp, xp or drops. Play test 2026-10-27: "you have the patience of a saint with
    /// these pulls" and "loot is yours, I don't need it" in a group that had not fought at all. Pure.
    /// </summary>
    public static bool IsHuntTalk(string line)
    {
        if (string.IsNullOrEmpty(line))
            return false;
        string text = " " + new string(line.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()) + " ";
        return new[] { " pull", " camp", " xp ", " drop", " loot", " kill", " bubble", " med ", " mob", " adds ", " this spot",
            " the spot", " these ", " sit ", " oom", " endurance", " power ", " buff" }.Any(text.Contains);
    }

    /// <summary>"oom, give me a minute", "need a quick med", "low on end", "one more pull then i need a break": a line that says the
    /// speaker is out of power, endurance or health, or needs a rest. Pure.</summary>
    public static bool ClaimsLow(string line)
    {
        if (string.IsNullOrEmpty(line))
            return false;
        string text = " " + new string(line.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()) + " ";
        return new[] { " oom ", " med ", " medding ", " meditate", " low on ", " out of power", " out of mana", " no power", " no mana",
            " need a break", " need a rest", " need to rest", " sit for", " regen ", " need power", " need end " }.Any(text.Contains);
    }

    public sealed class BotState
    {
        public long NextCheck;
        public bool WasLow;
        public bool WasOom;
        public long LastLow = long.MinValue / 2;
        public long LastOom = long.MinValue / 2;
        public long LastCall = long.MinValue / 2;
        public readonly Dictionary<string, long> LastCast = new(StringComparer.Ordinal);
        public object LastHandler;
        /// <summary>A mez, root or stun being cast: called once the target really is held (a resist is not "mezzed").</summary>
        public string PendingCast;
        public GameLiving PendingTarget;
        public long PendingUntil;
    }

    /// <summary>
    /// What the group's fight calls for now, or null: "pull" when it starts, "add" when more enemies join than it had, "wipe"
    /// when half the group has died in it, "kill" or "rest" when it ends (rest more likely when the group is worn). Updates the
    /// state; the caller checks the group gap.
    /// </summary>
    public static string GroupEvent(GroupState state, GroupView view, long now, Random random, bool botsLead = false)
    {
        if (!state.WasFighting && view.Fighting)
        {
            state.WasFighting = true;
            state.MaxEnemies = view.Enemies;
            state.DeadAtStart = view.Members - view.Alive;
            state.WipeCalled = false;
            state.PlayerInFight = view.PlayerFighting;
            state.ExperienceAtStart = view.Experience;
            return view.Enemies >= 1 && random.NextDouble() < PullCallChance(botsLead) ? "pull" : null;
        }
        if (state.WasFighting && view.Fighting)
        {
            state.PlayerInFight |= view.PlayerFighting;
            int dead = view.Members - view.Alive;
            if (!state.WipeCalled && view.Members >= 3 && view.Alive * 2 <= view.Members && dead > state.DeadAtStart)
            {
                state.WipeCalled = true;
                return random.NextDouble() < 0.8 ? "wipe" : null;
            }
            if (view.Enemies > state.MaxEnemies && view.Enemies >= 2)
            {
                state.MaxEnemies = view.Enemies;
                if (now - state.LastAdd < AddGapMs)
                    return null;
                state.LastAdd = now;
                return random.NextDouble() < 0.75 ? "add" : null;
            }
            return null;
        }
        if (state.WasFighting && !view.Fighting)
        {
            state.WasFighting = false;
            state.LastFightEnded = now;
            state.LastFightGaveExperience = view.Experience > state.ExperienceAtStart;
            if (state.PlayerInFight && !state.WipeCalled && view.Alive > 0 && !view.PlayerDown && view.Members - view.Alive <= state.DeadAtStart)
                state.LastSharedKill = now;
            // Play test 2026-10-27: "Gj." in /group just after the player died to a myrkcat.
            if (state.WipeCalled || view.Alive <= 0 || view.PlayerDown)
                return null;
            double roll = random.NextDouble();
            // Chat audit CORPUS-C-024: "clean", "easy" and "smooth" are no end for a fight a groupmate died in; the group rests.
            bool someoneDied = view.Members - view.Alive > state.DeadAtStart;
            if (view.Worn || someoneDied)
                return roll < 0.45 ? "rest" : roll < 0.6 && !someoneDied ? "kill" : null;
            return roll < 0.3 ? "kill" : roll < 0.4 ? "rest" : null;
        }
        return null;
    }

    /// <summary>
    /// What a bot's own state calls for, or null: "low_hp" as its health drops under 30% in a fight, "oom" as a caster's or
    /// healer's power drops under 15%. Each fires once on the way down and again only after the bot has recovered.
    /// </summary>
    public static string SelfEvent(BotState state, bool inCombat, int healthPercent, int manaPercent, bool usesPower, long now, Random random)
    {
        if (healthPercent >= LowHpResetPercent)
            state.WasLow = false;
        if (manaPercent >= OomResetPercent)
            state.WasOom = false;
        if (inCombat && healthPercent > 0 && healthPercent < LowHpPercent && !state.WasLow)
        {
            state.WasLow = true;
            if (now - state.LastLow >= LowHpGapMs && random.NextDouble() < 0.6)
            {
                state.LastLow = now;
                return "low_hp";
            }
        }
        // In a fight only: a healer rezzed with no power is not "oom, slow down" (review 2026-10-26).
        if (inCombat && usesPower && manaPercent < OomPercent && !state.WasOom)
        {
            state.WasOom = true;
            if (now - state.LastOom >= OomGapMs && random.NextDouble() < 0.7)
            {
                state.LastOom = now;
                return "oom";
            }
        }
        return null;
    }

    /// <summary>The call a spell being cast fits ("mez", "root", "stun", "heal_big", "rez", "taunt"), or null.</summary>
    public static string CastTopic(eSpellType type, eSpellTarget target, double value, int enemies) => type switch
    {
        // The mez lines say "the add": only with more than one enemy.
        eSpellType.Mesmerize when enemies >= 2 => "mez",
        eSpellType.Stun when target is eSpellTarget.ENEMY or eSpellTarget.AREA or eSpellTarget.CONE => "stun",
        eSpellType.SpeedDecrease or eSpellType.UnbreakableSpeedDecrease when value >= 99 => "root",
        eSpellType.Heal when target == eSpellTarget.GROUP => "heal_big",
        eSpellType.Resurrect => "rez",
        eSpellType.Taunt => "taunt",
        _ => null
    };

    /// <summary>
    /// How often a pull is called. In a group the player leads, a groupmate says "inc" now and then (the player pulls). In a
    /// party a gamebot leads (bot-led groups, B4) the leader calls its own party's pulls more often, with its own lines
    /// ("pulling", "inc, on me"): that call is the pull's one line, never a second "inc" beside it.
    /// </summary>
    public static double PullCallChance(bool botsLead) => botsLead ? 0.6 : 0.35;

    /// <summary>Who calls a pull: in a party a gamebot leads, its leader when it is alive and saw the fight; anyone otherwise.</summary>
    public static bool LeaderCallsPull(bool botsLead, bool leaderAlive, bool leaderSawFight) => botsLead && leaderAlive && leaderSawFight;

    /// <summary>The calls that wait until the spell has landed on its target.</summary>
    public static bool NeedsLanding(string topic) => topic is "mez" or "root" or "stun";

    private static readonly System.Text.RegularExpressions.Regex PullWords = new(@"\b(pull|bringing)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex CountWords = new(
        @"\b(\d+|one|two|three|four|five|a couple|a few|big one|single)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// A pull call fits the fight: the call comes once the fight has started (the player usually pulls), so no "pulling now",
    /// and a line that counts the enemies ("inc 1", "two of them") only when it is that many. Pure.
    /// </summary>
    public static bool PullLineFits(string text, int enemies)
    {
        if (string.IsNullOrEmpty(text) || PullWords.IsMatch(text))
            return false;
        // "another one" is an add, not a count.
        var count = CountWords.Match(System.Text.RegularExpressions.Regex.Replace(text, @"\banother one\b", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        if (!count.Success)
            return true;
        string word = count.Value.ToLowerInvariant();
        int said = word switch
        {
            "one" or "single" or "big one" => 1, "two" => 2, "three" => 3, "four" => 4, "five" => 5,
            "a couple" => 2, "a few" => 3, _ => int.TryParse(word, out int n) ? n : -1,
        };
        return word == "a few" ? enemies >= 3 : said == enemies;
    }

    /// <summary>How likely a bot calls the spell it casts (a rez nearly always, a stun now and then).</summary>
    public static double CastChance(string topic) => topic switch
    {
        "rez" => 0.7,
        "mez" => 0.5,
        "root" => 0.4,
        "heal_big" => 0.35,
        "stun" => 0.3,
        "taunt" => 0.25,
        _ => 0
    };

    /// <summary>True when a call may go out now (the group and bot gaps), and books it.</summary>
    public static bool Gate(GroupState group, BotState bot, string topic, long now)
    {
        if (topic != "wipe" && now - group.LastCall < GroupGapMs)
            return false;
        // #604 (PR #980 review): in RvR the group's PvE calls share the RvR calls' budget, so both together stay under its cap.
        if (topic != "wipe" && !RvrFightCalls.AllowsPve(group.Rvr, now))
            return false;
        if (now - bot.LastCall < BotGapMs)
            return false;
        group.LastCall = now;
        bot.LastCall = now;
        return true;
    }

    private static readonly ConditionalWeakTable<Group, GroupState> Groups = new();
    private static readonly ConditionalWeakTable<GameBot, BotState> Bots = new();

    /// <summary>
    /// Whether a bot's think looks at the fight (<see cref="Observe"/>): an autonomous gamebot in the real player's group, or
    /// in a gamebot party that hosts the player (bot-led, not a raid party's guest seat). Owner's PC 2026-11-15 (build
    /// 1dc66b6): party albion-f86e88-1370 fought orc beachcombers and a griffin with the player from 01:36 to 01:43 and said
    /// nothing in /group, because a gamebot that leads never enters the player's group (IsPlayerLedGroup) and B4's leader
    /// pull call was never reached. Pure.
    /// </summary>
    public static bool ObservesFight(bool autonomousWorldBot, bool temporaryHelper, bool playerLedGroup, bool hostedNotRaidGuest) =>
        autonomousWorldBot && !temporaryHelper && (playerLedGroup || hostedNotRaidGuest);

    /// <summary><see cref="ObservesFight(bool, bool, bool, bool)"/> for a live bot.</summary>
    public static bool ObservesFight(GameBot bot) =>
        bot != null && ObservesFight(bot.IsAutonomousWorldBot, bot.IsTemporaryGroupHelper, bot.IsPlayerLedGroup,
            BotLedGroups.ViewOf(bot.Group) is { RaidGuest: false });

    /// <summary>From the bot's think: a bot in the real player's group looks at the fight once a second.</summary>
    public static void Observe(GameBot bot)
    {
        if (!AutonomousBotVoices.Enabled || bot?.Group == null || !bot.IsAutonomousWorldBot || bot.IsTemporaryGroupHelper ||
            bot.DatabaseID <= 0)
            return;
        long now = GameLoop.GameLoopTime;
        BotState self = Bots.GetValue(bot, _ => new BotState());
        if (now < self.NextCheck)
            return;
        self.NextCheck = now + CheckMs;
        try
        {
            Group group = bot.Group;
            if (!AutonomousLivingServer.GroupHasPlayer(group))
                return;
            GroupState state = Groups.GetValue(group, _ => new GroupState());
            GameLiving[] members = group.GetMembersInTheGroup().ToArray();
            int enemies = CountEnemies(members);
            lock (state)
            {
                if (now - state.LastObserved >= CheckMs - 100)
                {
                    state.LastObserved = now;
                    var view = new GroupView(members.Any(m => m.IsAlive && m.InCombat), enemies, members.Length,
                        members.Count(m => m.IsAlive), members.Any(m => m.IsAlive && (m.HealthPercent < 50 || m.MaxMana > 0 && m.ManaPercent < 40)),
                        members.Any(m => m is GamePlayer && !m.IsAlive), members.Any(m => m is GamePlayer && m.IsAlive && m.InCombat),
                        GroupExperience(members));
                    // #604 step 2: in RvR, the group's fight calls from its call board's events (inc, target, cc, rez, rp).
                    if (RvrFightCalls.ObserveGroup(bot, group, state.Rvr, now))
                        state.LastCall = now;
                    // B4: in a party a gamebot leads (not a raid party), the leader calls the pull.
                    bool botsLead = BotLedGroups.ViewOf(group) is { RaidGuest: false };
                    string topic = GroupEvent(state, view, now, Random.Shared, botsLead);
                    if (!PveCallFits(topic, state.Rvr.EnemiesInView))
                        topic = null;
                    if (topic != null)
                        CallForGroup(members, state, topic, now, enemies, botsLead ? group.LivingLeader as GameBot : null);
                }
            }
            if (!bot.IsAlive)
                return;
            string own = SelfEvent(self, bot.InCombat, bot.HealthPercent, bot.ManaPercent, UsesPower(bot), now, Random.Shared);
            if (own == null && self.PendingCast != null && (!bot.IsCasting || !ReferenceEquals(bot.CurrentSpellHandler, self.LastHandler)))
            {
                GameLiving target = self.PendingTarget;
                if (target != null && target.IsAlive && Landed(self.PendingCast, target))
                    own = self.PendingCast;
                if (own != null || now > self.PendingUntil)
                    (self.PendingCast, self.PendingTarget) = (null, null);
            }
            if (own == null && bot.IsCasting && bot.CurrentSpellHandler is ISpellHandler handler && !ReferenceEquals(handler, self.LastHandler))
            {
                self.LastHandler = handler;
                Spell spell = handler.Spell;
                string cast = spell == null ? null : CastTopic(spell.SpellType, spell.Target, spell.Value, enemies);
                if (cast != null && (!self.LastCast.TryGetValue(cast, out long last) || now - last >= CastGapMs) &&
                    Random.Shared.NextDouble() < CastChance(cast))
                {
                    self.LastCast[cast] = now;
                    if (NeedsLanding(cast))
                        (self.PendingCast, self.PendingTarget, self.PendingUntil) = (cast, handler.Target, now + 6_000);
                    else
                        own = cast;
                }
            }
            if (own != null)
                lock (state)
                    if (Gate(state, self, own, now) && Say(bot, own, enemies))
                        RvrFightCalls.NotePve(state.Rvr, now);
        }
        catch (Exception exception)
        {
            Log.Warn($"Bot voices: combat call for {bot.Name} failed", exception);
        }
    }

    private static void CallForGroup(GameLiving[] members, GroupState state, string topic, long now, int enemies, GameBot leader = null)
    {
        if (topic != "wipe" && now - state.LastCall < GroupGapMs)
            return;
        // B4: the leader's own pull call is the pull's one line; it falls back to anyone's "inc" only when it has none.
        if (topic == "pull" && leader != null && LeaderCallsPull(true, leader.IsAlive, SawTheFight(leader, members)))
        {
            BotState own = Bots.GetValue(leader, _ => new BotState());
            if (Gate(state, own, topic, now))
            {
                if (SayLeaderPull(leader))
                {
                    RvrFightCalls.NotePve(state.Rvr, now);
                    return;
                }
                state.LastCall = long.MinValue / 2;
                own.LastCall = long.MinValue / 2;
            }
        }
        GameBot[] bots = members.OfType<GameBot>()
            .Where(b => b.IsAlive && b.IsAutonomousWorldBot && !b.IsTemporaryGroupHelper && b.DatabaseID > 0 && SawTheFight(b, members))
            .OrderBy(_ => Random.Shared.Next()).ToArray();
        if (bots.Length == 0)
            return;
        // The pull and adds are seen first by whoever is in the fight, a tank before anyone.
        IEnumerable<GameBot> order = topic is "pull" or "add"
            ? bots.OrderByDescending(b => b.InCombat).ThenByDescending(IsTank)
            : bots;
        foreach (GameBot speaker in order)
        {
            BotState self = Bots.GetValue(speaker, _ => new BotState());
            // A bot that just spoke leaves the call to the next one (review 2026-10-26: a wipe call was lost that way).
            if (!Gate(state, self, topic, now))
                continue;
            if (Say(speaker, topic, enemies, state.LastFightGaveExperience))
            {
                RvrFightCalls.NotePve(state.Rvr, now);
                return;
            }
            // Nothing to say for this bot (its role has no line): let the next one try.
            state.LastCall = long.MinValue / 2;
            self.LastCall = long.MinValue / 2;
        }
    }

    /// <summary>A group call comes from a bot that was there. Play test 2026-10-27: a groupmate at the other end of East
    /// Svealand said "assisting you" and "here it comes" while the player fought alone near Mularn.</summary>
    public const int FightHearingRadius = 3_000;

    public static bool SawTheFight(GameBot bot, IEnumerable<GameLiving> members) =>
        SawTheFight(bot.InCombat, members.Where(member => member is GamePlayer && member.CurrentRegion == bot.CurrentRegion)
            .Select(member => (int?)bot.GetDistanceTo(member)).Min());

    /// <summary>The same rule without a world: whether a bot this far from the player (null: another region) saw the fight. Pure.</summary>
    public static bool SawTheFight(bool inCombat, int? distanceToPlayer) =>
        inCombat || distanceToPlayer is { } distance && distance <= FightHearingRadius;

    private static bool Landed(string topic, GameLiving target) => topic switch
    {
        "mez" => target.IsMezzed,
        "stun" => target.IsStunned,
        "root" => target.effectListComponent?.ContainsEffectForEffectType(eEffect.MovementSpeedDebuff) == true,
        _ => false,
    };

    /// <summary>The leader's pull line (topic lead_pull in the voice corpus), through the group channel's meter like every call.</summary>
    private static bool SayLeaderPull(GameBot leader)
    {
        if (!AutonomousBotVoices.TryLine(leader, "group", out VC.Picked picked, topic: "lead_pull", flags: ["lead_call"]))
            return false;
        AutonomousBotGroupChatter.Send(leader, picked.Text, "none");
        return true;
    }

    private static readonly System.Text.RegularExpressions.Regex ExperienceWords = new(
        @"\b(xp|exp|experience|bubbles?)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// An end-of-fight line fits the kill: one that praises the experience ("nice xp, next") only when the fight gave someone
    /// in the group experience (owner's PC, build b1b6846, 2026-11-18: hired Pannax said "nice xp, next :P" after his player
    /// killed a grey "headless dead" that gave nobody experience). Pure.
    /// </summary>
    public static bool KillLineFits(string text, bool gaveExperience) =>
        !string.IsNullOrEmpty(text) && (gaveExperience || !ExperienceWords.IsMatch(text));

    private static readonly System.Text.RegularExpressions.Regex OwnPowerWords = new(
        @"\b(to med|need power|sitting for power|my power|oom)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// A rest call fits its speaker: one about the speaker's own power ("give me a sec to med", "need power, sitting") only from a
    /// bot that uses power and is under 40% of it (chat audit CORPUS-C-024: a Warrior said "give me a sec to med", a Wizard at full
    /// power "need power, sitting", because the rest call follows the group's state). Pure.
    /// </summary>
    public static bool RestLineFits(string text, bool usesPower, int manaPercent) =>
        !string.IsNullOrEmpty(text) && (!OwnPowerWords.IsMatch(text) || usesPower && manaPercent < OomResetPercent);

    private static readonly System.Text.RegularExpressions.Regex OtherEnemyWords = new(
        @"\b(add|other|the first)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>A root call that names another enemy ("rooted the add", "rooted, kill the other") only when there are two or more
    /// (chat audit CORPUS-C-023: a root on a single monster called "rooted, kill the other"). Pure.</summary>
    public static bool RootLineFits(string text, int enemies) =>
        !string.IsNullOrEmpty(text) && (enemies >= 2 || !OtherEnemyWords.IsMatch(text));

    /// <summary>The experience the group's players and bots hold together.</summary>
    private static long GroupExperience(GameLiving[] members)
    {
        long total = 0;
        foreach (GameLiving member in members)
            total += member switch { GamePlayer player => player.Experience, GameBot bot => bot.Experience, _ => 0 };
        return total;
    }

    private static bool Say(GameBot bot, string topic, int enemies, bool gaveExperience = true)
    {
        Func<VC.Line, bool> filter = topic switch
        {
            "pull" or "add" => line => PullLineFits(line.Text, enemies),
            "kill" => line => KillLineFits(line.Text, gaveExperience),
            "rest" => line => RestLineFits(line.Text, UsesPower(bot), bot.ManaPercent),
            "root" => line => RootLineFits(line.Text, enemies),
            _ => null,
        };
        if (!AutonomousBotVoices.TryLine(bot, "combat", out VC.Picked picked, topic: topic, relax: true, filter: filter))
            return false;
        AutonomousBotGroupChatter.Send(bot, picked.Text, "none");
        return true;
    }

    /// <summary>The distinct live enemies fighting anyone in the group (monsters and enemy players, not pets of the group).</summary>
    private static int CountEnemies(GameLiving[] members)
    {
        var seen = new HashSet<GameLiving>();
        foreach (GameLiving member in members)
        {
            if (member?.attackComponent?.AttackerTracker == null)
                continue;
            foreach (GameLiving attacker in member.attackComponent.AttackerTracker.Attackers)
                if (attacker != null && attacker.IsAlive && !members.Contains(attacker) &&
                    !(attacker is GameNPC npc && npc.Brain is IControlledBrain controlled && members.Contains(controlled.Owner)))
                    seen.Add(attacker);
        }
        return seen.Count;
    }

    private static bool UsesPower(GameBot bot)
    {
        if (bot.CharacterClass == null || bot.MaxMana <= 0)
            return false;
        var cls = (eCharacterClass)bot.CharacterClass.ID;
        return AutonomousBotVoices.IsCasterClass(cls) || BotPartyRoles.IsHealingClass(cls);
    }

    private static bool IsTank(GameBot bot) =>
        bot.CharacterClass != null && BotPartyRoles.For((eCharacterClass)bot.CharacterClass.ID) == BotPartyRole.Tank;
}
