using System.Drawing.Imaging;
using ClipInstant.Application.Commands;
using ClipInstant.Application.Editing;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Session;
using ClipInstant.Application.Settings;
using ClipInstant.Application.Workspace;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Workspace;
using ClipInstant.Infrastructure.Configuration;
using ClipInstant.Infrastructure.Imaging;
using ClipInstant.Infrastructure.Session;

namespace ClipInstant.Tests;

/// <summary>一覧の保持（2026-11-15）の内部確認。実際の終了・再起動・OSの一時ファイルの整理は含まない。</summary>
public class SessionTests
{
    private sealed class Clipboard : IClipboardImages
    {
        public ClipboardImageResult Next { get; set; } = new(null, "clipboard.noImage");
        public ClipboardImageResult ReadImage() => Next;
        public string? WriteImage(IImagePixels image) => null;
    }

    private sealed class NullSettingsStore : ISettingsStore
    {
        public SettingsLoadResult Load() => throw new NotSupportedException();
        public SettingsSaveResult Save(AppSettings settings) => SettingsSaveResult.Ok;
    }

    /// <summary>1回の起動に当たる組。同じフォルダを渡すと次の起動になる。</summary>
    private sealed class Run : IDisposable
    {
        public readonly WorkspaceService Workspace = new();
        public readonly Clipboard Clip = new();
        public readonly BitmapImageStore Store = new();
        public readonly MemoryLog Log = new();
        public readonly CommandDispatcher Commands;
        public readonly ImageEditingCommands Editing;
        public readonly SettingsService Settings;
        public readonly TempSessionStore SessionStore;
        public readonly SessionService Session;

        public Run(string dir, bool enabled = true)
        {
            Commands = new(Log);
            Workspace.Register(Commands);
            Editing = new(Workspace, Clip, Store);
            Editing.Register(Commands);
            var settings = AppSettings.Default with { RestoreSession = enabled ? RestoreSessionSetting.On : RestoreSessionSetting.Off };
            Settings = new SettingsService(new NullSettingsStore(), Log, new SettingsLoadResult(settings, SettingsLoadStatus.Ok, [], true));
            SessionStore = TempSessionStore.Under(dir);
            Session = new SessionService(Workspace, Editing, Store, new WindowsImageFiles(), SessionStore, Settings, Log);
            Session.Start();
        }

        public WorkspaceModel Model => Workspace.Model;

