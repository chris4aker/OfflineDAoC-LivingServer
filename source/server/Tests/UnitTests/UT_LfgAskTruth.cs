using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DOL.GS;
using NUnit.Framework;
using R = DOL.GS.AutonomousPartyReplacement;
using VC = DOL.GS.AutonomousBotVoiceCorpus;

namespace DOL.UnitTests
{
    /// <summary>
    /// #853 (rc.3 PC log, build 1226c04e6f56): a recruiting party's /lfg ask is said only with a listener and for a seat that
    /// is still open, and every claim in it is true. One test per false case the log showed. Automated only; nothing here
    /// is a played check.
    /// </summary>
    [TestFixture]
    public class UT_LfgAskTruth
    {
        private const long Minute = 60_000;
        private static VC _corpus;

        private static VC Corpus()
        {
            if (_corpus != null)
                return _corpus;
            var assembly = typeof(VC).Assembly;
            string Read(string suffix)
            {
                string name = assembly.GetManifestResourceNames().Single(n => n.EndsWith(suffix, StringComparison.Ordinal));
                using Stream stream = assembly.GetManifestResourceStream(name)!;
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            return _corpus = VC.Parse(Read("chat.corpus.json"), Read("chat.voices.json"));
        }

        /// <summary>Every /lfg ask line any personality could say with these flags (both ask topics).</summary>
        private static List<VC.Line> AskLines(IEnumerable<string> flags)
        {
            var set = new HashSet<string>(flags, StringComparer.Ordinal);
            var lead = new HashSet<string>(set, StringComparer.Ordinal) { "lead_call" };
            var lines = new List<VC.Line>();
            foreach (BotPersonalityType type in Enum.GetValues<BotPersonalityType>())
            {
                var speaker = new VC.Speaker(1, "Ychana", eRealm.Albion, "Paladin", 30, type, set);
                var leader = speaker with { Flags = lead };
                lines.AddRange(Corpus().Candidates("lfg", speaker, topic: "lfm"));
                lines.AddRange(Corpus().Candidates("lfg", leader, topic: "lead_lf_more"));
            }
            return lines;
        }

        private static IEnumerable<string> With(List<string> flags, params string[] more) => flags.Concat(more);

        // A first ask for a free seat: 5 of 8, out 27 minutes, on the way, never asked before.
        private static List<string> FirstOpenSeatAsk() =>
            R.AskFlags(openSeat: true, members: 5, maxMembers: 8, sessionAgeMs: 27 * Minute, grinding: false,
                BotPveGroupRole.Attacker, lastAskRole: null, sinceLastAskMs: -1);

        [Test]
        public void NoAskWithoutAListenerButTheSearchGoesOn()
        {
            Assert.Multiple(() =>
            {
                Assert.That(R.AskWanted(heard: false, 0, 2), Is.False, "nobody of the realm online: not queued");
                Assert.That(R.AskWanted(heard: true, 0, 2), Is.True);
                Assert.That(R.AskWanted(heard: true, 2, 2), Is.False, "at the channel's ceiling it waits, as before");
                Assert.That(R.AskStillDue(true, false, 6, 8, heard: false), Is.False, "the listener logged out before it was due");
                var search = new R.Search(BotPveGroupRole.Healer, 0, false) { OpenSeat = true };
                Assert.That(R.Next(search, Minute, viable: true), Is.EqualTo(R.Step.TryNow), "the search itself still runs");
            });
        }

        [Test]
        public void NoAskForASeatAlreadyFilled()
        {
            Assert.Multiple(() =>
            {
                Assert.That(R.AskStillDue(sameSearch: true, ending: false, 7, 8, heard: true), Is.True);
                Assert.That(R.AskStillDue(sameSearch: false, ending: false, 7, 8, heard: true), Is.False,
                    "a recruit came between the queue and the line: the search is over");
                Assert.That(R.AskStillDue(sameSearch: true, ending: false, 8, 8, heard: true), Is.False, "the party is full");
                Assert.That(R.AskStillDue(sameSearch: true, ending: true, 6, 8, heard: true), Is.False, "the party is ending");
            });
            // The wiring: the recruit is looked for before the ask, and the ask only while the same search is open.
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null);
            string source = File.ReadAllText(Path.Combine(dir, "source", "server", "GameServer", "bots", "autonomous",
                "AutonomousBotGroupCoordinator.Replacement.cs"));
            int find = source.IndexOf("GameBot recruit = FindRecruit(session, members, leader, search.Role);", StringComparison.Ordinal);
            int ask = source.IndexOf("search.Asked = AskForReplacement(session, leader, search);", StringComparison.Ordinal);
            Assert.That(find, Is.GreaterThan(0));
            Assert.That(ask, Is.GreaterThan(find), "the ask comes after this try's recruit");
            Assert.That(source, Does.Contain("() => AskDue(session, search, speaker)"), "re-checked when it is due");
        }

