using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DOL.GS;

/// <summary>One song of a realm's performers: original verse retelling one of the realm's legends (#1098).</summary>
/// <param name="Era">The history era (data/lore/history/&lt;realm&gt;.json) whose legend it retells.</param>
/// <param name="Verses">Sung one at a time; " / " parts a verse's lines.</param>
public sealed record RealmSong(string Id, string Title, string Era, string[] Verses);

/// <summary>A realm's song book (data/lore/songs/&lt;realm&gt;.json): how a performance opens and closes, what the performer
/// says to a player who speaks to it, and the songs.</summary>
public sealed record RealmSongBook(string Id, eRealm Realm, string Intro, string Outro, string[] Greetings, RealmSong[] Songs)
{
    /// <summary>The intro with the song's title in it.</summary>
    public string IntroFor(RealmSong song) => Intro.Replace("{title}", song?.Title ?? string.Empty, StringComparison.Ordinal);
}

/// <summary>
/// The realm performers' songs (#1098, owner decision 12A): original verse retelling each realm's existing legends from
/// the lore bible, no new heroes, legends told as legends. The files are lore: <c>tools/lore/lint_lore.py</c> and
/// <c>fourth_wall.py</c> check every visible field (strict game terms included), <c>name_counts.py</c> counts their names
/// under the cap of 12, and <c>schema_mirror.py</c> mirrors <see cref="Parse"/>'s checks. They are embedded with the rest
/// of data/lore; <see cref="LoreBible.Parse"/> leaves the songs/ folder to this class.
/// </summary>
public static class RealmSongs
{
    public const string Folder = "songs/";
    public const int MaxLine = 200, MaxTitle = 60, MinVerses = 4, MinSongs = 3;
    public static readonly string[] Keys = ["id", "realm", "intro", "outro", "greetings", "songs"];
    public static readonly string[] SongKeys = ["id", "title", "era", "provenance", "source", "verses"];
    private static readonly Regex IdPattern = new("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.Compiled);

    private static readonly Lazy<(RealmSongBook[] Books, string[] Problems)> Loaded = new(() =>
    {
        try
        {
            var parsed = Parse(LoreBible.EmbeddedFiles());
            return (parsed.Books, parsed.Problems.ToArray());
        }
        catch (Exception exception)
        {
            return ([], [$"songs: could not be read ({exception.Message})"]);
        }
    });

    /// <summary>The song books built into the server.</summary>
    public static IReadOnlyList<RealmSongBook> Books => Loaded.Value.Books;

    /// <summary>What was wrong with the built-in books (empty when they are sound).</summary>
    public static IReadOnlyList<string> Problems => Loaded.Value.Problems;

    /// <summary>A realm's song book, or null.</summary>
    public static RealmSongBook For(eRealm realm) => Books.FirstOrDefault(book => book.Realm == realm);

    /// <summary>
    /// Reads the song books among lore files ("songs/albion.json", JSON); other folders are skipped. A broken file is a
    /// problem, not a crash. <paramref name="eras"/>, when given, are the history era ids a song may name.
    /// </summary>
    public static (RealmSongBook[] Books, List<string> Problems) Parse(IEnumerable<(string Path, string Json)> files,
        ISet<string> eras = null)
    {
        var problems = new List<string>();
        var books = new List<RealmSongBook>();
        foreach ((string path, string json) in files ?? [])
        {
            string file = (path ?? string.Empty).Replace('\\', '/');
            if (!file.StartsWith(Folder, StringComparison.Ordinal))
                continue;
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                RealmSongBook book = ParseBook(document.RootElement, file, eras, problems);
                if (book != null)
                    books.Add(book);
            }
            catch (JsonException exception)
            {
                problems.Add($"{file}: not valid JSON ({exception.Message})");
            }
        }
        foreach (var realm in books.GroupBy(book => book.Realm).Where(group => group.Count() > 1))
            problems.Add($"songs: {realm.Key} has {realm.Count()} song books");
        return (books.ToArray(), problems);
    }

