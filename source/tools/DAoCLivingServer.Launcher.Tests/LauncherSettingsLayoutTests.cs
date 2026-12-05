using System.Data.SQLite;
using System.Reflection;
using NUnit.Framework;
using DAoCLivingServer.Configuration;
using DAoCLivingServer.Launcher;

/// <summary>
/// #1113 and #1116 (seen in rc.6): Settings > Population > Bot goals was a blank area and its 855 px table didn't fit the page;
/// the XP-by-level rows ran off the page; number boxes and drop-down lists weren't in the launcher's colours; the Realm Records
/// paging buttons and About's Close showed no label and About opened with its text selected; a save that wrote one part and
/// failed on another said NOT SAVED. These tests lay the real launcher out (as LauncherWindowSizeTests does) at its minimum,
/// normal, screen-capped (LauncherSizes) and maximized 1080p sizes, open the Settings sections through the control's own API, and check the layout.
/// </summary>
[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public sealed class LauncherSettingsLayoutTests
{
    private static readonly Assembly Launcher = Assembly.Load("DAoCLivingServer");
    private static readonly BindingFlags HiddenInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestCaseSource(typeof(LauncherSizes), nameof(LauncherSizes.Small))]
    [TestCase(1920, 1040)]
    public void BotGoalsTableIsShownWithItsRowsInsideTheSettingsPage(int width, int height)
    {
        WithSettings(width, height, (root, settings) =>
        {
            settings.ShowSection("pop");
            LayoutAll(root);
            string size = $"{width}x{height}";
            Assert.That(settings.IsShown("bot_goals"), Is.True, $"the Bot goals row is in Population at {size}");
            TableLayoutPanel table = settings.Goals.Table;
            settings.Page.ScrollControlIntoView(table);
            LayoutAll(root);
            Assert.That(table.Visible, Is.True, $"the goals table is shown at {size}");
            Assert.That(table.RowCount, Is.EqualTo(4), "a header row and the three level brackets");
            var boxes = table.Controls.OfType<NumericUpDown>().ToList();
            Assert.That(boxes, Has.Count.EqualTo(12), "four goals for each of the three brackets");
            Assert.That(table.Controls.OfType<Label>().Select(label => label.Text),
                Is.SupersetOf(new[] { "Level bracket", "Battlegrounds %", "Row total", "Levels 1–19", "Levels 20–49", "Level 50" }));
            Assert.That(settings.Goals.Height, Is.GreaterThanOrEqualTo(table.Bottom), $"the goals control holds its table at {size}");

            // Every heading, label and box lies wholly inside the table, the goals control and its row, and the row inside the
            // page's width: nothing is cut off and the page needs no sideways scrolling.
            Control row = settings.RowControl("bot_goals");
            foreach (Control cell in table.Controls)
            {
                Assert.That(cell.Width, Is.GreaterThan(0), $"{Describe(cell)} has a width at {size}");
                AssertInside(cell, row, size, vertical: true);
                AssertInside(cell, settings.Page, size, vertical: false);
            }
            foreach (NumericUpDown box in boxes)
                Assert.That(box.Visible, Is.True, $"{box.AccessibleName} is shown at {size}");
            AssertRowsFitThePage(settings, size);
            Assert.That(settings.Page.HorizontalScroll.Visible, Is.False, $"the page has no sideways scrollbar at {size}");
        });
    }

    [TestCaseSource(typeof(LauncherSizes), nameof(LauncherSizes.Small))]
    [TestCase(1920, 1040)]
    public void NoSettingsRowIsWiderThanThePage(int width, int height)
    {
        WithSettings(width, height, (root, settings) =>
        {
            string size = $"{width}x{height}";
            // The XP-by-level editors at their widest: Custom shows the mode, the ranges box and the hint.
            settings.Edit("xp_rate_by_level", "1-19:3;20-34:5;35-50:9");
            settings.Edit("bot_xp_rate_by_level", "1-19:2;20-50:4");
            foreach (SettingSection section in LauncherSettingsCatalog.Sections)
            {
                settings.ShowSection(section.Id);
                settings.ShowMore(true);
                LayoutAll(root);
                Assert.That(settings.ShownRows, Is.Not.Empty, $"{section.Name} shows its settings");
                AssertRowsFitThePage(settings, $"{section.Name} at {size}");
                foreach (SettingInfo item in LauncherSettingsCatalog.Items.Where(item => item.Section == section.Id && settings.IsShown(item.Id)))
                    AssertInside(settings.EditorOf(item.Id), settings.Page, $"{item.Id} at {size}", vertical: false);
                Assert.That(settings.Page.HorizontalScroll.Visible, Is.False, $"{section.Name} has no sideways scrollbar at {size}");
                settings.ShowMore(false);
            }

            // Pace and progress: the XP editors are wholly inside their rows and the page, beside the label or under it.
            settings.ShowSection("pace");
            settings.ShowMore(true);
            LayoutAll(root);
            foreach (string id in new[] { "xp_rate_by_level", "bot_xp_rate_by_level" })
            {
                Control editor = settings.EditorOf(id);
                Assert.That(editor.Visible, Is.True, $"{id} is shown at {size}");
                AssertInside(editor, settings.RowControl(id), $"{id} at {size}", vertical: true);
                foreach (Control part in editor.Controls.Cast<Control>().Where(part => part.Visible))
                    AssertInside(part, settings.Page, $"{id} at {size}", vertical: false);
            }
        });
    }

    /// <summary>The row puts the XP editor under its label when the page is narrow, and beside it when there is room.</summary>
    [Test]
    public void XpEditorGoesUnderItsLabelOnlyWhenShortOfRoom()
    {
        bool narrow = false, wide = false;
        WithSettings(LauncherSizes.Minimum.Width, LauncherSizes.Minimum.Height, (root, settings) =>
        {
            settings.Edit("xp_rate_by_level", "1-19:3;20-34:5;35-50:9");
            settings.ShowSection("pace");
            settings.ShowMore(true);
            LayoutAll(root);
            narrow = settings.IsStacked("xp_rate_by_level");
            Assert.That(settings.IsStacked("xp_rate"), Is.False, "a drop-down list still fits beside its label");
        });
        WithSettings(1920, 1040, (root, settings) =>
        {
            settings.Edit("xp_rate_by_level", "1-19:3;20-34:5;35-50:9");
            settings.ShowSection("pace");
            settings.ShowMore(true);
            LayoutAll(root);
            wide = settings.IsStacked("xp_rate_by_level");
        });
        Assert.That((narrow, wide), Is.EqualTo((true, false)), "under the label at the minimum width (960), beside it at 1920x1040");
    }

    [Test]
    public void NumberBoxesAndDropDownListsUseTheLauncherColours()
    {
        WithSettings(LauncherSizes.Default.Width, LauncherSizes.Default.Height, (_, settings) =>
        {
            var number = (NumericUpDown)settings.EditorOf("mana_regen_amount_modifier");
            TextBoxBase inner = number.Controls.OfType<TextBoxBase>().Single();
            Assert.That((inner.BackColor, inner.ForeColor), Is.EqualTo((DaocTheme.Input, DaocTheme.Text)), "the value is light on the dark box");
            var combo = (ComboBox)settings.EditorOf("xp_rate");
            Assert.That((combo.FlatStyle, combo.DrawMode), Is.EqualTo((FlatStyle.Flat, DrawMode.OwnerDrawFixed)), "drawn dark, not the white system list");
            Assert.That((combo.BackColor, combo.ForeColor), Is.EqualTo((DaocTheme.Input, DaocTheme.Text)));
            var goals = (NumericUpDown[,])typeof(BotGoalsSettingsControl).GetField("_values", HiddenInstance)!.GetValue(settings.Goals)!;
            Assert.That(goals[1, 0].Controls.OfType<TextBoxBase>().Single().ForeColor, Is.EqualTo(DaocTheme.Text));
        });
    }

    [Test]
    public void RealmRecordsAndAboutButtonsAreLabelledRuneButtonsAndAboutOpensWithNothingSelected()
    {
        using (var records = new RealmEventRecordsControl(Path.Combine(Path.GetTempPath(), "no-records-" + Guid.NewGuid().ToString("N"))))
        {
            foreach (string field in new[] { "_previous", "_next", "_refresh", "_deleteAll" })
            {
                var button = (Button)typeof(RealmEventRecordsControl).GetField(field, HiddenInstance)!.GetValue(records)!;
                Assert.That(button, Is.InstanceOf<RuneButton>(), field + " is drawn in the launcher's theme");
                Assert.That(button.Text, Is.Not.Empty, field);
            }
        }

        using var about = new AboutForm
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-20_000, -20_000), ShowInTaskbar = false,
        };
        Assert.That(about.CloseButton, Is.InstanceOf<RuneButton>());
        Assert.That(about.CloseButton.Text, Is.EqualTo("CLOSE"));
        about.Show();
        // A text box selects all of its text the first time it takes the focus; About's must not.
        about.Credits.Focus();
        Assert.That(about.Credits.SelectionLength, Is.EqualTo(0), "no text selected");
        Assert.That(about.Credits.Text, Is.Not.Empty);
        about.Close();
    }

    // ---- The save status (#1116) -------------------------------------------------------------------------------------

    [Test]
    public void SaveStatusNamesThePartThatFailedAfterOthersSaved()
    {
        string folder = Path.Combine(Path.GetTempPath(), "settings-1116-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string database = Path.Combine(folder, "opendaoc.sqlite3.db");
            string goalsPath = Path.Combine(folder, BotGoalSettings.FileName);
            Exec(database, """
                CREATE TABLE ServerProperty (Category TEXT NOT NULL, `Key` TEXT NOT NULL PRIMARY KEY, Description TEXT NOT NULL,
                    DefaultValue TEXT NOT NULL, Value TEXT NOT NULL, LastTimeRowUpdated TEXT, ServerProperty_ID TEXT NOT NULL UNIQUE);
                INSERT INTO ServerProperty VALUES ('rates', 'xp_rate', 'flat', '1', '1', '', '');
                INSERT INTO ServerProperty VALUES ('rates', 'bot_xp_rate', 'bots', '1', '1', '', 'id-bot-xp');
                INSERT INTO ServerProperty VALUES ('autonomous', 'rvr_battleground_announcements', 'rvr', 'True', 'True', '', 'id-rvr');
                INSERT INTO ServerProperty VALUES ('autonomous', 'pve_realm_event_announcements', 'pve', 'True', 'True', '', 'id-pve');
                CREATE TABLE Account (Name TEXT PRIMARY KEY, PrivLevel INTEGER);
                INSERT INTO Account VALUES ('offline', 1);
                """);
            using var panel = new SettingsControl(database, () => true, goalsPath, () => "offline");
            panel.Edit("item_drop_rate", "0.5");
            var goals = (NumericUpDown[,])typeof(BotGoalsSettingsControl).GetField("_values", HiddenInstance)!.GetValue(panel.Goals)!;
            goals[2, 0].Value = 10;
            goals[2, 2].Value = 50;
            // The goals file can't be written: a folder stands where it goes.
            Directory.CreateDirectory(goalsPath);
            Assert.That(panel.CanSave, Is.True, panel.StatusText);
            panel.SaveSettings();

            Assert.That(panel.StatusText, Does.StartWith(
                "PARTLY SAVED: Living Server settings and loot rates saved, but bot goals NOT SAVED: "),
                panel.StatusText);
            Assert.That(panel.StatusText, Does.Not.Contain("Not saved: "), "the reason once, not the goals' own status again");
            Assert.That(Value(database, "item_drop_rate"), Is.EqualTo("0.5"), "the parts named as saved were written");
            Assert.That(panel.HasUnsavedChanges, Is.True, "the bot goals are still to save");

            // With the folder gone the next save writes the goals and says SAVED.
            Directory.Delete(goalsPath);
            panel.SaveSettings();
            Assert.That(panel.StatusText, Does.StartWith("SAVED"), panel.StatusText);
            Assert.That(BotGoalSettings.Load(goalsPath).Level50, Is.EqualTo(new BotGoalWeights(10, 40, 50)));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Test]
    public void SaveStatusIsBuiltFromTheSaveResult()
    {
        string again = "Fix that and click SAVE SETTINGS again.";
        var database = SettingsSaveResult.Success(new[] { SettingsSaveResult.LivingServerPart, LauncherOptions.XpRatesPart });
        Assert.That(SettingsControl.SaveStatus(database), Is.EqualTo("SAVED. These settings will be used on the next server startup."));
        Assert.That(SettingsControl.SaveStatus(database.WithGoals(true, null)), Does.StartWith("SAVED."));

        Assert.That(SettingsControl.SaveStatus(SettingsSaveResult.Failure("", "Stop the server first.")), Is.EqualTo("NOT SAVED: Stop the server first."));
        Assert.That(SettingsControl.SaveStatus(SettingsSaveResult.Failure("server", "Stop the server first.")), Is.EqualTo("NOT SAVED: Stop the server first."));
        Assert.That(SettingsControl.SaveStatus(SettingsSaveResult.Failure(LauncherOptions.XpRatesPart, "database is locked")),
            Is.EqualTo("NOT SAVED: XP rates: database is locked."));

        Assert.That(SettingsControl.SaveStatus(database.WithGoals(false, "access denied.")),
            Is.EqualTo("PARTLY SAVED: Living Server settings and XP rates saved, but bot goals NOT SAVED: access denied. " + again));
        Assert.That(SettingsControl.SaveStatus(SettingsSaveResult.Success(new[] { SettingsSaveResult.LivingServerPart }).WithGoals(false, "locked")),
            Is.EqualTo("PARTLY SAVED: Living Server settings saved, but bot goals NOT SAVED: locked. " + again));
        Assert.That(SettingsControl.SaveStatus(SettingsSaveResult.Success(Array.Empty<string>()).WithGoals(false, "locked")),
            Is.EqualTo("NOT SAVED: bot goals: locked. " + again), "nothing else was saved, so nothing is partly saved");
    }

    [Test]
    public void SaveStatusNeverHasAnEmptyReason()
    {
        string status = SettingsControl.SaveStatus(SettingsSaveResult.Success(Array.Empty<string>()).WithGoals(false, ""));
        Assert.That(status, Does.Not.Contain(": ."));
        Assert.That(status, Does.StartWith("NOT SAVED: bot goals: no reason was given."));
        Assert.That(SettingsControl.SaveStatus(SettingsSaveResult.Failure("", " ")), Is.EqualTo("NOT SAVED: no reason was given."));
        Assert.That(SettingsControl.SaveStatus(SettingsSaveResult.Success(new[] { "XP rates" }).WithGoals(false, null)),
            Does.Contain("NOT SAVED: no reason was given."));
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------------

    private static void Exec(string database, string sql)
    {
        using var c = new SQLiteConnection($"Data Source={database};Pooling=False");
        c.Open();
        using var command = c.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string? Value(string database, string key)
    {
        using var c = new SQLiteConnection($"Data Source={database};Pooling=False");
        c.Open();
        using var command = c.CreateCommand();
        command.CommandText = "SELECT Value FROM ServerProperty WHERE `Key`=@key";
        command.Parameters.AddWithValue("@key", key);
        return command.ExecuteScalar()?.ToString();
    }

    /// <summary>Every row on screen ends inside the page's width (its indent included).</summary>
    private static void AssertRowsFitThePage(SettingsControl settings, string where)
    {
        int page = settings.Page.ClientSize.Width;
        Assert.That(page, Is.GreaterThan(300), $"the page has its width at {where}");
        foreach (Control row in settings.ShownRows)
        {
            Assert.That(row.Width, Is.GreaterThan(0), $"{Describe(row)} at {where}");
            Assert.That(row.Right, Is.LessThanOrEqualTo(page),
                $"At {where} the row '{row.AccessibleName}' ({row.Bounds}) is wider than the page ({page} px)");
        }
    }

    /// <summary>The control lies inside every parent up to <paramref name="ancestor"/> (sideways only, or both ways).</summary>
    private static void AssertInside(Control control, Control ancestor, string where, bool vertical)
    {
        Rectangle screen = control.RectangleToScreen(control.ClientRectangle);
        for (Control? parent = control.Parent; parent != null; parent = parent.Parent)
        {
            Rectangle inParent = parent.RectangleToClient(screen);
            Rectangle client = parent.ClientRectangle;
            bool inside = vertical ? client.Contains(inParent) : inParent.Left >= client.Left && inParent.Right <= client.Right;
            Assert.That(inside, Is.True, $"At {where} {Describe(control)} ({inParent}) is cut off by {Describe(parent)} ({client})");
            if (parent == ancestor) break;
        }
    }

    private static void WithSettings(int width, int height, Action<Control, SettingsControl> check)
    {
        Type type = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        // As LauncherWindowSizeTests: the launcher's controls are moved onto a plain panel of the size under test (a Form is
        // capped at the machine's screen size), so docking and anchoring lay them out as the window of that size would.
        using var host = new Form
        {
            ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20_000, -20_000),
            ClientSize = new Size(200, 200), FormBorderStyle = FormBorderStyle.None,
        };
        using var form = (Form)Activator.CreateInstance(type)!;
        var root = new Panel { Location = Point.Empty, Size = new Size(width, height), Padding = form.Padding, BackColor = form.BackColor };
        host.Controls.Add(root);
        Control[] controls = form.Controls.Cast<Control>().ToArray();
        root.SuspendLayout();
        root.Controls.AddRange(controls);
        root.ResumeLayout(true);
        host.Show();
        var settings = (SettingsControl)type.GetField("_settings", HiddenInstance)!.GetValue(form)!;
        // Open the Settings tab (and any tab that holds it), as a click on it would.
        for (Control? control = settings; control != null; control = control.Parent)
            if (control is TabPage page && page.Parent is TabControl tabs)
                tabs.SelectedTab = page;
        LayoutAll(root);
        Assert.That(root.ClientSize, Is.EqualTo(new Size(width, height)), "the launcher's client area has the size under test");
        Assert.That(settings.Visible, Is.True, "the Settings tab is open");
        check(root, settings);
    }

    private static string Describe(Control control) =>
        $"{control.GetType().Name}{(string.IsNullOrEmpty(control.AccessibleName) ? string.IsNullOrEmpty(control.Text) ? "" : $" '{control.Text}'" : $" '{control.AccessibleName}'")} at {control.Bounds}";

    private static void LayoutAll(Control root)
    {
        root.PerformLayout();
        foreach (Control child in root.Controls)
            LayoutAll(child);
    }
}
