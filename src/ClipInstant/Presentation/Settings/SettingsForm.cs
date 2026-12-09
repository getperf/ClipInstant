using ClipInstant.Application.Settings;
using ClipInstant.Presentation.Shell;
using ClipInstant.Presentation.Theming;

namespace ClipInstant.Presentation.Settings;

/// <summary>
/// Obsidian風の設定画面。左にカテゴリ（一般・診断）、右に「名前｜選択部品」と、その下に横幅いっぱいの説明を置く行。
/// 変更は即時に適用・保存し、OKボタンを置かない。
/// </summary>
public sealed class SettingsForm : Form
{
    private enum Category
    {
        General,
        Diagnostics,
    }

    private readonly ShellContext _c;
    private readonly FlowLayoutPanel _nav = new()
    {
        Dock = DockStyle.Left,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        Width = 168,
        Padding = new Padding(8, 12, 8, 8),
        Tag = ThemeRole.Nav,
    };

    private readonly Panel _content = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(24, 16, 24, 16), Tag = ThemeRole.Window };
    private readonly Label _header = new() { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, 10), UseMnemonic = false, Tag = ThemeRole.Heading };
    private readonly Panel _rows = new() { Dock = DockStyle.Top, Tag = ThemeRole.Window };
    private readonly Dictionary<Category, NavItem> _navItems = [];
    private Category _category = Category.General;
    private bool _building;
    private bool _rebuildPending;

    public SettingsForm(ShellContext context)
    {
        _c = context;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        Font = SystemFonts.MessageBoxFont ?? DefaultFont;
        Size = new Size(700, 460);
        MinimumSize = new Size(480, 320);
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;

        _rows.Layout += (_, _) =>
        {
            var height = _rows.Controls.Cast<Control>().Sum(c => c.Height);
            if (_rows.Height != height)
            {
                _rows.Height = height;
            }
        };
        foreach (var category in Enum.GetValues<Category>())
        {
            var item = new NavItem { Margin = new Padding(0, 0, 0, 2) };
            item.Click += (_, _) => ShowCategory(category);
            _navItems[category] = item;
            _nav.Controls.Add(item);
        }

        _content.Controls.Add(_rows);
        _content.Controls.Add(_header);
        Controls.Add(_content);
        Controls.Add(_nav);

        _c.Text.LanguageChanged += OnLanguageChanged;
        _c.Theme.Changed += OnThemeChanged;
        _c.Settings.Persisted += OnPersisted;
        _c.Settings.Changed += OnSettingsChanged;
        BuildRows();
        ApplyTheme();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (Owner is { } owner)
        {
            Location = new Point(owner.Left + (owner.Width - Width) / 2, owner.Top + (owner.Height - Height) / 2);
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DwmTitleBar.SetDark(this, _c.Theme.Palette.IsDark);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _c.Text.LanguageChanged -= OnLanguageChanged;
        _c.Theme.Changed -= OnThemeChanged;
        _c.Settings.Persisted -= OnPersisted;
        _c.Settings.Changed -= OnSettingsChanged;
        base.OnFormClosed(e);
    }

    private void ShowCategory(Category category)
    {
        _category = category;
        BuildRows();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => ScheduleRebuild();

    private void OnPersisted(object? sender, SettingsPersistOutcome e)
    {
        if (_category == Category.Diagnostics)
        {
            ScheduleRebuild();
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e) => ApplyTheme();

    /// <summary>一覧のズーム操作で縮小画像の大きさが変わったら、開いている画面の表示を合わせる（L1）。</summary>
    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (_category == Category.General && e.Previous.ListThumbnailSize != e.Current.ListThumbnailSize && !_building)
        {
            ScheduleRebuild();
        }
    }

    /// <summary>選択部品のイベント中に部品を作り直さないよう後回しにする。</summary>
    private void ScheduleRebuild()
    {
        if (!IsHandleCreated)
        {
            BuildRows();
            return;
        }

        if (!_rebuildPending)
        {
            _rebuildPending = true;
            BeginInvoke(() =>
            {
                _rebuildPending = false;
                BuildRows();
            });
        }
    }

    private void BuildRows()
    {
        var t = _c.Text;
        var focusedRow = _rows.Controls.Cast<Control>().FirstOrDefault(c => c.ContainsFocus)?.Name;
        _building = true;
        Text = t.T("settings.title");
        foreach (var (category, item) in _navItems)
        {
            item.Text = t.T(CategoryKey(category));
            item.Selected = category == _category;
        }

        _header.Text = t.T(CategoryKey(_category));
        _rows.SuspendLayout();
        foreach (Control old in _rows.Controls.Cast<Control>().ToList())
        {
            old.Dispose();
        }

        var current = _c.Settings.Current;
        switch (_category)
        {
            case Category.General:
                AddRow("language", t.T("settings.language.name"), t.T("settings.language.desc"), Choice(
                    "language",
                    [
                        (LanguageSetting.Auto, t.T("settings.language.auto")),
                        (LanguageSetting.Ja, t.T("settings.language.ja")),
                        (LanguageSetting.En, t.T("settings.language.en")),
                    ],
                    current.Language,
                    v => _c.Settings.Current with { Language = v }));
                AddRow("theme", t.T("settings.theme.name"), t.T("settings.theme.desc"), Choice(
                    "theme",
                    [
                        (ThemeSetting.System, t.T("settings.theme.system")),
                        (ThemeSetting.Light, t.T("settings.theme.light")),
                        (ThemeSetting.Dark, t.T("settings.theme.dark")),
                    ],
                    current.Theme,
                    v => _c.Settings.Current with { Theme = v }));
                AddRow("listThumbnailSize", t.T("settings.listThumbnailSize.name"), t.T("settings.listThumbnailSize.desc"), Choice(
                    "listThumbnailSize",
                    [
                        (ThumbnailSize.Small, t.T("list.size.0")),
                        (ThumbnailSize.Medium, t.T("list.size.1")),
                        (ThumbnailSize.Large, t.T("list.size.2")),
                        (ThumbnailSize.ExtraLarge, t.T("list.size.3")),
                    ],
                    current.ListThumbnailSize,
                    v => _c.Settings.Current with { ListThumbnailSize = v }));
                AddRow("restoreSession", t.T("settings.restoreSession.name"), t.T("settings.restoreSession.desc"), Choice(
                    "restoreSession",
                    [
                        (RestoreSessionSetting.Off, t.T("settings.restoreSession.off")),
                        (RestoreSessionSetting.On, t.T("settings.restoreSession.on")),
                    ],
                    current.RestoreSession,
                    v => _c.Settings.Current with { RestoreSession = v }));
                break;
            default:
                AddRow("logLevel", t.T("settings.logLevel.name"), t.T("settings.logLevel.desc"), Choice(
                    "logLevel",
                    [
                        (DiagnosticLogLevel.Info, t.T("settings.logLevel.info")),
                        (DiagnosticLogLevel.Debug, t.T("settings.logLevel.debug")),
                    ],
                    current.LogLevel,
                    v => _c.Settings.Current with { LogLevel = v }));
                // 設定ファイルとログ（logs）は同じ保存先にあるので、1行・1つのボタンにまとめる。
                var dataDesc = t.T("settings.dataFolder.desc") + " " + SettingsFileState()
                    + (_c.Log.IsFailed ? " " + t.T("settings.logFolder.stopped") : string.Empty);
                AddRow("dataFolder", t.T("settings.dataFolder.name"), dataDesc, ActionButton(t.T("settings.openFolder"), () =>
                    _c.Folders.Open(_c.DataDirectory)));
                break;
        }

        ThemeApplier.Apply(_rows, _c.Theme.Palette);
        _rows.ResumeLayout();
        _building = false;
        if (focusedRow is not null && _rows.Controls[focusedRow] is Control row)
        {
            row.Controls.OfType<ComboBox>().FirstOrDefault()?.Focus();
        }

        _content.AutoScrollPosition = Point.Empty;
    }

    private string SettingsFileState()
    {
        var t = _c.Text;
        if (!_c.Settings.CanSave && MainForm.SettingsNotice(_c.Settings.LoadResult) is { } notice)
        {
            return t.T(notice.Key, notice.Args);
        }

        return _c.Settings.LastPersistOutcome == SettingsPersistOutcome.SaveFailed
            ? t.T("status.settings.saveFailed")
            : t.T("settings.file.ok");
    }

    private void AddRow(string name, string title, string description, Control editor)
    {
        var row = new SettingRow(name, title, description, editor);
        _rows.Controls.Add(row);
        row.BringToFront();
    }

    private ComboBox Choice<T>(string name, (T Value, string Text)[] options, T selected, Func<T, AppSettings> apply)
        where T : struct, Enum
    {
        var combo = new ComboBox { Name = name, DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var option in options)
        {
            combo.Items.Add(new ChoiceItem<T>(option.Value, option.Text));
        }

        combo.SelectedIndex = Array.FindIndex(options, o => o.Value.Equals(selected));
        var widest = options.Max(o => TextRenderer.MeasureText(o.Text, Font).Width) + Font.Height * 2;
        combo.DropDownWidth = widest;
        combo.Width = Math.Min(widest, Font.Height * 12);
        combo.SelectedIndexChanged += (_, _) =>
        {
            if (!_building && combo.SelectedItem is ChoiceItem<T> item)
            {
                _c.Settings.Update(apply(item.Value));
            }
        };
        return combo;
    }

    private static Button ActionButton(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, UseMnemonic = false, Padding = new Padding(8, 2, 8, 2) };
        button.Click += (_, _) => action();
        return button;
    }

    private void ApplyTheme()
    {
        var palette = _c.Theme.Palette;
        ThemeApplier.Apply(this, palette);
        _header.Font = new Font(Font.FontFamily, Font.Size * 1.35f, FontStyle.Bold);
        _header.ForeColor = palette.Text;
        foreach (var item in _navItems.Values)
        {
            item.ApplyTheme(palette);
        }
    }

    private static string CategoryKey(Category category) => category switch
    {
        Category.General => "settings.category.general",
        _ => "settings.category.diagnostics",
    };

    private sealed record ChoiceItem<T>(T Value, string Text)
    {
        public override string ToString() => Text;
    }
}

