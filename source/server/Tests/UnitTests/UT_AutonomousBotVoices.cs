using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Debates = DOL.GS.AutonomousBotDebates;
using VC = DOL.GS.AutonomousBotVoiceCorpus;

namespace DOL.GS.Tests
{
    [TestFixture]
    public class UT_AutonomousBotVoices
    {
        // Slots the server fills (AutonomousBotVoices.SlotsFor and SharedSlots).
        private static readonly string[] KnownSlots =
            ["me", "class", "level", "realm", "zone", "monster", "item", "count", "q", "keep", "frontier", "enemy", "enemy_mod", "enemy_realm", "capital", "dungeon", "camp", "monsters", "destination",
             // The talking update: the xp bubbles, what a recruiting group needs, and the names in a piece of news.
             "bubbles", "need", "relic", "raid", "boss", "winner", "loser"];

        // Slots that need bot memory of the player; general callers never fill them, so those lines are skipped
        // unless the Living Server memory or rez code passes them in.
        private static readonly string[] MemorySlots = ["player", "place", "player_class"];

        // Slots only the Living Server event that says the line fills (grats, firsts, alarms, nemesis).
        private static readonly string[] EventSlots = ["target", "what", "size", "classes", "killer", "killer_class",
            // #604: the check spot an RvR fight call names (RvrFightCalls.Slots)
            "spot",
            // Beggars (AutonomousBeggars): a gift or sale, the beggar's purse, and the merchant by its corner
            "coin", "hoard", "npc",
            // Deeds, storylines and gold spammers (AutonomousPlayerDeeds, AutonomousBotStorylines, AutonomousGoldSpammers)
            "nickname", "name_a", "name_b", "site",
            // Bonds (AutonomousBotBonds): the other gamebot and its class
            "other", "other_class",
            // Crafter gamebots (Crafting 2.0 WP4, BotCrafterVoice): the real piece it holds, its quality and price; a title and its skill
            "stock", "quality", "price", "title", "skill",
            // Crafter commerce and the price-war storyline (Crafting 2.0 WP8): the crafter's craft, when a piece is ready, how it is paid
            "recipe", "when", "terms",
            // The full bot trade (WP8, BotTrades): a gamebot's want-to-buy in /trade names the most it would pay
            "budget"];

        private static readonly string[] OutOfEra =
            ["world of warcraft", "discord", "twitch", "youtube", "lmao", "covid", "smh", "tbh", "ngl", "yeet"];

        private static VC _corpus;

        private static VC Corpus => _corpus ??= Load();

