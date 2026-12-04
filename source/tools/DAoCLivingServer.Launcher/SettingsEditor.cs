namespace DAoCLivingServer.Launcher;

/// <summary>
/// The Settings tab's state without the controls (#1084): the saved values, the player's edits, which settings are changed
/// (from the saved value: the unsaved count; from the default: the gold dot and the section count), which are shown (a
/// setting hangs under its parent switch and is hidden while that is off), search, and restoring a section's defaults.
/// The Bot Goals table keeps its own state (bot-goals.json); the tab tells this class whether it is edited.
/// </summary>
internal sealed class SettingsEditor
{
    private readonly IReadOnlyList<SettingInfo> _items;

    public SettingsEditor(IReadOnlyList<SettingInfo>? items = null) => _items = items ?? LauncherSettingsCatalog.Items;

    public SettingsDraft Saved { get; private set; } = SettingsDraft.Defaults;
    public SettingsDraft Draft { get; private set; } = SettingsDraft.Defaults;
    /// <summary>The Bot Goals table differs from bot-goals.json.</summary>
    public bool GoalsDirty { get; set; }
    /// <summary>The Bot Goals table differs from the default percentages.</summary>
    public bool GoalsChangedFromDefault { get; set; }

    public IReadOnlyList<SettingInfo> Items => _items;

    /// <summary>Loaded (or just saved): the edits start from these values.</summary>
    public void Reset(SettingsDraft saved)
    {
        // #1096: the locked core features are always on, whatever the world held (the server moves it back on once too).
        Saved = LauncherSettingsCatalog.LockOn(saved);
        Draft = Saved;
    }

    /// <summary>Part of the edits was saved: the saved values move, the edits stay.</summary>
    public void MarkSaved(SettingsDraft saved) => Saved = LauncherSettingsCatalog.LockOn(saved);

    /// <summary>Replaces the edited values (UNDO EDITS uses <see cref="Reset"/>; ALL OFF uses this).</summary>
    public void Replace(SettingsDraft draft) => Draft = LauncherSettingsCatalog.LockOn(draft);

    public string Value(SettingInfo item) => item.Get!(Draft);

    public void Edit(SettingInfo item, string value)
    {
        if (!item.HasValue) throw new InvalidOperationException(item.Id + " has no value.");
        if (item.Locked) return; // #1096: always on
        if (LauncherSettingsCatalog.NoOff.TryGetValue(item.Key, out string? off) &&
            string.Equals(value, off, StringComparison.OrdinalIgnoreCase)) return; // #1096: no Off
        if (item.Get!(Draft) != value) Draft = item.Set!(Draft, value);
    }

    public void Edit(string id, string value) => Edit(Find(id), value);

    public SettingInfo Find(string id) => _items.Single(item => item.Id == id);

    /// <summary>Edited and not saved yet.</summary>
    public bool IsDirty(SettingInfo item) =>
        item.Kind == SettingKind.Goals ? GoalsDirty : item.HasValue && item.Get!(Draft) != item.Get!(Saved);

    /// <summary>Not at its default (the gold dot).</summary>
    public bool IsChangedFromDefault(SettingInfo item) =>
        item.Kind == SettingKind.Goals ? GoalsChangedFromDefault : item.HasValue && item.Get!(Draft) != item.Get!(SettingsDraft.Defaults);

    /// <summary>Shown: not locked or hidden (#1096), and no parent, or every parent up the chain is on.</summary>
    public bool IsVisible(SettingInfo item)
    {
        if (!item.Shown) return false;
        for (string? parent = item.Parent; parent != null;)
        {
            SettingInfo owner = Find(parent);
            if (owner.Get!(Draft) != "True") return false;
            parent = owner.Parent;
        }
        return true;
    }

    /// <summary>Whether ALL OFF would change anything (the locked features stay on through it).</summary>
    public bool AllOffChangesSomething => LauncherSettingsCatalog.LockOn(Draft with { Social = Draft.Social.AllOff() }) != Draft;

    /// <summary>"n unsaved changes".</summary>
    public int DirtyCount => _items.Count(IsDirty);

    /// <summary>Anything to save: an edit (also one without a row of its own, such as raid learning under ALL OFF).</summary>
    public bool HasUnsavedChanges => Draft != Saved || GoalsDirty;

    /// <summary>The count beside a section's name: its settings that are not at their defaults.</summary>
    public int SectionChangedCount(string section) => _items.Count(item => item.Section == section && item.Shown && IsChangedFromDefault(item));

    /// <summary>
    /// The rows of a section, in catalog order: its essential settings, then the rest ("More settings"), hidden children left out.
    /// </summary>
    public (IReadOnlyList<SettingInfo> Essential, IReadOnlyList<SettingInfo> More) SectionRows(string section)
    {
        var shown = _items.Where(item => item.Section == section && IsVisible(item)).ToList();
        return (shown.Where(item => item.Essential).ToList(), shown.Where(item => !item.Essential).ToList());
    }

    /// <summary>The "More settings (n)" count: the section's other shown settings.</summary>
    public int MoreCount(string section) => SectionRows(section).More.Count;

    /// <summary>Every shown setting whose label, summary or explanation contains the words typed (case ignored).</summary>
    public IReadOnlyList<SettingInfo> Search(string query)
    {
        string q = query.Trim();
        if (q.Length == 0) return [];
        return _items.Where(item => IsVisible(item) &&
                                    $"{item.Label} {item.Summary} {item.Details}".Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>
    /// "Restore this section's defaults": every setting of the section back to its default, hidden children included. Returns
    /// whether the section holds the Bot Goals table (the tab then restores the table's defaults too).
    /// </summary>
    public bool RestoreSectionDefaults(string section)
    {
        foreach (SettingInfo item in _items.Where(item => item.Section == section && item.HasValue && item.Shown))
            Edit(item, item.Get!(SettingsDraft.Defaults));
        return _items.Any(item => item.Section == section && item.Kind == SettingKind.Goals);
    }
}