/// <summary>設定画面の左カテゴリ項目。</summary>
internal sealed class NavItem : Control, IThemedControl
{
    private ThemePalette _palette = ThemePalette.Light;
    private bool _hover;
    private bool _selected;

    public NavItem()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PageTab;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            Invalidate();
        }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        _palette = palette;
        Invalidate();
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        UpdateSize();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateSize();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space)
        {
            OnClick(EventArgs.Empty);
        }

        base.OnKeyDown(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Selected ? _palette.Selected : _hover ? _palette.Hover : _palette.Nav);
        var rect = new Rectangle(Font.Height / 2, 0, Width - Font.Height, Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, rect, _palette.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        if (Focused)
        {
            ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, _palette.Text, _palette.Nav);
        }
    }

    private void UpdateSize()
    {
        if (Parent is { } parent)
        {
            Size = new Size(parent.ClientSize.Width - parent.Padding.Horizontal, Font.Height * 2);
        }
    }
}

/// <summary>設定の1行。上段に名前と選択部品、下段に横幅いっぱいの説明（小さめの文字）を置き、下に区切り線を引く。</summary>
internal sealed class SettingRow : Panel, IThemedControl
{
    private readonly Label _title;
    private readonly Label _description;
    private readonly Control _editor;
    private ThemePalette _palette = ThemePalette.Light;