        [Test]
        public void JustLostOursOnlyWhenAMemberLeft()
        {
            List<string> open = FirstOpenSeatAsk();
            List<string> replacing = R.AskFlags(false, 5, 8, 27 * Minute, false, BotPveGroupRole.Attacker, null, -1);
            Assert.Multiple(() =>
            {
                Assert.That(open, Does.Not.Contain("replacing"));
                Assert.That(replacing, Does.Contain("replacing"));
                Assert.That(AskLines(open).Where(l => l.Text.Contains("lost ours")), Is.Empty, "rc.3: 6 such lines on open-seat searches");
                Assert.That(AskLines(replacing).Any(l => l.Text.Contains("lost ours")), Is.True, "the line is kept, not trimmed");
            });
        }

        [Test]
        public void AllNightOnlyAfterALongSessionAndNotByDay()
        {
            List<string> early = FirstOpenSeatAsk();
            List<string> late = R.AskFlags(true, 5, 8, R.LongSessionMs, false, BotPveGroupRole.Attacker, null, -1);
            Assert.Multiple(() =>
            {
                Assert.That(early, Does.Not.Contain("long_session"), "27 minutes into a fresh world (rc.3, 19:28)");
                Assert.That(late, Does.Contain("long_session"));
                Assert.That(AskLines(With(early, "night")).Where(l => l.Text.Contains("all night")), Is.Empty);
                Assert.That(AskLines(With(late, "day")).Where(l => l.Text.Contains("all night")), Is.Empty, "not by day");
                Assert.That(AskLines(With(late, "night")).Any(l => l.Text.Contains("all night")), Is.True, "kept for when it is true");
                Assert.That(AskLines(early).Where(l => l.Text.Contains("long session")), Is.Empty, "#853 review: the NoLifer line too");
                Assert.That(AskLines(late).Any(l => l.Text.Contains("long session")), Is.True);
            });
        }

        private static readonly string[] OneSeatClaims = ["rest of the grp is set", "only missing", "to finish the group", "one spot open"];

        [Test]
        public void ALastSeatClaimOnlyWithOneSeatFree()
        {
            List<string> three = FirstOpenSeatAsk();
            List<string> one = R.AskFlags(true, 7, 8, 27 * Minute, false, BotPveGroupRole.Attacker, null, -1);
            Assert.Multiple(() =>
            {
                Assert.That(three, Does.Not.Contain("last_seat"));
                Assert.That(one, Does.Contain("last_seat"));
                Assert.That(AskLines(three).Where(l => OneSeatClaims.Any(c => l.Text.Contains(c))), Is.Empty, "three seats free");
                Assert.That(AskLines(one).Any(l => OneSeatClaims.Any(c => l.Text.Contains(c))), Is.True);
            });
        }

        [Test]
        public void StillOnlyAfterAnEarlierAskForTheSameNeed()
        {
            List<string> first = FirstOpenSeatAsk();
            List<string> again = R.AskFlags(true, 5, 8, Minute * 40, false, BotPveGroupRole.Attacker, BotPveGroupRole.Attacker, 12 * Minute);
            List<string> other = R.AskFlags(true, 5, 8, Minute * 40, false, BotPveGroupRole.Attacker, BotPveGroupRole.Healer, 12 * Minute);
            List<string> stale = R.AskFlags(true, 5, 8, Minute * 90, false, BotPveGroupRole.Attacker, BotPveGroupRole.Attacker, R.AskedBeforeMs);
            Assert.Multiple(() =>
            {
                Assert.That(first, Does.Not.Contain("asked_before"));
                Assert.That(other, Does.Not.Contain("asked_before"), "an ask for a healer is not the same need");
                Assert.That(stale, Does.Not.Contain("asked_before"));
                Assert.That(again, Does.Contain("asked_before"));
                Assert.That(AskLines(first).Where(l => l.Text.Contains("still")), Is.Empty);
                Assert.That(AskLines(again).Any(l => l.Text.Contains("still")), Is.True);
            });
            // #853 review: a search that filled its seat clears the memory, so the next search's ask can't say "still lf".
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null);
            string source = File.ReadAllText(Path.Combine(dir, "source", "server", "GameServer", "bots", "autonomous",
                "AutonomousBotGroupCoordinator.Replacement.cs"));
            int take = source.IndexOf("private static void TakeRecruit(", StringComparison.Ordinal);
            int found = source.IndexOf("LogRecruit(\"recruited\"", take, StringComparison.Ordinal);
            int clear = source.IndexOf("session.LastAskRole = null;", take, StringComparison.Ordinal);
            Assert.That(take, Is.GreaterThan(0));
            Assert.That(clear, Is.GreaterThan(take).And.LessThan(found), "cleared when the recruit is taken");
        }