        private static VC Load()
        {
            var assembly = typeof(VC).Assembly;
            string Read(string suffix)
            {
                string name = assembly.GetManifestResourceNames().Single(n => n.EndsWith(suffix, StringComparison.Ordinal));
                using Stream stream = assembly.GetManifestResourceStream(name);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            return VC.Parse(Read("chat.corpus.json"), Read("chat.voices.json"));
        }

        private static Dictionary<string, string> FullSlots(string q = "") => new(StringComparer.Ordinal)
        {
            ["me"] = "Aldwin", ["class"] = "armsman", ["level"] = "20", ["realm"] = "Albion", ["zone"] = "Black Mountains South",
            ["monster"] = "bwca", ["item"] = "Bloodied Sword", ["count"] = "3", ["q"] = q, ["keep"] = "Caer Benowyc",
            ["frontier"] = "Pennine Mountains", ["enemy"] = "mids", ["enemy_mod"] = "mid", ["enemy_realm"] = "Midgard", ["capital"] = "Camelot", ["dungeon"] = "Tomb of Mithra",
            ["camp"] = "Tomb of Mithra",
        };

        private static VC.Speaker Speaker(eRealm realm = eRealm.Albion, int level = 20, BotPersonalityType type = BotPersonalityType.Leveler,
            string className = "Armsman", long id = 101, params string[] flags) =>
            new(id, "Aldwin", realm, className, level, type, new HashSet<string>(flags, StringComparer.Ordinal));

        private static IEnumerable<string> AllTexts() =>
            Corpus.Lines.Select(line => line.Text).Concat(Corpus.Scenes.SelectMany(scene => scene.Beats.SelectMany(beat => beat.Variants)));

        #region Corpus

        [Test]
        public void Corpus_LoadsFromTheEmbeddedResources()
        {
            Assert.That(Corpus.Lines.Length, Is.GreaterThanOrEqualTo(800));
            Assert.That(Corpus.Scenes.Length, Is.GreaterThanOrEqualTo(250));
            Assert.That(Corpus.Voices.Length, Is.GreaterThanOrEqualTo(5));
            Assert.That(Corpus.Lines.Select(line => line.Id).Distinct().Count(), Is.EqualTo(Corpus.Lines.Length), "Line ids are unique.");
            Assert.That(Corpus.Scenes.Select(scene => scene.Id).Distinct().Count(), Is.EqualTo(Corpus.Scenes.Length), "Scene ids are unique.");
        }

        [Test]
        public void Scenes_ARoleThatTellsTheFrontierIsCastOutForRvr()
        {
            // RC10 on the owner's PC: "first night in the frontier", "made it to Castle Excalibur", "first realm points" from a 40
            // grinding in Avalon. The newcomer's role (task=rvr) goes only to a bot out for rvr.
            VC.Scene scene = Corpus.Scenes.Single(s => s.Id == "rvr_newbie_frontier");
            Assert.That(scene.Roles["A"].Task, Is.EqualTo("rvr"));
            var types = new[] { BotPersonalityType.NoLifer, BotPersonalityType.Socialite, BotPersonalityType.Daredevil, BotPersonalityType.Leveler,
                BotPersonalityType.Explorer, BotPersonalityType.Crafter };
            var grinding = Enumerable.Range(1, 12).Select(i => new Debates.Candidate(i, types[i % types.Length], "Cleric", 45)).ToArray();
            for (int seed = 0; seed < 20; seed++)
                Assert.That(Debates.Cast(scene, grinding, new Random(seed)), Is.Null, "no bot out for rvr to play the newcomer");
            var withOne = grinding.Append(new Debates.Candidate(99, BotPersonalityType.Leveler, "Necromancer", 44, RvrTask: true)).ToArray();
            for (int seed = 0; seed < 20; seed++)
                Assert.That(Debates.Cast(scene, withOne, new Random(seed))["A"], Is.EqualTo(99));
        }

        [Test]
        public void Gossip_NeverAsksWhetherTheOnlinePlayerIsOn()
        {
            // RC10 on the owner's PC: "anyone know if Manawatch is on today? want to group again" in /faction while the player was
            // on. Gossip only runs while the player is online (AutonomousLivingServer.TryGossip).
            VC.Line[] gossip = Corpus.Lines.Where(line => line.Kind == "gossip").ToArray();
            Assert.That(gossip, Is.Not.Empty);
            Assert.That(gossip.Where(line => Regex.IsMatch(line.Text, @"\b(is|are) (on|online|around)\b|know if \{player\}")).Select(line => line.Text),
                Is.Empty);
        }

        [Test]
        public void Tells_AboutLevelling_OnlyGoToPlayersUnderTheCap()
        {
            // In-game check 2026-10-27: a level 50 got "how close are you to your next level?" by tell.
            VC.Line[] levelling = Corpus.Lines.Where(line => line.Kind == "tell" &&
                System.Text.RegularExpressions.Regex.IsMatch(line.Text, @"\b(level|leveling|levelling|dinged|ding)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) &&
                line.Topic is "hello_friend" or "guildmate").ToArray();
            Assert.That(levelling, Is.Not.Empty);
            foreach (VC.Line line in levelling)
                Assert.That(line.Needs, Does.Contain("player_leveling"), line.Text);
        }

        [Test]
        public void Runtime_LoadsTheSameCorpus()
        {
            Assert.That(AutonomousBotVoices.Corpus, Is.Not.Null, "The server finds the embedded corpus.");
            // Living Server 1.2: the server adds the lore bible's lore and rumour lines (LoreChat.CorpusLines) to the built corpus.
            int lore = LoreChat.CorpusLines(LoreBible.Current).Count(line => Corpus.LineById(line.Id) == null);
            Assert.That(AutonomousBotVoices.Corpus.Lines.Length, Is.EqualTo(Corpus.Lines.Length + lore));
            Assert.That(AutonomousBotVoices.Corpus.Lines.Take(Corpus.Lines.Length).Select(line => line.Id), Is.EqualTo(Corpus.Lines.Select(line => line.Id)));
        }

        [Test]
        public void Slots_AreOnlyOnesTheServerFillsOrMemorySlots()
        {
            var allowed = KnownSlots.Concat(MemorySlots).Concat(EventSlots).ToHashSet();
            var used = AllTexts().SelectMany(text => Regex.Matches(text, @"\{(\w+)\}").Select(match => match.Groups[1].Value)).ToHashSet();
            Assert.That(used.Except(allowed), Is.Empty, "Every slot is filled by the server or skipped as a memory slot.");
            Assert.That(AllTexts().Where(text => text.Contains('{') != text.Contains('}')), Is.Empty, "No broken braces.");
        }

        [Test]
        public void Tags_UseRealClassesAndPersonalityTypes()
        {
            var classes = Enum.GetNames<eCharacterClass>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var types = Enum.GetNames<BotPersonalityType>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Multiple(() =>
            {
                foreach (VC.Line line in Corpus.Lines)
                {
                    Assert.That(line.Classes.Where(c => !classes.Contains(c)), Is.Empty, line.Id);
                    Assert.That(line.Who.Where(t => !types.Contains(t)), Is.Empty, line.Id);
                    Assert.That(line.Realm, Is.AnyOf("*", "alb", "mid", "hib"), line.Id);
                    Assert.That(line.LevelLow, Is.InRange(1, line.LevelHigh), line.Id);
                }
                foreach (VC.Scene scene in Corpus.Scenes)
                foreach (VC.RoleSpec spec in scene.Roles.Values)
                {
                    Assert.That(spec.Classes.Where(c => !classes.Contains(c)), Is.Empty, scene.Id);
                    Assert.That(spec.Types.Where(t => !types.Contains(t)), Is.Empty, scene.Id);
                }
            });
        }

        [Test]
        public void Lines_AreShortAndInEra()
        {
            Assert.Multiple(() =>
            {
                foreach (string text in AllTexts())
                {
                    Assert.That(text.Length, Is.InRange(1, VC.MaxLength), text);
                    foreach (string word in OutOfEra)
                        Assert.That(Regex.IsMatch(text.ToLowerInvariant(), $@"(?<![a-z]){Regex.Escape(word)}(?![a-z])"), Is.False, text);
                }
            });
        }

        [Test]
        public void Scenes_HaveTwoSpeakersAndSomethingToSay()
        {
            Assert.Multiple(() =>
            {
                foreach (VC.Scene scene in Corpus.Scenes)
                {
                    Assert.That(scene.SpeakingRoles.Length, Is.GreaterThanOrEqualTo(2), scene.Id);
                    Assert.That(scene.Beats.Where(beat => !beat.IsPause && beat.Variants.Length == 0), Is.Empty, scene.Id);
                    Assert.That(scene.Realm, Is.AnyOf("*", "alb", "mid", "hib"), scene.Id);
                }
            });
        }

        [Test]
        public void EveryScene_IsPlayable_WhenTheSpeakersCarryAnItemAndHaveATarget()
        {
            // Scenes use no memory slots, so with every server slot filled each required beat can be said.
            Dictionary<string, string> slots = FullSlots();
            // A storyline episode also gets its two protagonists' names and, for an ending, the player who took a side.
            var story = new Dictionary<string, string>(slots) { ["name_a"] = "Aelwyn", ["name_b"] = "Brannoc", ["player"] = "Kaelith" };
            // Crafting 2.0 WP8: the price-war arc also gets its pair's real craft and the first one's title (CraftingDrama.AddSlots).
            story["recipe"] = "armorcraft";
            story["title"] = "Master Armorer";
            // A tale gets its storyteller's name ({name_b}) and the asker's (AutonomousTales).
            // A live scene also gets its news's relic (AutonomousBotDebates.LiveSlots; 1.2).
            var live = new Dictionary<string, string>(slots) { ["relic"] = "the Scabbard of Excalibur" };
            Assert.That(Corpus.Scenes.Where(scene => !Debates.Playable(scene, _ => AutonomousBotStorylines.IsStory(scene) || AutonomousTales.IsTaleScene(scene) ? story
                    : Debates.IsLive(scene) ? live : slots))
                .Select(scene => scene.Id), Is.Empty);
        }

        #endregion

        #region Voices

        [Test]
        public void VoiceFor_FollowsTheShares_AndIsFixedById()
        {
            const int bots = 100_000;
            double total = Corpus.Voices.Sum(voice => voice.Share);
            var counts = new Dictionary<string, int>();
            for (long id = 1; id <= bots; id++)
            {
                string name = Corpus.VoiceFor(id).Name;
                counts[name] = counts.GetValueOrDefault(name) + 1;
            }
            foreach (VC.Voice voice in Corpus.Voices)
                Assert.That(counts.GetValueOrDefault(voice.Name) / (double)bots, Is.EqualTo(voice.Share / total).Within(0.01), voice.Name);
            Assert.That(Corpus.VoiceFor(4242).Name, Is.EqualTo(Corpus.VoiceFor(4242).Name));
        }

        [Test]
        public void Style_Proper_ExpandsCapitalizesAndEndsWithAPeriod()
        {
            VC.Voice proper = Corpus.Voices.Single(voice => voice.Name == "proper");
            Assert.That(VC.Style("i cant go, im afk", proper, new Random(1)), Is.EqualTo("I can't go, I'm afk."));
            Assert.That(VC.Style("anyone for tomb?", proper, new Random(1)), Is.EqualTo("Anyone for tomb?"));
            // Beta 1.1.2: a short ack stays as players typed it, even from a tidy writer; a short line takes no full stop.
            Assert.That(VC.Style("nice :)", proper, new Random(1)), Is.EqualTo("nice :)"));
            Assert.That(VC.Style("np, have fun", proper, new Random(1)), Is.EqualTo("np, have fun"), "a line that starts with a chat word stays as typed");
        }

        [Test]
        public void Style_Terse_AbbreviatesAndDropsPunctuation()
        {
            VC.Voice terse = Corpus.Voices.Single(voice => voice.Name == "terse");
            Assert.That(VC.Style("thanks, see you tonight.", terse, new Random(1)), Is.EqualTo("ty see u tonite"));
        }

        [Test]
        public void Style_NoVoiceUsesLaterSlang_AndNothingGrowsPastTheLimit()
        {
            Assert.That(Corpus.Voices.SelectMany(voice => voice.Abbreviate.Select(pair => pair.To)), Does.Not.Contain("rn"));
            var random = new Random(7);
            string longLine = string.Join(' ', Enumerable.Repeat("something", 20));
            foreach (VC.Voice voice in Corpus.Voices)
            for (int draw = 0; draw < 50; draw++)
                Assert.That(VC.Style(longLine, voice, random).Length, Is.LessThanOrEqualTo(VC.MaxLength), voice.Name);
            Assert.That(VC.Style(null, Corpus.Voices[0], random), Is.Null);
        }

        [Test]
        public void SwapTypo_SlipsOneLetterInOneLongWord()
        {
            // Beta 1.1.2: mostly a dropped letter, sometimes a swap, never the first letter, only in words of five or more.
            var random = new Random(3);
            int dropped = 0;
            for (int draw = 0; draw < 100; draw++)
            {
                string typo = VC.SwapTypo("need a healer here", random);
                string[] before = "need a healer here".Split(' ');
                string[] after = typo.Split(' ');
                Assert.That(after.Length, Is.EqualTo(before.Length));
                int[] changed = Enumerable.Range(0, before.Length).Where(i => before[i] != after[i]).ToArray();
                Assert.That(changed.Length, Is.LessThanOrEqualTo(1), typo);
                foreach (int index in changed)
                {
                    Assert.That(before[index].Length, Is.GreaterThanOrEqualTo(5));
                    Assert.That(after[index][0], Is.EqualTo(before[index][0]), "the first letter stays");
                    if (after[index].Length == before[index].Length - 1)
                        dropped++;
                    else
                        Assert.That(after[index].OrderBy(c => c), Is.EqualTo(before[index].OrderBy(c => c)), "Same letters, swapped.");
                }
            }
            Assert.That(dropped, Is.GreaterThan(50));
            Assert.That(VC.SwapTypo("ok hi", random), Is.EqualTo("ok hi"), "No word long enough: unchanged.");
        }

        #endregion

        #region Slots

        [Test]
        public void TryFill_NeverSendsAHalfFilledLine()
        {
            Assert.That(VC.TryFill("anyone seen {player}?", FullSlots(), out string filled), Is.False);
            Assert.That(filled, Is.Null);
            var noItem = FullSlots();
            noItem["item"] = string.Empty;
            Assert.That(VC.TryFill("pc on {item}?", noItem, out _), Is.False, "An empty value isn't a value (except the opener).");
            Assert.That(VC.TryFill("pc on {item}?", null, out _), Is.False);
        }

        // Playtest 2026-11-04: "first to 50 as a elementalist".
        [TestCase("elementalist", "as an elementalist i get no respect")]
        [TestCase("Armsman", "as an Armsman i get no respect")]
        [TestCase("cleric", "as a cleric i get no respect")]
        [TestCase("unique", "as a unique i get no respect")]
        public void TryFill_UsesAnBeforeAVowel(string value, string expected)
        {
            var slots = new Dictionary<string, string> { ["class"] = value };
            Assert.That(VC.TryFill("as a {class} i get no respect", slots, out string filled), Is.True);
            Assert.That(filled, Is.EqualTo(expected));
        }

        [Test]
        public void TryFill_EmptyOpenerIsTrimmed()
        {
            Assert.That(VC.TryFill("{q} anyone up for {dungeon}?", FullSlots(), out string bare), Is.True);
            Assert.That(bare, Is.EqualTo("anyone up for Tomb of Mithra?"));
            Assert.That(VC.TryFill("{q} anyone up for {dungeon}?", FullSlots("ok so"), out string opened), Is.True);
            Assert.That(opened, Is.EqualTo("ok so anyone up for Tomb of Mithra?"));
            Assert.That(VC.TryFill("{q}, where is {keep}", FullSlots(), out string comma), Is.True);
            Assert.That(comma, Is.EqualTo("where is Caer Benowyc"));
        }

        #endregion

        #region Choosing

        [Test]
        public void TryPick_RespectsRealmLevelNeedsClassAndIntent()
        {
            var random = new Random(11);
            var byId = Corpus.Lines.ToDictionary(line => line.Id);
            VC.Speaker speaker = Speaker(eRealm.Midgard, 12, BotPersonalityType.Explorer, "Healer", 55, "solo");
            Assert.Multiple(() =>
            {
                for (int draw = 0; draw < 400; draw++)
                {
                    Assert.That(Corpus.TryPick("ambient", speaker, FullSlots(), null, DateTime.UtcNow, random, out string text, out string id), Is.True);
                    VC.Line line = byId[id];
                    Assert.That(line.Realm, Is.AnyOf("*", "mid"), id);
                    Assert.That(12, Is.InRange(line.LevelLow, line.LevelHigh), id);
                    // Only "solo" may be required; "!flag" needs are met by a speaker without that flag (0.36-se.4).
                    Assert.That(line.Needs.Where(need => !need.StartsWith('!')).All(need => need == "solo"), Is.True, id);
                    Assert.That(VC.NeedsMet(line.Needs, speaker.Flags), Is.True, id);
                    Assert.That(VC.ClassFits(line.Classes, "Healer"), Is.True, id);
                    Assert.That(text, Does.Not.Contain("{").And.Not.Contain("}"), id);
                    Assert.That(text.Length, Is.InRange(1, VC.MaxLength), id);
                }
                for (int draw = 0; draw < 50; draw++)
                {
                    if (Corpus.TryPick("reply", speaker, FullSlots(), null, DateTime.UtcNow, random, out _, out string id, "grouping"))
                        Assert.That(byId[id].Intent, Is.EqualTo("grouping"), id);
                }
            });
        }

        [Test]
        public void TryPick_LinesWrittenForOtherTypesAreNeverChosen()
        {
            var random = new Random(5);
            var byId = Corpus.Lines.ToDictionary(line => line.Id);
            foreach (BotPersonalityType type in Enum.GetValues<BotPersonalityType>())
            {
                VC.Speaker speaker = Speaker(eRealm.Hibernia, 30, type, "Druid", 77, "in_group", "in_town", "at_camp");
                for (int draw = 0; draw < 200; draw++)
                {
                    if (!Corpus.TryPick("ambient", speaker, FullSlots(), null, DateTime.UtcNow, random, out _, out string id))
                        continue;
                    string[] who = byId[id].Who;
                    Assert.That(who.Length == 0 || VC.TypeFits(who, type), Is.True, $"{type} said {id} written for {string.Join(",", who)}");
                }
            }
            VC.Line tagged = Corpus.Lines.First(line => line.Who.Length > 0);
            BotPersonalityType own = Enum.Parse<BotPersonalityType>(tagged.Who[0], true);
            BotPersonalityType other = Enum.GetValues<BotPersonalityType>().First(t => !VC.TypeFits(tagged.Who, t));
            Assert.That(VC.WeightFor(tagged, Speaker(type: own)), Is.EqualTo(Math.Max(0.01, tagged.Weight) * 3));
            Assert.That(VC.WeightFor(tagged, Speaker(type: other)), Is.Zero);
        }

        [Test]
        public void TryPick_DoesNotRepeatInARealmWithinSixHours()
        {
            var random = new Random(9);
            var recent = new VC.RecentLines();
            DateTime now = new(2026, 10, 12, 20, 0, 0, DateTimeKind.Utc);
            VC.Speaker speaker = Speaker(eRealm.Albion, 25, BotPersonalityType.Leveler, "Armsman", 9, "just_leveled");
            var seen = new List<string>();
            while (seen.Count < 100 && Corpus.TryPick("ding", speaker, FullSlots(), recent, now, random, out _, out string id))
                seen.Add(id);
            Assert.That(seen, Is.Not.Empty);
            Assert.That(seen.Distinct().Count(), Is.EqualTo(seen.Count), "Each ding line once, then nothing.");
            Assert.That(Corpus.TryPick("ding", speaker, FullSlots(), recent, now.AddHours(1), random, out _, out _), Is.False);
            Assert.That(Corpus.TryPick("ding", Speaker(eRealm.Midgard, 25, BotPersonalityType.Leveler, "Warrior", 9, "just_leveled"),
                FullSlots(), recent, now.AddHours(1), random, out _, out _), Is.True, "Another realm has its own window.");
            Assert.That(Corpus.TryPick("ding", speaker, FullSlots(), recent, now.Add(VC.RecentLines.Window).AddMinutes(1), random, out _, out _),
                Is.True, "Lines come back after the window.");
        }

        [Test]
        public void RecentLines_HoldsEveryLineForTheWholeWindow()
        {
            // Audit 2026-10-16: the old 400-entry list let a busy realm repeat lines after an hour or two.
            var recent = new VC.RecentLines();
            DateTime now = new(2026, 10, 16, 20, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 1500; i++)
                recent.Use(eRealm.Hibernia, "line" + i, now.AddSeconds(i));
            Assert.That(recent.WasUsed(eRealm.Hibernia, "line0", now.AddHours(5)), Is.True, "the first of 1,500 lines is still held");
            // The window is three days since 0.36-se.4 (six hours before).
            Assert.That(recent.WasUsed(eRealm.Hibernia, "line0", now.Add(VC.RecentLines.Window).AddHours(-1)), Is.True);
            Assert.That(recent.WasUsed(eRealm.Hibernia, "line0", now.Add(VC.RecentLines.Window).AddSeconds(1)), Is.False);
            Assert.That(recent.WasUsed(eRealm.Albion, "line0", now), Is.False, "realms are separate");
            for (int i = 0; i < VC.RecentLines.Capacity + 10; i++)
                recent.Use(eRealm.Midgard, "m" + i, now);
            Assert.That(recent.Count(eRealm.Midgard), Is.LessThanOrEqualTo(VC.RecentLines.Capacity));
        }

        [Test]
        public void TryPick_FiltersByTopicWhenAsked()
        {
            var random = new Random(5);
            VC.Speaker speaker = Speaker(eRealm.Albion, 50, BotPersonalityType.Leveler, "Armsman", 9);
            var slots = FullSlots();
            slots["target"] = "Brannoc";
            for (int i = 0; i < 20; i++)
            {
                Assert.That(Corpus.TryPick("grats", speaker, slots, null, DateTime.UtcNow, random, out _, out string id, topic: "fifty"), Is.True);
                Assert.That(Corpus.Lines.Single(line => line.Id == id).Topic, Is.EqualTo("fifty"));
            }
        }

        [Test]
        public void LivingServerKinds_HaveLinesForEverySpeaker()
        {
            var random = new Random(3);
            var slots = FullSlots();
            foreach (string slot in EventSlots.Concat(MemorySlots))
                slots[slot] = "x";
            foreach (BotPersonalityType type in Enum.GetValues<BotPersonalityType>())
            foreach ((string kind, string topic, string[] flags) in new[]
            {
                ("grats", null, new string[0]), ("grats", "fifty", new string[0]), ("rez_ask", null, new[] { "just_died" }),
                ("rez_ask", "player", new[] { "just_died", "player_nearby" }), ("rez_thanks", null, new string[0]),
                ("rez_offer", null, new string[0]), ("corpse", null, new[] { "just_died" }), ("sickness", null, new string[0]),
                ("first", null, new string[0]), ("alarm", null, new[] { "in_rvr" }), ("nemesis", null, new string[0]),
                ("revenge", null, new string[0]), ("session", "logon", new string[0]), ("session", "logoff", new string[0]),
                ("session", "brb", new string[0]), ("session", "back", new string[0]), ("linkdead", "gone", new string[0]),
                ("linkdead", "back", new string[0]), ("greet", null, new[] { "knows_player", "player_nearby" }),
            })
            {
                VC.Speaker speaker = Speaker(eRealm.Midgard, 30, type, "Healer", 77, flags);
                Assert.That(Corpus.TryPick(kind, speaker, slots, null, DateTime.UtcNow, random, out _, out _, topic: topic), Is.True,
                    $"{type} has a {kind}/{topic} line");
            }
        }

        [Test]
        public void TryPick_SkipsLinesThatNeedMemoryOfThePlayer()
        {
            var random = new Random(13);
            var byId = Corpus.Lines.ToDictionary(line => line.Id);
            VC.Speaker speaker = Speaker(eRealm.Albion, 30, BotPersonalityType.Socialite, "Cleric", 21, "in_group", "knows_player", "in_town");
            foreach (string kind in Corpus.Lines.Select(line => line.Kind).Distinct())
            for (int draw = 0; draw < 60; draw++)
            {
                if (Corpus.TryPick(kind, speaker, FullSlots(), null, DateTime.UtcNow, random, out _, out string id))
                    Assert.That(MemorySlots.Any(slot => byId[id].Text.Contains("{" + slot + "}")), Is.False, id);
            }
        }

        #endregion

        #region Debates

        private static VC.Scene TestScene(string id = "s", string realm = "*", int low = 10, int high = 20, bool healerRole = true)
        {
            var roles = new Dictionary<string, VC.RoleSpec>(StringComparer.Ordinal)
            {
                ["talker"] = new(["Socialite"], []),
                ["other"] = new([], []),
            };
            if (healerRole)
                roles["healer"] = new([], ["Healer"]);
            var beats = new List<VC.Beat>
            {
                new("talker", ["pc on {item}?"], false, 0),
                new("~", [], false, 4),
                new("other", ["no idea"], false, 0),
            };
            if (healerRole)
                beats.Add(new VC.Beat("healer", ["i can heal"], true, 0));
            return new VC.Scene(id, "test", realm, low, high, roles, beats.ToArray());
        }

        [Test]
        public void Cast_KeepsClassRoles_RelaxesTypeWishes_AndNeedsTwoSpeakers()
        {
            var random = new Random(1);
            VC.Scene scene = TestScene();
            var warrior = new Debates.Candidate(1, BotPersonalityType.Leveler, "Warrior", 15);
            var healer = new Debates.Candidate(2, BotPersonalityType.Leveler, "Healer", 15);
            var berserker = new Debates.Candidate(3, BotPersonalityType.Daredevil, "Berserker", 16);
            Dictionary<string, long> cast = Debates.Cast(scene, [warrior, healer, berserker], random);
            Assert.That(cast, Is.Not.Null);
            Assert.That(cast["healer"], Is.EqualTo(2), "The class-bound role gets the healer.");
            Assert.That(cast.Values.Distinct().Count(), Is.EqualTo(3), "Nobody plays two roles.");
            Assert.That(Debates.Cast(scene, [warrior, berserker], random), Is.Null, "No healer, no scene.");
            Assert.That(Debates.Cast(TestScene(healerRole: false), [warrior], random), Is.Null, "One bot can't debate itself.");
            var tooHigh = new Debates.Candidate(4, BotPersonalityType.Socialite, "Warrior", 40);
            Assert.That(Debates.Cast(TestScene(healerRole: false), [warrior, tooHigh], random), Is.Null, "Levels must fit within five.");
            var socialite = new Debates.Candidate(5, BotPersonalityType.Socialite, "Warrior", 20);
            for (int draw = 0; draw < 20; draw++)
                Assert.That(Debates.Cast(TestScene(healerRole: false), [warrior, socialite], random)["talker"], Is.EqualTo(5),
                    "The type wish is preferred when someone fits it.");
        }

        [Test]
        public void DecideBeat_WaitsForABusySpeakerAndEndsOnlyWhenSpeakersAreGone()
        {
            // In-game check 2026-10-17: camp_etiquette ended after 24 s because two of three levelling bots
            // were mid-fight when a line came due. A fight is now waited out.
            Assert.Multiple(() =>
            {
                Assert.That(Debates.DecideBeat(Debates.SpeakerState.Free, 0, false, 1), Is.EqualTo(Debates.BeatDecision.Speak));
                Assert.That(Debates.DecideBeat(Debates.SpeakerState.Busy, 0, false, 1), Is.EqualTo(Debates.BeatDecision.Wait),
                    "A busy speaker is waited for, even when it is the only other one around.");
                Assert.That(Debates.DecideBeat(Debates.SpeakerState.Busy, Debates.MaxBusyWaitMs - 1, true, 3), Is.EqualTo(Debates.BeatDecision.Wait),
                    "The original speaker keeps the line while the wait lasts.");
                Assert.That(Debates.DecideBeat(Debates.SpeakerState.Busy, Debates.MaxBusyWaitMs, true, 3), Is.EqualTo(Debates.BeatDecision.Speak),
                    "After the wait a stand-in takes the line.");
                Assert.That(Debates.DecideBeat(Debates.SpeakerState.Busy, Debates.MaxBusyWaitMs, false, 2), Is.EqualTo(Debates.BeatDecision.Skip),
                    "Still busy, no stand-in, two around: skip the line, keep the thread.");
                Assert.That(Debates.DecideBeat(Debates.SpeakerState.Gone, 0, false, 2), Is.EqualTo(Debates.BeatDecision.Skip));
                Assert.That(Debates.DecideBeat(Debates.SpeakerState.Gone, 0, false, 1), Is.EqualTo(Debates.BeatDecision.End),
                    "Only when fewer than two are left does the thread end.");
            });

            // A short fight: the speaker is busy for three retries, then free again. The line is said, not dropped.
            Debates.SpeakerState[] fight = [Debates.SpeakerState.Busy, Debates.SpeakerState.Busy, Debates.SpeakerState.Busy, Debates.SpeakerState.Free];
            Debates.BeatDecision last = Debates.BeatDecision.Wait;
            for (int retry = 0; retry < fight.Length && last == Debates.BeatDecision.Wait; retry++)
                last = Debates.DecideBeat(fight[retry], retry * (long)Debates.BusyRetryMs, false, 2);
            Assert.That(last, Is.EqualTo(Debates.BeatDecision.Speak));
        }

        [Test]
        public void Cast_PrefersBotsOnATownBreak()
        {
            VC.Scene scene = TestScene(healerRole: false);
            var grinding = Enumerable.Range(1, 8).Select(id => new Debates.Candidate(id, BotPersonalityType.Leveler, "Warrior", 15)).ToList();
            var inTown = new Debates.Candidate(100, BotPersonalityType.Leveler, "Warrior", 15, InTown: true);
            for (int seed = 0; seed < 20; seed++)
                Assert.That(Debates.Cast(scene, [.. grinding, inTown], new Random(seed)).Values, Does.Contain(100L), $"seed {seed}");
        }

        [Test]
        public void ChooseScene_NoRepeatUntilEveryFittingSceneIsHeard()
        {
            var random = new Random(2);
            VC.Scene[] scenes = [TestScene("a"), TestScene("b"), TestScene("c"), TestScene("alb-only", "alb")];
            int[] online = [14, 18, 30];
            VC.Scene next = Debates.ChooseScene(scenes, eRealm.Midgard, new HashSet<string> { "a", "b" }, online, random, out bool reset);
            Assert.That(next.Id, Is.EqualTo("c"));
            Assert.That(reset, Is.False);
            next = Debates.ChooseScene(scenes, eRealm.Midgard, new HashSet<string> { "a", "b", "c" }, online, random, out reset);
            Assert.That(next.Id, Is.AnyOf("a", "b", "c"), "Another realm's scene is never chosen.");
            Assert.That(reset, Is.True, "Everything heard: a fresh round.");
            Assert.That(Debates.ChooseScene(scenes, eRealm.Midgard, new HashSet<string>(), [14, 40], random, out _), Is.Null,
                "Needs two bots in the scene's level band.");
        }

        [Test]
        public void Playable_OnlyWhenEveryRequiredBeatCanBeSaid()
        {
            VC.Scene scene = TestScene();
            var noItem = FullSlots();
            noItem.Remove("item");
            Assert.That(Debates.Playable(scene, _ => FullSlots()), Is.True);
            Assert.That(Debates.Playable(scene, role => role == "talker" ? noItem : FullSlots()), Is.False, "The opener can't name an item.");
            Assert.That(Debates.Playable(scene, role => role == "talker" ? FullSlots() : noItem), Is.True, "Others don't need one.");
            var beat = new VC.Beat("x", ["pc on {item}?", "anyone know prices"], false, 0);
            Assert.That(Debates.FilledVariants(beat, noItem), Is.EqualTo(new[] { "anyone know prices" }));
        }

        [Test]
        public void Pacing_TypingDelaysAndGapsStayInBounds()
        {
            Assert.That(Debates.BeatDelayMs(string.Empty), Is.EqualTo(3_000));
            Assert.That(Debates.BeatDelayMs(null), Is.EqualTo(3_000));
            Assert.That(Debates.BeatDelayMs(new string('x', 1_000)), Is.EqualTo(10_000));
            Assert.That(Debates.BeatDelayMs("on my way"), Is.InRange(3_000, 10_000));
            var random = new Random(4);
            for (int draw = 0; draw < 1_000; draw++)
                Assert.That(Debates.NextGapMs(random), Is.InRange(Debates.MinimumGapMs, Debates.MaximumGapMs));
        }

        #endregion
    }
}