    public SettingRow(string name, string title, string description, Control editor)
    {
        Name = name;
        Dock = DockStyle.Top;
        _title = new Label { Text = title, UseMnemonic = false, AutoSize = false };
        _description = new Label { Text = description, UseMnemonic = false, AutoSize = false, Tag = ThemeRole.Muted };
        _editor = editor;
        Controls.Add(_title);
        Controls.Add(_description);
        Controls.Add(_editor);
        ResizeRedraw = true;
    }

    public void ApplyTheme(ThemePalette palette)
    {
        _palette = palette;
        BackColor = palette.Window;
        _title.ForeColor = palette.Text;
        _description.ForeColor = palette.MutedText;
        Invalidate();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        ApplyFonts();
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        ApplyFonts();
    }

    private void ApplyFonts()
    {
        _title.Font = new Font(Font, FontStyle.Bold);
        _description.Font = new Font(Font.FontFamily, Font.Size * 0.9f, Font.Style, Font.Unit);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        var unit = Font.Height;
        var pad = unit / 2;
        var editorSize = _editor.AutoSize ? _editor.PreferredSize : _editor.Size;
        if (_editor is ComboBox)
        {
            // 狭い画面で名前が折り返しすぎないよう、選択部品は行幅の55%までにする。
            editorSize.Width = Math.Min(editorSize.Width, Math.Max(unit * 6, ClientSize.Width * 55 / 100));
        }

        var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        var titleWidth = Math.Max(unit * 4, ClientSize.Width - editorSize.Width - unit);
        var titleSize = TextRenderer.MeasureText(_title.Text, _title.Font, new Size(titleWidth, int.MaxValue), flags);
        var descWidth = Math.Max(unit * 6, ClientSize.Width);
        var descSize = TextRenderer.MeasureText(_description.Text, _description.Font, new Size(descWidth, int.MaxValue), flags);
        var top = Math.Max(titleSize.Height, editorSize.Height);
        _title.SetBounds(0, pad + (top - titleSize.Height) / 2, titleWidth, titleSize.Height);
        _editor.SetBounds(ClientSize.Width - editorSize.Width, pad + (top - editorSize.Height) / 2, editorSize.Width, editorSize.Height);
        _description.SetBounds(0, pad + top + unit / 6, descWidth, descSize.Height);
        var height = pad + top + unit / 6 + descSize.Height + pad;
        if (Height != height)
        {
            Height = height;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(_palette.Border);
        e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}