        public void Paste(Color color, int width = 8, int height = 4)
        {
            var b = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b)) g.Clear(color);
            Clip.Next = new(new BitmapPixels(b));
            Assert.Equal(CommandResultKind.Success, Commands.Execute(new(CommandIds.Paste, CommandRoute.Key)).Kind);
        }

        public Color Pixel(TabDocument tab, int x = 0, int y = 0) => Store.FindBitmap(tab.Image!.Id)!.GetPixel(x, y);

        public void Dispose()
        {
            Editing.Dispose();
            SessionStore.Dispose();
        }
    }

    private static readonly ArrowAnnotation Arrow = new(new(1, 1), new(6, 3), new ArrowStyle(unchecked((int)0xFF00FF00), 3));

    [Fact]
    public void Restores_order_pixels_pending_annotation_and_selection_without_history()
    {
        using var dir = new TempDir();
        using (var first = new Run(dir.Path))
        {
            first.Paste(Color.Red, 8);
            first.Paste(Color.FromArgb(128, 0, 0, 255), 10, 5);
            var second = first.Model.Tabs[1];
            Assert.True(first.Editing.SetPending(second.Id, Arrow));
            first.Model.SelectInList(second.Id);
            first.Session.FlushOnExit();
        }

        using var next = new Run(dir.Path);
        Assert.Equal(2, next.Model.Tabs.Count);
        var (a, b) = (next.Model.Tabs[0], next.Model.Tabs[1]);
        Assert.Equal((8, 4), (a.Image!.Width, a.Image.Height));
        Assert.Equal((10, 5), (b.Image!.Width, b.Image.Height));
        Assert.Equal(Color.Red.ToArgb(), next.Pixel(a).ToArgb());
        Assert.Equal(128, next.Pixel(b).A);
        Assert.Null(next.Editing.PendingOf(a.Id));
        Assert.Equal(Arrow, next.Editing.PendingOf(b.Id));
        Assert.True(next.Model.IsListMode);
        Assert.Equal(b.Id, next.Model.SelectedId);
        Assert.Equal("status.session.restored", next.Session.StartupNotice?.MessageKey);
        // 履歴は戻さない: 注釈を捨てた後のUndoは元に戻すものがない。
        next.Model.Select(b.Id);
        Assert.Equal("status.annotation.discarded", next.Commands.Execute(new(CommandIds.Undo, CommandRoute.Key)).MessageKey);
        Assert.Equal("history.empty", next.Commands.Execute(new(CommandIds.Undo, CommandRoute.Key)).ErrorCode);
    }

    [Fact]
    public void File_binding_keeps_modified_state_and_path()
    {
        using var dir = new TempDir();
        var clean = dir.File("clean.png");
        var changed = dir.File("changed.png");
        var stamp = new DateTime(2026, 11, 15, 1, 2, 3, DateTimeKind.Utc);
        using (var first = new Run(dir.Path))
        {
            first.Paste(Color.Red);
            first.Paste(Color.Blue);
            var (a, b) = (first.Model.Tabs[0], first.Model.Tabs[1]);
            first.Editing.Rebind(a, new FileBinding(clean, ImageFileFormat.Png, a.Image!.Id, null, stamp));
            first.Editing.Rebind(b, new FileBinding(changed, ImageFileFormat.Jpeg, Guid.NewGuid(), null, stamp));
            Assert.False(first.Editing.IsModified(a));
            Assert.True(first.Editing.IsModified(b));
            first.Session.FlushOnExit();
        }

        using var next = new Run(dir.Path);
        var (ra, rb) = (next.Model.Tabs[0], next.Model.Tabs[1]);
        Assert.Equal(clean, ra.Source!.Path);
        Assert.Equal(stamp, ra.Source.LastWriteUtc);
        Assert.False(next.Editing.IsModified(ra));
        Assert.Equal(ImageFileFormat.Jpeg, rb.Source!.Format);
        Assert.True(next.Editing.IsModified(rb));
    }

    [Fact]
    public void Images_are_written_once_and_removed_when_closed()
    {
        using var dir = new TempDir();
        using var run = new Run(dir.Path);
        run.Paste(Color.Red);
        run.Paste(Color.Blue);
        Assert.True(run.Session.IsDirty);
        run.Session.Save("change");
        Assert.Equal(2, Directory.GetFiles(run.SessionStore.Folder, "*.png").Length);

        run.Commands.Execute(new(CommandIds.SelectInList, CommandRoute.Key, run.Model.Tabs[0].Id));
        Assert.True(run.Session.IsDirty);
        run.Session.Save("change");
        var save = run.Log.Events.Last(e => e.EventId == "session.save");
        Assert.Equal(0, save.Data!["addedImages"]);

        Assert.Equal(CommandResultKind.Success, run.Commands.Execute(new(CommandIds.DeleteTab, CommandRoute.Key, run.Model.Tabs[0].Id)).Kind);
        run.Session.Save("change");
        Assert.Single(Directory.GetFiles(run.SessionStore.Folder, "*.png"));
    }

    [Fact]
    public void Empty_list_clears_and_turning_off_deletes()
    {
        using var dir = new TempDir();
        using var run = new Run(dir.Path);
        run.Paste(Color.Red);
        run.Session.Save("change");
        Assert.True(File.Exists(run.SessionStore.ManifestPath));

        run.Commands.Execute(new(CommandIds.DeleteTab, CommandRoute.Key, run.Model.Tabs[0].Id));
        run.Session.Save("change");
        Assert.False(Directory.Exists(run.SessionStore.Folder));

        run.Paste(Color.Blue);
        run.Session.Save("change");
        Assert.True(File.Exists(run.SessionStore.ManifestPath));
        run.Settings.Update(run.Settings.Current with { RestoreSession = RestoreSessionSetting.Off });
        Assert.False(Directory.Exists(run.SessionStore.Folder));
        run.Paste(Color.Green);
        Assert.False(run.Session.IsDirty);
        run.Session.FlushOnExit();
        Assert.False(Directory.Exists(run.SessionStore.Folder));
    }

    [Fact]
    public void Starting_with_the_setting_off_does_not_restore_and_deletes_leftovers()
    {
        using var dir = new TempDir();
        using (var first = new Run(dir.Path))
        {
            first.Paste(Color.Red);
            first.Session.FlushOnExit();
        }

        using var next = new Run(dir.Path, enabled: false);
        Assert.Single(next.Model.Tabs);
        Assert.False(next.Model.Tabs[0].HasContent);
        Assert.False(Directory.Exists(next.SessionStore.Folder));
        Assert.Null(next.Session.StartupNotice);
    }

    [Fact]
    public void Only_the_first_instance_keeps_the_list()
    {
        using var dir = new TempDir();
        using var first = new Run(dir.Path);
        first.Paste(Color.Red);
        first.Session.Save("change");

        using var second = new Run(dir.Path);
        Assert.False(second.Session.IsOwner);
        Assert.False(second.Model.Tabs[0].HasContent);
        Assert.Equal("status.session.notOwner", second.Session.StartupNotice?.MessageKey);
        second.Paste(Color.Blue);
        second.Paste(Color.Green);
        second.Session.FlushOnExit();
        second.Settings.Update(second.Settings.Current with { RestoreSession = RestoreSessionSetting.Off });
        Assert.Single(Directory.GetFiles(first.SessionStore.Folder, "*.png"));
        Assert.Contains(second.Log.Events, e => e.EventId == "session.lock" && e.ErrorCode == "session.locked");
    }

    [Fact]
    public void Unreadable_images_are_skipped_and_a_corrupt_manifest_starts_empty()
    {
        using var dir = new TempDir();
        string folder;
        using (var first = new Run(dir.Path))
        {
            first.Paste(Color.Red);
            first.Paste(Color.Blue);
            first.Session.FlushOnExit();
            folder = first.SessionStore.Folder;
        }

        File.Delete(Directory.GetFiles(folder, "*.png").First());
        using (var partly = new Run(dir.Path))
        {
            Assert.Single(partly.Model.Tabs);
            Assert.Equal("status.session.restoredPartly", partly.Session.StartupNotice?.MessageKey);
            Assert.True(partly.Session.IsDirty);
        }

        File.WriteAllText(Path.Combine(folder, "manifest.json"), "{ not json");
        using var corrupt = new Run(dir.Path);
        Assert.False(corrupt.Model.Tabs[0].HasContent);
        Assert.Equal("status.session.unreadable", corrupt.Session.StartupNotice?.MessageKey);
        Assert.False(File.Exists(Path.Combine(folder, "manifest.json")));
    }

    [Fact]
    public void Manifest_ignores_names_outside_the_folder_and_relative_paths()
    {
        using var dir = new TempDir();
        using var store = TempSessionStore.Under(dir.Path);
        Directory.CreateDirectory(store.Folder);
        File.WriteAllText(store.ManifestPath, """
            { "schemaVersion": 1, "selected": 1, "tabs": [
              { "image": "..\\evil.png" },
              { "image": "0123456789abcdef0123456789abcdef.png", "file": { "path": "relative.png", "format": "png", "lastWriteUtc": "2026-11-15T00:00:00Z", "modified": false },
                "pending": { "kind": "text", "text": "hi", "x": 2, "y": 3, "sizePx": 999, "argb": -65536, "background": true } }
            ] }
            """);
        var read = store.Read();
        Assert.Equal(1, read.InvalidEntries);
        var tab = Assert.Single(read.Manifest!.Tabs);
        Assert.Equal(0, read.Manifest.SelectedIndex);
        Assert.Null(tab.File);
        var text = Assert.IsType<TextAnnotation>(tab.Pending);
        Assert.Equal(TextStyle.MaxSize, text.Style.PixelSize);
    }

    [Fact]
    public void Annotations_round_trip_through_the_manifest()
    {
        using var dir = new TempDir();
        using var store = TempSessionStore.Under(dir.Path);
        Annotation[] pending =
        [
            Arrow,
            BoxAnnotation.Between(1, 2, 5, 7, new BoxStyle(unchecked((int)0xFF0000FF), 2)),
            new TextAnnotation("注釈\n2行", new(3.5f, 4.25f), new TextStyle("Meiryo", 20, unchecked((int)0xFFFFFFFF), true, unchecked((int)0xFF101010))),
        ];
        var tabs = pending.Select((p, i) => new SessionTab($"{i:D32}.png", p, null)).ToArray();
        Assert.Null(store.Write(new SessionManifest(tabs, 2)));
        var read = store.Read().Manifest!;
        Assert.Equal(pending, read.Tabs.Select(t => t.Pending));
        Assert.Equal(2, read.SelectedIndex);
    }

    [Fact]
    public void Settings_store_reads_and_writes_restoreSession()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        Assert.True(store.Save(AppSettings.Default with { RestoreSession = RestoreSessionSetting.On }).Success);
        Assert.Contains("\"restoreSession\": \"on\"", File.ReadAllText(store.SettingsPath));
        Assert.Equal(RestoreSessionSetting.On, new JsonSettingsStore(dir.Path).Load().Settings.RestoreSession);

        File.WriteAllText(store.SettingsPath, """{ "schemaVersion": 1, "restoreSession": true }""");
        var loaded = new JsonSettingsStore(dir.Path).Load();
        Assert.Equal(RestoreSessionSetting.Off, loaded.Settings.RestoreSession);
        Assert.Contains("restoreSession", loaded.InvalidKeys);
        Assert.Equal(RestoreSessionSetting.Off, AppSettings.Default.RestoreSession);
    }
}
