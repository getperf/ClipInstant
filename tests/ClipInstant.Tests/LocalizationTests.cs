using System.Text.RegularExpressions;
using ClipInstant.Application.Commands;
using ClipInstant.Application.Settings;
using ClipInstant.Presentation.Localization;
using ClipInstant.Presentation.Shell;

namespace ClipInstant.Tests;

public partial class LocalizationTests
{
    [GeneratedRegex(@"\{(\d+)\}")]
    private static partial Regex Placeholder();

    [Fact]
    public void Japanese_and_English_have_the_same_keys()
    {
        var ja = Localizer.LoadResource("ja").Keys.ToHashSet();
        var en = Localizer.LoadResource("en").Keys.ToHashSet();

        Assert.Empty(ja.Except(en));
        Assert.Empty(en.Except(ja));
    }

    [Fact]
    public void Placeholders_match_between_languages()
    {
        var ja = Localizer.LoadResource("ja");
        var en = Localizer.LoadResource("en");
        var mismatches = ja.Keys
            .Where(key => !Placeholders(ja[key]).SetEquals(Placeholders(en[key])))
            .ToList();

        Assert.Empty(mismatches);
    }

    [Fact]
    public void Every_command_in_menus_and_ribbon_has_text()
    {
        var en = Localizer.LoadResource("en");
        var ids = CommandCatalog.Menus.SelectMany(m => m.Items).Concat(CommandCatalog.Ribbon).OfType<string>().Distinct();

        Assert.All(ids, id => Assert.True(en.ContainsKey("command." + id), id));
        Assert.All(CommandCatalog.Menus, m => Assert.True(en.ContainsKey(m.TextKey), m.TextKey));
    }

    [Fact]
    public void Missing_key_falls_back_to_english_then_key_and_is_logged_once()
    {
        var log = new MemoryLog();
        var text = new Localizer(log, "ja");

        Assert.Equal("no.such.key", text.T("no.such.key"));
        Assert.Equal("no.such.key", text.T("no.such.key"));
        Assert.Single(log.Events, e => e.EventId == "i18n.missingKey");
    }

    [Fact]
    public void Unsupported_language_uses_english()
    {
        var text = new Localizer(new MemoryLog(), "fr");

        Assert.Equal("en", text.Language);
        Assert.Equal("Ready", text.T("status.ready"));
    }

    [Fact]
    public void Text_references_are_translated_and_mnemonics_removed()
    {
        var text = new Localizer(new MemoryLog(), "ja");

        var message = text.T("status.mock", [new TextRef("command.edit.paste")]);

        Assert.StartsWith("[mock] 貼り付け：", message);
    }

    [Fact]
    public void Language_switch_raises_event_only_on_change()
    {
        var text = new Localizer(new MemoryLog(), "ja");
        var raised = 0;
        text.LanguageChanged += (_, _) => raised++;

        text.SetLanguage("ja");
        text.SetLanguage("en");

        Assert.Equal(1, raised);
        Assert.Equal("Image 2", text.T("tab.label", [2]));
    }

    [Theory]
    [InlineData("貼り付け(&P)", "貼り付け")]
    [InlineData("&Paste", "Paste")]
    [InlineData("&Settings...", "Settings")]
    [InlineData("設定(&S)...", "設定")]
    public void Strip_mnemonic(string input, string expected) => Assert.Equal(expected, Localizer.StripMnemonic(input));

    [Theory]
    [InlineData(LanguageSetting.Auto, "ja-JP", "ja")]
    [InlineData(LanguageSetting.Auto, "ja", "ja")]
    [InlineData(LanguageSetting.Auto, "en-US", "en")]
    [InlineData(LanguageSetting.Auto, "en-GB", "en")]
    [InlineData(LanguageSetting.Auto, "fr-FR", "en")]
    [InlineData(LanguageSetting.Auto, "", "en")]
    [InlineData(LanguageSetting.Ja, "en-US", "ja")]
    [InlineData(LanguageSetting.En, "ja-JP", "en")]
    public void Language_resolution(LanguageSetting setting, string culture, string expected) =>
        Assert.Equal(expected, DisplayResolution.ResolveLanguage(setting, culture));

    [Theory]
    [InlineData(ThemeSetting.System, true, false)]
    [InlineData(ThemeSetting.System, false, true)]
    [InlineData(ThemeSetting.Light, false, false)]
    [InlineData(ThemeSetting.Dark, true, true)]
    public void Theme_resolution(ThemeSetting setting, bool systemLight, bool expectedDark) =>
        Assert.Equal(expectedDark, DisplayResolution.ResolveDark(setting, systemLight));

    private static HashSet<string> Placeholders(string text) =>
        Placeholder().Matches(text).Select(m => m.Value).ToHashSet();
}