        [Test]
        public void WeAreAtOnlyAtTheCamp()
        {
            List<string> traveling = FirstOpenSeatAsk();
            List<string> grinding = R.AskFlags(true, 5, 8, 27 * Minute, true, BotPveGroupRole.Attacker, null, -1);
            Assert.Multiple(() =>
            {
                Assert.That(traveling, Does.Not.Contain("at_camp"));
                Assert.That(R.AskWithoutFlags(traveling), Does.Contain("at_camp"), "the bot's own camp flag is taken off");
                Assert.That(grinding, Does.Contain("at_camp"));
                Assert.That(R.AskWithoutFlags(grinding), Does.Not.Contain("at_camp"));
                Assert.That(AskLines(traveling).Where(l => l.Text.Contains("we are at") || l.Text.StartsWith("at {camp} now")), Is.Empty);
            });
        }

        [Test]
        public void ThePlaceIsTheCampNeverTheTownAndDownInNamesADungeon()
        {
            Dictionary<string, string> none = R.AskPlaceSlots(null, false, "Ardagh");
            Dictionary<string, string> field = R.AskPlaceSlots("lupine snarler", false, "Lough Gur");
            Dictionary<string, string> deep = R.AskPlaceSlots("trained guagaran", true, "Spraggon Den");
            Assert.Multiple(() =>
            {
                Assert.That(none["camp"], Is.Null, "no camp: no town as the camp (rc.3: \"lfm Ardagh\")");
                Assert.That(none["dungeon"], Is.Null);
                Assert.That(field["camp"], Is.EqualTo("lupine snarler"));
                Assert.That(field["dungeon"], Is.Null, "no random dungeon (\"lfm {dungeon} run\")");
                Assert.That(deep["dungeon"], Is.EqualTo("Spraggon Den"));
                Assert.That(R.FallbackAsk(false), Does.Not.Contain("{camp}"));
                Assert.That(R.FallbackAsk(true), Does.Contain("{camp}"));
                Assert.That(Corpus().Lines.Where(l => l.Text.Contains("down in {camp}")), Is.Empty, "rc.3: \"down in trained guagaran\"");
                Assert.That(Corpus().Lines.Any(l => l.Topic == "lfm" && l.Text.Contains("down in {dungeon}")), Is.True);
            });

            // With no camp, no picked ask names a camp or a dungeon at all.
            var flags = new HashSet<string>(FirstOpenSeatAsk().Append("in_dungeon").Append("outdoors"), StringComparer.Ordinal);
            var speaker = new VC.Speaker(2, "Svabag", eRealm.Hibernia, "Warden", 23, BotPersonalityType.Leveler, flags);
            var slots = new Dictionary<string, string>(none) { ["need"] = "dps", ["zone"] = "Lough Gur" };
            var random = new Random(853);
            for (int i = 0; i < 200; i++)
            {
                if (!Corpus().TryPick(new VC.Request("lfg", speaker, slots, null, DateTime.UtcNow, random) { Topic = "lfm" }, out VC.Picked picked))
                    continue;
                Assert.That(picked.Line.Text, Does.Not.Contain("{camp}").And.Not.Contain("{dungeon}"), picked.Text);
            }
        }

        [Test]
        public void TheUnclaimedAssaultNoticeIsNotRepeatedEveryFewMinutes()
        {
            long now = 10 * 60 * Minute;
            Assert.Multiple(() =>
            {
                Assert.That(AutonomousRvrEventLayer.BattlegroundSiegeAnnounced(true, true, false, 0, now), Is.True, "the first one");
                Assert.That(AutonomousRvrEventLayer.BattlegroundSiegeAnnounced(true, true, false, now - 6 * Minute, now), Is.False,
                    "rc.3: every 5-8 minutes all night, no capture");
                Assert.That(AutonomousRvrEventLayer.BattlegroundSiegeAnnounced(true, true, false,
                    now - AutonomousRvrEventLayer.UnclaimedAssaultRepeatMilliseconds, now), Is.True);
                Assert.That(AutonomousRvrEventLayer.BattlegroundSiegeAnnounced(true, true, true, now - 6 * Minute, now), Is.True,
                    "a player in the assault always hears it");
                Assert.That(AutonomousRvrEventLayer.BattlegroundSiegeAnnounced(true, false, false, now - 6 * Minute, now), Is.True,
                    "a siege of a held keep is unchanged");
                Assert.That(AutonomousRvrEventLayer.BattlegroundSiegeAnnounced(false, true, true, 0, now), Is.False, "not a new siege");
            });
        }
    }
}
