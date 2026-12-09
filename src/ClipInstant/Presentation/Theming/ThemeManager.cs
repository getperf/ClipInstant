using System.Runtime.InteropServices;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Settings;

namespace ClipInstant.Presentation.Theming;

/// <summary>テーマ設定とOS配色から使用中の配色を決め、変化を通知する。</summary>
public sealed class ThemeManager
{
    private readonly ISystemThemeSource _system;
    private ThemeSetting _setting;
    private Control? _uiAnchor;

    public ThemeManager(ISystemThemeSource system, ThemeSetting setting)
    {
        _system = system;
        _setting = setting;
        Palette = Resolve();
    }

    public ThemePalette Palette { get; private set; }

    public event EventHandler? Changed;

    /// <summary>OS配色の変更をUIスレッドで受ける。systemのときだけ表示が変わる。</summary>
    public void ObserveSystem(Control uiAnchor)
    {
        _uiAnchor = uiAnchor;
        _system.Changed += OnSystemChanged;
    }

    public void StopObserving()
    {
        _system.Changed -= OnSystemChanged;
        _uiAnchor = null;
    }

    public void SetSetting(ThemeSetting setting)
    {
        _setting = setting;
        Refresh();
    }

    public void Refresh()
    {
        var next = Resolve();
        if (next == Palette)
        {
            return;
        }

        Palette = next;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private ThemePalette Resolve() =>
        DisplayResolution.ResolveDark(_setting, _system.AppsUseLightTheme()) ? ThemePalette.Dark : ThemePalette.Light;

    private void OnSystemChanged(object? sender, EventArgs e)
    {
        var anchor = _uiAnchor;
        if (anchor is { IsHandleCreated: true, IsDisposed: false })
        {
            anchor.BeginInvoke(Refresh);
        }
    }
}

/// <summary>タイトルバーの明暗をDWMで切り替える。非対応環境では何もしない。</summary>
public static class DwmTitleBar
{
    private const int DwmwaUseImmersiveDarkMode = 20;

    public static void SetDark(Form form, bool dark)
    {
        if (!form.IsHandleCreated || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18985))
        {
            return;
        }

        var value = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(form.Handle, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