    private static RealmSongBook ParseBook(JsonElement root, string file, ISet<string> eras, List<string> problems)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            problems.Add($"{file}: not a JSON object");
            return null;
        }
        Unknown(root, Keys, file, problems);
        string id = Text(root, "id"), realmName = Text(root, "realm");
        eRealm realm = realmName switch
        {
            "Albion" => eRealm.Albion,
            "Midgard" => eRealm.Midgard,
            "Hibernia" => eRealm.Hibernia,
            _ => eRealm.None,
        };
        if (realm == eRealm.None)
            problems.Add($"{file}: realm must be Albion, Midgard or Hibernia");
        if (id != realmName.ToLowerInvariant() || file != $"{Folder}{id}.json")
            problems.Add($"{file}: the id is the realm in lower case, and the file is named songs/<id>.json");
        string intro = Text(root, "intro"), outro = Text(root, "outro");
        Line(intro, "intro", file, problems);
        Line(outro, "outro", file, problems);
        if (!intro.Contains("{title}", StringComparison.Ordinal))
            problems.Add($"{file}: the intro names the song with {{title}}");
        string[] greetings = Texts(root, "greetings", file, problems);
        if (greetings.Length == 0)
            problems.Add($"{file}: at least one greeting");
        foreach (string greeting in greetings)
            Line(greeting, "greeting", file, problems);

        var songs = new List<RealmSong>();
        if (!root.TryGetProperty("songs", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            problems.Add($"{file}: \"songs\" must be a list");
        else
            foreach (JsonElement entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    problems.Add($"{file}: a song must be an object");
                    continue;
                }
                string songId = Text(entry, "id");
                string where = $"{file} song \"{songId}\"";
                Unknown(entry, SongKeys, where, problems);
                if (!IdPattern.IsMatch(songId))
                    problems.Add($"{where}: the id must be lower-case kebab");
                string title = Text(entry, "title"), era = Text(entry, "era");
                if (title.Trim().Length == 0 || title.Length > MaxTitle || title.Contains('[') || title.Contains('{'))
                    problems.Add($"{where}: a title of 1-{MaxTitle} characters, said as written");
                if (era.Trim().Length == 0 || eras != null && !eras.Contains(era))
                    problems.Add($"{where}: era \"{era}\" is in no history file");
                if (Text(entry, "provenance") != "original")
                    problems.Add($"{where}: every verse is our own writing: provenance \"original\"");
                if (Text(entry, "source").Trim().Length == 0)
                    problems.Add($"{where}: the source names the legend it retells");
                string[] verses = Texts(entry, "verses", where, problems);
                if (verses.Length < MinVerses)
                    problems.Add($"{where}: at least {MinVerses} verses");
                foreach (string verse in verses)
                    Line(verse, "verse", where, problems);
                songs.Add(new RealmSong(songId, title, era, verses));
            }
        if (songs.Count < MinSongs)
            problems.Add($"{file}: at least {MinSongs} songs");
        foreach (var twice in songs.GroupBy(song => song.Id).Where(group => group.Count() > 1))
            problems.Add($"{file}: song id \"{twice.Key}\" is there twice");
        return new RealmSongBook(id, realm, intro, outro, greetings, songs.ToArray());
    }

    private static void Line(string text, string what, string where, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(text))
            problems.Add($"{where}: an empty {what}");
        else if (text.Length > MaxLine)
            problems.Add($"{where}: {what} is {text.Length} characters (max {MaxLine}): {text}");
        else if (text.Contains('[') || what != "intro" && text.Contains('{'))
            problems.Add($"{where}: {what} lines are said as written: {text}");
    }

    private static string Text(JsonElement element, string key) =>
        element.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static string[] Texts(JsonElement element, string key, string where, List<string> problems)
    {
        if (!element.TryGetProperty(key, out JsonElement value))
            return [];
        if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
        {
            problems.Add($"{where}: \"{key}\" must be a list of strings");
            return [];
        }
        return value.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();
    }

    private static void Unknown(JsonElement element, string[] known, string where, List<string> problems)
    {
        foreach (JsonProperty property in element.EnumerateObject())
            if (!known.Contains(property.Name))
                problems.Add($"{where}: unknown field \"{property.Name}\"");
    }
}
