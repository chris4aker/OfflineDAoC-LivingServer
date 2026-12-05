namespace DAoCLivingServer.Launcher;

/// <summary>
/// The selected bot's details beside the roster (#1084): activity, zone, task left, group role and leader; personality with
/// its description and five traits on 0-9 bars (hover a trait for what it changes); skill tier; standing (guild, gold, realm
/// points, deaths, bot friends, nemesis). Read only. In the launcher's theme.
/// </summary>
internal sealed class BotDetailsPanel : UserControl
{
    private static readonly Font NameFont = new("Georgia", 13f, FontStyle.Bold);
    private static readonly Font TextFont = new("Georgia", 8.75f);
    private static readonly Font CapFont = new("Georgia", 7.5f, FontStyle.Bold);
    private static readonly Font ValueFont = new("Georgia", 10f, FontStyle.Bold);
    private readonly Action<Control, string> _setTip;
    private readonly FlowLayoutPanel _flow = new BufferedFlow
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
        BackColor = Color.Transparent, Padding = new Padding(4),
    };
    private readonly Label _name = MakeLabel(NameFont, DaocTheme.GoldLight);
    private readonly Label _heading = MakeLabel(TextFont, DaocTheme.Parchment);
    private readonly Label _activity = MakeLabel(TextFont, DaocTheme.Text);
    private readonly Label _task = MakeLabel(TextFont, DaocTheme.Muted);
    private readonly Label _personality = MakeLabel(ValueFont, DaocTheme.GoldLight);
    private readonly Label _personalityText = MakeLabel(TextFont, Color.FromArgb(207, 195, 163));
    private readonly (Label Name, TraitBar Bar, Label Value, TableLayoutPanel Row)[] _traits = new (Label, TraitBar, Label, TableLayoutPanel)[5];
    private readonly Label _traitNote = MakeLabel(new Font("Georgia", 7.5f), DaocTheme.Muted);
    private readonly Label _skill = MakeLabel(ValueFont, DaocTheme.Text);
    private readonly Label _skillText = MakeLabel(TextFont, Color.FromArgb(207, 195, 163));
    private readonly (Label Key, Label Value)[] _standing = new (Label, Label)[6];
    private readonly Label _empty = MakeLabel(TextFont, DaocTheme.Muted);

    public BotDetailsPanel(Action<Control, string> setTip)
    {
        _setTip = setTip;
        BackColor = DaocTheme.Panel;
        var inset = new InsetPanel { Dock = DockStyle.Fill, Accent = DaocTheme.Gold, Padding = new Padding(10, 8, 6, 8) };
        inset.Controls.Add(_flow);
        Controls.Add(inset);
        _empty.Text = "Click a bot for its details.";
        _flow.Controls.Add(_empty);
        _flow.Controls.AddRange([_name, _heading, _activity, _task, Cap("PERSONALITY"), _personality, _personalityText]);
        for (int i = 0; i < _traits.Length; i++)
        {
            var row = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Height = 22, Width = 250, BackColor = Color.Transparent, Margin = new Padding(0, 1, 0, 1) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 24));
            var name = new Label { Text = BotProfileText.TraitNames[i], Dock = DockStyle.Fill, Font = TextFont, ForeColor = DaocTheme.Text, TextAlign = ContentAlignment.MiddleLeft };
            var bar = new TraitBar { Dock = DockStyle.Fill, Margin = new Padding(2, 7, 2, 7) };
            var value = new Label { Dock = DockStyle.Fill, Font = TextFont, ForeColor = DaocTheme.GoldLight, TextAlign = ContentAlignment.MiddleRight };
            row.Controls.Add(name, 0, 0);
            row.Controls.Add(bar, 1, 0);
            row.Controls.Add(value, 2, 0);
            foreach (Control part in new Control[] { row, name, bar, value }) _setTip(part, BotProfileText.TraitHints[i]);
            _traits[i] = (name, bar, value, row);
            _flow.Controls.Add(row);
        }
        _traitNote.Text = "0–9 · hover a trait for what it changes";
        _flow.Controls.AddRange([_traitNote, Cap("SKILL"), _skill, _skillText, Cap("STANDING")]);
        string[] keys = ["Guild", "Gold", "Realm points", "Deaths", "Bot friends", "Nemesis"];
        for (int i = 0; i < _standing.Length; i++)
        {
            var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Height = 22, Width = 250, BackColor = Color.Transparent, Margin = new Padding(0, 1, 0, 1) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var key = new Label { Text = keys[i], Dock = DockStyle.Fill, Font = TextFont, ForeColor = DaocTheme.Muted, TextAlign = ContentAlignment.MiddleLeft };
            var value = new Label { Dock = DockStyle.Fill, Font = TextFont, ForeColor = DaocTheme.Text, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true };
            row.Controls.Add(key, 0, 0);
            row.Controls.Add(value, 1, 0);
            _standing[i] = (key, value);
            _flow.Controls.Add(row);
        }
        _flow.Resize += (_, _) => Fit();
        Show(null);
    }

    /// <summary>What is on screen, for the tests: label and value pairs of the panel.</summary>
    internal IReadOnlyList<string> Lines => [_name.Text, _heading.Text, _activity.Text, _task.Text, _personality.Text, _personalityText.Text, _skill.Text,
        .. _traits.Select(t => t.Name.Text + " " + t.Value.Text), .. _standing.Select(s => s.Key.Text + " " + s.Value.Text)];

    private bool? _showing;

    public void Show(BotDetails? details)
    {
        // #1111: one layout pass per update, and the parts are shown or hidden only when that changes (toggling every part
        // at each refresh left stale text painted over the panel).
        _flow.SuspendLayout();
        try { ShowCore(details); }
        finally { _flow.ResumeLayout(true); }
        _flow.Invalidate(true);
    }

    private void ShowCore(BotDetails? details)
    {
        bool any = details != null;
        if (_showing != any)
        {
            foreach (Control control in _flow.Controls) control.Visible = any;
            _empty.Visible = !any;
            _showing = any;
        }
        if (details == null) return;
        _name.Text = details.Name;
        _heading.Text = details.Heading;
        _activity.Text = details.ActivityLine;
        _task.Text = details.TaskLine;
        _personality.Text = details.Personality;
        _personalityText.Text = details.PersonalityText;
        _personalityText.Visible = details.PersonalityText != "";
        for (int i = 0; i < _traits.Length; i++)
        {
            int? value = details.Traits?[i];
            _traits[i].Bar.Value = value;
            _traits[i].Value.Text = value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? BotProfileText.Missing;
        }
        _skill.Text = details.Skill;
        _skillText.Text = details.SkillText;
        _skillText.Visible = details.SkillText != "";
        for (int i = 0; i < _standing.Length && i < details.Standing.Count; i++)
        {
            _standing[i].Value.Text = details.Standing[i].Value;
            _setTip(_standing[i].Value, details.Standing[i].Value);
        }
        Fit();
    }

    private void Fit()
    {
        int width = Math.Max(180, _flow.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 10);
        foreach (Control control in _flow.Controls)
        {
            if (control is Label label) label.MaximumSize = new Size(width, 0);
            else control.Width = width;
        }
    }

    private static Label MakeLabel(Font font, Color color) => new() { AutoSize = true, Font = font, ForeColor = color, Margin = new Padding(0, 2, 0, 0) };

    private static Label Cap(string text) => new()
    {
        AutoSize = true, Text = text, Font = CapFont, ForeColor = Color.FromArgb(215, 199, 157), Margin = new Padding(0, 12, 0, 2),
    };

    /// <summary>A flow panel that paints off screen, so scrolling and updates don't tear.</summary>
    private sealed class BufferedFlow : FlowLayoutPanel
    {
        public BufferedFlow()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
    }

    /// <summary>A 0-9 bar: the inset groove with a gold fill.</summary>
    private sealed class TraitBar : Control
    {
        private int? _value;
        public TraitBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = DaocTheme.StoneDark;
        }

        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int? Value
        {
            get => _value;
            set { _value = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var groove = new Pen(Color.FromArgb(58, 51, 40));
            e.Graphics.DrawRectangle(groove, 0, 0, Width - 1, Height - 1);
            if (_value is not int value || value <= 0) return;
            using var fill = new SolidBrush(DaocTheme.Gold);
            e.Graphics.FillRectangle(fill, 1, 1, (int)Math.Round((Width - 2) * value / 9.0), Height - 2);
        }
    }
}
