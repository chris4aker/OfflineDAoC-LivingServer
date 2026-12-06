using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Reflection;
using System.Threading.Tasks;
using DOL.Database;
using DOL.GS;
using DOL.GS.PacketHandler;
using NUnit.Framework;
using F = DOL.GS.RealmMinstrels.ListenerFacts;
using T = DOL.GS.RealmMinstrels.TownCandidate;
using S = DOL.GS.RealmMinstrels.SavedSpot;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1098: realm minstrels who sing the lore (owner decisions 10A-15B). Placement picks the capital and the two busiest
    /// towns; performers are never population; the listening gate (urgent tasks, personality, the crowd cap, companions and
    /// player groups); the songs parse and pass the schema. The lore linters (lint_lore, strict fourth_wall, name_counts)
    /// check the verse in tools/lore/tests/test_songs.py and CI's lore steps.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class UT_RealmMinstrels
    {
        // GameObject's type initializer reads the database: a test double with empty reads (UT_BotQuietSongs's pattern).
        private static readonly IObjectDatabase EmptyDatabase = DispatchProxy.Create<IObjectDatabase, UT_UnobservedConcentration.EmptyReads>();
        private sealed class Server : GameServer
        {
            protected override IObjectDatabase DataBaseImpl => EmptyDatabase;
        }
        private GameServer _previous;

        [SetUp] public void Setup()
        {
            _previous = GameServer.Instance;
            GameServer.LoadTestDouble((Server)RuntimeHelpers.GetUninitializedObject(typeof(Server)));
        }

        [TearDown] public void Cleanup() => GameServer.LoadTestDouble(_previous);

        private static readonly BotPersonality Plain = new(BotPersonalityType.Leveler, new BotPersonalityTraits(3, 3, 3, 3, 3));
        private static readonly BotPersonality Social = new(BotPersonalityType.Socialite, new BotPersonalityTraits(4, 3, 8, 4, 8));
        private static readonly BotPersonality Patient = new(BotPersonalityType.Crafter, new BotPersonalityTraits(3, 1, 5, 8, 4));

        private static F Free(BotPersonality personality, bool idle = false) =>
            new(IsGamebot: true, IsCompanion: false, InPlayerGroup: false, Fighting: false, Dead: false, Urgent: null, Idle: idle,
                Personality: personality, PersonalitiesOn: true);

        private static string RepoRoot()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "docs", "encounters", "epic-encounters.json")))
                dir = Path.GetDirectoryName(dir);
            if (dir == null)
                Assert.Ignore("Repository not found beside the tests.");
            return dir;
        }

        #region Placement

        private static readonly T[] Towns =
        [
            new("City of Camelot", eRealm.Albion, 10, 36_000, 30_000, 2_000, true),
            new("Cotswold Village", eRealm.Albion, 1, 560_000, 510_000, 1_500, false),
            new("Ludlow", eRealm.Albion, 1, 530_000, 380_000, 1_500, false),
            new("Humberton", eRealm.Albion, 1, 515_000, 360_000, 1_500, false),
            new("West Downs", eRealm.Albion, 1, 600_000, 450_000, 1_500, false),
            new("Mularn", eRealm.Midgard, 100, 800_000, 720_000, 1_500, false),
        ];

        private static IEnumerable<S> At(T town, int present, int bound = 0, eRealm? realm = null) =>
            Enumerable.Range(0, present).Select(i => new S(realm ?? town.Realm, town.Region, town.X + i, town.Y, false))
                .Concat(Enumerable.Range(0, bound).Select(i => new S(realm ?? town.Realm, town.Region, town.X, town.Y + i, true)));

        [Test]
        public void PlacementPicksTheCapitalAndTheTwoBusiestTowns()
        {
            var spots = At(Towns[4], 9).Concat(At(Towns[2], 3, 4)).Concat(At(Towns[1], 1, 2)).ToList();   // 18, 10, 4
            List<RealmMinstrels.TownPick> picks = RealmMinstrels.ChooseTowns(eRealm.Albion, Towns, spots);
            Assert.That(picks.Select(p => (p.Town.Name, p.Source, p.Score)), Is.EqualTo(new[]
            {
                ("City of Camelot", "capital", 0), ("West Downs", "measured", 18), ("Ludlow", "measured", 10),
            }));
        }

        [Test]
        public void AFreshWorldFallsBackOnTheStartTowns()
        {
            List<RealmMinstrels.TownPick> picks = RealmMinstrels.ChooseTowns(eRealm.Albion, Towns, []);
            Assert.That(picks.Select(p => (p.Town.Name, p.Source)), Is.EqualTo(new[]
            {
                ("City of Camelot", "capital"), ("Cotswold Village", "fallback"), ("Ludlow", "fallback"),
            }));
            // One measured town: the fallback fills the other place and never repeats it.
            picks = RealmMinstrels.ChooseTowns(eRealm.Albion, Towns, At(Towns[1], 2).ToList());
            Assert.That(picks.Select(p => (p.Town.Name, p.Source)), Is.EqualTo(new[]
            {
                ("City of Camelot", "capital"), ("Cotswold Village", "measured"), ("Ludlow", "fallback"),
            }));
        }

        [Test]
        public void OnlyTheRealmsOwnBotsInsideATownCount()
        {
            var spots = At(Towns[3], 5, realm: eRealm.Midgard)                                                 // another realm
                .Append(new S(eRealm.Albion, 1, Towns[3].X + 1_600, Towns[3].Y, false))                    // outside the circle
                .Append(new S(eRealm.Albion, 2, Towns[3].X, Towns[3].Y, false))                            // another region
                .ToList();
            Dictionary<T, int> scores = RealmMinstrels.Scores(eRealm.Albion, Towns, spots);
            Assert.That(scores.Values.Sum(), Is.Zero);
            Assert.That(scores.Keys.Any(town => town.Capital), Is.False, "the capital is never scored: it always has one");
            Assert.That(RealmMinstrels.Scores(eRealm.Albion, Towns, At(Towns[3], 2, 3))[Towns[3]],
                Is.EqualTo(2 * RealmMinstrels.PresentWeight + 3 * RealmMinstrels.BindWeight));
        }

        #endregion

        #region Not population

        [Test]
        public void PerformersAreNeverCountedInPopulation()
        {
            var performer = (RealmPerformer)RuntimeHelpers.GetUninitializedObject(typeof(RealmPerformer));
            var gamebot = (GameBot)RuntimeHelpers.GetUninitializedObject(typeof(GameBot));
            var townNpc = (GameNPC)RuntimeHelpers.GetUninitializedObject(typeof(GameNPC));
            Assert.Multiple(() =>
            {
                Assert.That(performer, Is.Not.InstanceOf<GameBot>(), "never a gamebot, so never in the registry or the roster");
                Assert.That(performer, Is.Not.InstanceOf<GamePlayer>());
                Assert.That(RealmMinstrels.CountsInPopulation(performer), Is.False);
                Assert.That(RealmMinstrels.CountsInPopulation(townNpc), Is.False);
                Assert.That(RealmMinstrels.CountsInPopulation(gamebot), Is.True);
                Assert.That(RealmMinstrels.Census(new GameObject[] { performer, gamebot, townNpc, gamebot }), Is.EqualTo(2));
            });
        }

        #endregion

        #region Listening

        [Test]
        public void AnUrgentTaskBotNeverStops()
        {
            var urgent = new (string Name, string Task)[]
            {
                ("group", RealmMinstrels.UrgentTask(true, false, false, false, false, false, false)),
                ("forming party", RealmMinstrels.UrgentTask(false, true, false, false, false, false, false)),
                ("rvr", RealmMinstrels.UrgentTask(false, false, true, false, false, false, false)),
                ("raid", RealmMinstrels.UrgentTask(false, false, false, true, false, false, false)),
                ("riding", RealmMinstrels.UrgentTask(false, false, false, false, true, false, false)),
                ("relic", RealmMinstrels.UrgentTask(false, false, false, false, false, true, false)),
                ("promise", RealmMinstrels.UrgentTask(false, false, false, false, false, false, true)),
                // Review of #1099: a crafter with an order or on its craft trip counts as on a break (Idle), and still walks on.
                ("craft", RealmMinstrels.UrgentTask(false, false, false, false, false, false, false, craft: true)),
            };
            Assert.That(RealmMinstrels.UrgentTask(false, false, false, false, false, false, false), Is.Null);
            Assert.That(urgent.Single(u => u.Name == "craft").Task, Is.EqualTo("craft"));
            foreach ((string name, string task) in urgent)
            {
                Assert.That(task, Is.Not.Null, name);
                // The most willing listener there is: idle, sociable, a crowd forming, the luckiest roll.
                F facts = Free(Social, idle: true) with { Urgent = task };
                Assert.That(RealmMinstrels.Decide(facts, 0, true, 0.0), Is.EqualTo(new RealmMinstrels.ListenDecision(false, task)), name);
            }
            Assert.That(RealmMinstrels.Decide(Free(Social, true) with { Fighting = true }, 0, true, 0.0).Stop, Is.False, "a fight");
            Assert.That(RealmMinstrels.Decide(Free(Social, true) with { Dead = true }, 0, true, 0.0).Stop, Is.False, "dead");
        }

        [Test]
        public void ThePersonalityGate()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RealmMinstrels.Decide(Free(Plain, idle: true), 0, false, 0.54), Is.EqualTo(new RealmMinstrels.ListenDecision(true, "idle")));
                Assert.That(RealmMinstrels.Decide(Free(Plain, idle: true), 0, false, 0.56).Stop, Is.False);
                Assert.That(RealmMinstrels.Decide(Free(Social), 0, false, 0.34), Is.EqualTo(new RealmMinstrels.ListenDecision(true, "sociable")));
                Assert.That(RealmMinstrels.Decide(Free(Social), 0, false, 0.36).Stop, Is.False);
                Assert.That(RealmMinstrels.Decide(Free(Patient), 0, false, 0.24), Is.EqualTo(new RealmMinstrels.ListenDecision(true, "patient")));
                Assert.That(RealmMinstrels.Decide(Free(Patient), 0, false, 0.26).Stop, Is.False);
                Assert.That(RealmMinstrels.Decide(Free(Plain), 0, true, 0.0), Is.EqualTo(new RealmMinstrels.ListenDecision(false, "not-interested")),
                    "a busy, unsociable, impatient bot walks on even past a crowd");
                // A crowd draws more: 0.35 becomes 0.525.
                Assert.That(RealmMinstrels.Decide(Free(Social), 0, true, 0.5).Stop, Is.True);
                // Personalities off: only the idle rule holds.
                Assert.That(RealmMinstrels.Decide(Free(Social) with { PersonalitiesOn = false }, 0, false, 0.0).Stop, Is.False);
                Assert.That(RealmMinstrels.Decide(Free(Social, true) with { PersonalitiesOn = false }, 0, false, 0.0).Stop, Is.True);
            });
            foreach (double roll in new[] { 0.0, 0.3, 0.7, 1.0 })
            foreach (BotPersonality personality in new[] { Plain, Social, Patient })
                Assert.That(RealmMinstrels.ListenSeconds(personality, true, roll), Is.InRange(20, 90));
            Assert.That(RealmMinstrels.ListenSeconds(Patient, true, 0.5), Is.GreaterThan(RealmMinstrels.ListenSeconds(Plain, true, 0.5)));
            Assert.That(new[] { RealmMinstrels.Applause(0.1), RealmMinstrels.Applause(0.9) }, Is.EqualTo(new[] { eEmote.Clap, eEmote.Cheer }));
        }

        [Test]
        public void TheCrowdIsCapped()
        {
            F keen = Free(Social, idle: true);
            Assert.Multiple(() =>
            {
                Assert.That(RealmMinstrels.Decide(keen, RealmMinstrels.UsualCap - 1, false, 0.0).Stop, Is.True);
                Assert.That(RealmMinstrels.Decide(keen, RealmMinstrels.UsualCap, false, 0.0), Is.EqualTo(new RealmMinstrels.ListenDecision(false, "crowd-full")));
                Assert.That(RealmMinstrels.Decide(keen, RealmMinstrels.UsualCap, true, 0.0).Stop, Is.True, "a crowd forms past the usual few");
                Assert.That(RealmMinstrels.Decide(keen, RealmMinstrels.CrowdCap, true, 0.0).Reason, Is.EqualTo("crowd-full"));
                Assert.That(RealmMinstrels.CrowdCap, Is.EqualTo(8), "owner 13A: about 8");
            });
            // Bots decide on parallel AI turns: the cap holds under the performance's lock.
            foreach (bool crowd in new[] { false, true })
            {
                var performance = new MinstrelPerformance(new RealmSong("s", "S", "e", ["a", "b", "c", "d"]), crowd);
                Parallel.For(1, 200, id => performance.TryJoin(id, null, keen, 0.0));
                Assert.That(performance.Count, Is.EqualTo(RealmMinstrels.Cap(crowd)));
                Assert.That(performance.Peak, Is.EqualTo(RealmMinstrels.Cap(crowd)));
            }
        }

        [Test]
        public void CompanionsAndPlayerGroupBotsNeverStopAndPlayersAreNeverListeners()
        {
            F keen = Free(Social, idle: true);
            Assert.Multiple(() =>
            {
                Assert.That(RealmMinstrels.Decide(keen with { IsCompanion = true }, 0, true, 0.0), Is.EqualTo(new RealmMinstrels.ListenDecision(false, "companion")));
                Assert.That(RealmMinstrels.Decide(keen with { InPlayerGroup = true }, 0, true, 0.0), Is.EqualTo(new RealmMinstrels.ListenDecision(false, "player-group")));
                Assert.That(RealmMinstrels.Decide(keen with { IsGamebot = false }, 0, true, 0.0), Is.EqualTo(new RealmMinstrels.ListenDecision(false, "not-a-gamebot")));
            });
        }

        [Test]
        public void PerformancesComeEveryTenToFifteenMinutesAndNeverRepeatASongTwiceRunning()
        {
            Assert.That(RealmMinstrels.NextGapMs(0), Is.EqualTo(10 * 60_000));
            Assert.That(RealmMinstrels.NextGapMs(1), Is.EqualTo(15 * 60_000));
            for (int last = 0; last < 5; last++)
            for (double roll = 0; roll < 1; roll += 0.01)
                Assert.That(RealmMinstrels.NextSong(5, last, roll), Is.InRange(0, 4).And.Not.EqualTo(last));
            Assert.That(RealmMinstrels.NextSong(1, 0, 0.5), Is.Zero);
            foreach (eRealm realm in new[] { eRealm.Albion, eRealm.Midgard, eRealm.Hibernia })
                Assert.That(RealmMinstrels.TitleFor(realm), Is.EqualTo(realm switch
                {
                    eRealm.Albion => "Albion Minstrel", eRealm.Midgard => "Midgard Skald", _ => "Hibernia Bard",
                }));
        }

        #endregion

        #region Songs

        [Test]
        public void EveryRealmHasItsSongBookAndItPassesTheSchema()
        {
            Assert.That(RealmSongs.Problems, Is.Empty);
            var eras = LoreBible.Current.Histories.SelectMany(h => h.Eras).Select(e => e.Id).ToHashSet();
            var (books, problems) = RealmSongs.Parse(LoreBible.EmbeddedFiles(), eras);
            Assert.That(problems, Is.Empty);
            Assert.That(books.Select(b => b.Realm), Is.EquivalentTo(new[] { eRealm.Albion, eRealm.Midgard, eRealm.Hibernia }));
            foreach (RealmSongBook book in books)
            {
                Assert.That(book.Songs.Length, Is.GreaterThanOrEqualTo(5), book.Id);
                Assert.That(book.IntroFor(book.Songs[0]), Does.Contain(book.Songs[0].Title).And.Not.Contain("{title}"));
            }
            Assert.That(LoreBible.Current.ParseProblems.Where(p => p.StartsWith("songs/")), Is.Empty, "the bible leaves songs/ alone");
        }

        [Test]
        public void ABrokenSongBookIsAProblemNotACrash()
        {
            const string bad = """
                {"id":"albion","realm":"Albion","intro":"no title here","outro":"x","greetings":["hi"],"tempo":1,
                 "songs":[{"id":"Bad Id","title":"T","era":"nowhere","provenance":"myth","source":"","verses":["a"]}]}
                """;
            var (_, problems) = RealmSongs.Parse([("songs/albion.json", bad), ("songs/x.json", "{ not json"), ("bosses/y.json", "{}")],
                new HashSet<string> { "alb-the-old-kingdoms" });
            string all = string.Join("\n", problems);
            foreach (string expected in new[] { "unknown field \"tempo\"", "{title}", "lower-case kebab", "era \"nowhere\"", "provenance",
                         "the source", "at least 4 verses", "at least 3 songs", "not valid JSON" })
                Assert.That(all, Does.Contain(expected));
        }

        [Test]
        public void ThePerformersNamesBelongToNobodyElse()
        {
            string root = RepoRoot();
            string server = Path.Combine(root, "source", "server", "GameServer");
            string[] texts =
            [
                File.ReadAllText(Path.Combine(server, "bots", "autonomous", "EraBotNames.cs")),
                File.ReadAllText(Path.Combine(server, "bots", "autonomous", "EraBotNameWords.cs")),
                File.ReadAllText(Path.Combine(server, "mode165", "Hire165.cs")),
                .. Directory.GetFiles(Path.Combine(server, "bots", "autonomous", "data", "lore"), "*.json", SearchOption.AllDirectories)
                    .Select(File.ReadAllText),
            ];
            foreach (string name in RealmMinstrels.Names.Values.SelectMany(n => n))
                Assert.That(texts.Any(text => System.Text.RegularExpressions.Regex.IsMatch(text, $@"\b{name}\b")), Is.False, name);
        }

        #endregion
    }
}
