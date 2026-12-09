namespace ClipInstant.Presentation.Theming;

/// <summary>コントロールの役割。TagへThemeRoleを入れたコンテナ・ラベルへ配色を当てる。</summary>
public enum ThemeRole
{
    Window,
    Chrome,
    Surface,
    Canvas,
    Nav,
    Muted,
    Heading,
}

public sealed record ThemePalette(
    bool IsDark,
    Color Window,
    Color Chrome,
    Color Surface,
    Color Canvas,
    Color Nav,
    Color Border,
    Color Text,
    Color MutedText,
    Color Accent,
    Color Hover,
    Color Selected,
    Color MockBack,
    Color MockText,
    Color Warning)
{
    public static ThemePalette Light { get; } = new(
        IsDark: false,
        Window: Color.FromArgb(0xFF, 0xFF, 0xFF),
        Chrome: Color.FromArgb(0xF3, 0xF3, 0xF4),
        Surface: Color.FromArgb(0xFF, 0xFF, 0xFF),
        Canvas: Color.FromArgb(0xE6, 0xE6, 0xE9),
        Nav: Color.FromArgb(0xF3, 0xF3, 0xF4),
        Border: Color.FromArgb(0xD8, 0xD8, 0xDC),
        Text: Color.FromArgb(0x1E, 0x1E, 0x22),
        MutedText: Color.FromArgb(0x66, 0x66, 0x6E),
        Accent: Color.FromArgb(0x6A, 0x55, 0xE0),
        Hover: Color.FromArgb(0xE6, 0xE6, 0xEA),
        Selected: Color.FromArgb(0xDF, 0xDA, 0xFA),
        MockBack: Color.FromArgb(0xFF, 0xF0, 0xC8),
        MockText: Color.FromArgb(0x70, 0x48, 0x00),
        Warning: Color.FromArgb(0xA8, 0x4B, 0x00));

    public static ThemePalette Dark { get; } = new(
        IsDark: true,
        Window: Color.FromArgb(0x1E, 0x1E, 0x1E),
        Chrome: Color.FromArgb(0x26, 0x26, 0x28),
        Surface: Color.FromArgb(0x2C, 0x2C, 0x2E),
        Canvas: Color.FromArgb(0x16, 0x16, 0x17),
        Nav: Color.FromArgb(0x26, 0x26, 0x28),
        Border: Color.FromArgb(0x3E, 0x3E, 0x42),
        Text: Color.FromArgb(0xDC, 0xDD, 0xDE),
        MutedText: Color.FromArgb(0x9C, 0x9C, 0xA2),
        Accent: Color.FromArgb(0x8F, 0x7F, 0xF7),
        Hover: Color.FromArgb(0x36, 0x36, 0x3A),
        Selected: Color.FromArgb(0x3D, 0x37, 0x5C),
        MockBack: Color.FromArgb(0x4A, 0x3A, 0x10),
        MockText: Color.FromArgb(0xFF, 0xD6, 0x80),
        Warning: Color.FromArgb(0xF0, 0xA0, 0x40));
}
