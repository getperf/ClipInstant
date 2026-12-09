using System.Drawing.Imaging;
using ClipInstant.Application.Commands;
using ClipInstant.Application.Editing;
using ClipInstant.Application.Files;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Settings;
using ClipInstant.Application.Workspace;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Domain.Workspace;
using ClipInstant.Infrastructure.Configuration;
using ClipInstant.Infrastructure.Imaging;

namespace ClipInstant.Tests;

/// <summary>ファイルの読み込み・保存（F1、2026-10-20）の内部確認。実際のダイアログ・エクスプローラでの操作は含まない。</summary>
public class FileTests
{
    private sealed class Clipboard : IClipboardImages
    {
        public ClipboardImageResult Next { get; set; } = new(null, "clipboard.noImage");
        public ClipboardImageResult ReadImage() => Next;
        public string? WriteImage(IImagePixels image) => null;
    }

    /// <summary>書き込みだけ失敗させられるファイル入出力。</summary>
    private sealed class FailingFiles(IImageFiles inner) : IImageFiles
    {
        public HashSet<string> FailNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Writes { get; private set; }
        public ImageFileReadResult Read(string path) => inner.Read(path);
        public (DateTime? LastWriteUtc, string? ErrorCode) Write(string path, IImagePixels image, ImageFileFormat format)
        {
            Writes++;
            return FailNames.Contains(Path.GetFileName(path)) ? (null, "file.writeFailed") : inner.Write(path, image, format);
        }
        public int Copies { get; private set; }
        public string? CopyFile(string source, string destination)
        {
            Copies++;
            return FailNames.Contains(Path.GetFileName(destination)) ? "file.writeFailed" : inner.CopyFile(source, destination);
        }
        public DateTime? LastWriteUtc(string path) => inner.LastWriteUtc(path);
        public IReadOnlyList<string> FileNames(string folder) => inner.FileNames(folder);
        public string? CreateFolder(string folder) => inner.CreateFolder(folder);
        public void DeleteFolder(string folder) => inner.DeleteFolder(folder);
    }

    private sealed class Harness : IDisposable
    {
        public readonly TempDir Dir = new();
        public readonly WorkspaceService Workspace = new();
        public readonly Clipboard Clip = new();
        public readonly BitmapImageStore Store = new();
        public readonly MemoryLog Log = new();
        public readonly CommandDispatcher Commands;
        public readonly ImageEditingCommands Editing;
        public readonly FailingFiles Io = new(new WindowsImageFiles());
        public readonly ImageFileService Files;

        public Harness()
        {
            Commands = new(Log);
            Workspace.Register(Commands);
            // 画像の履歴は画像表示で戻すため、画像表示から始める（起動時は一覧、L1）。
            Workspace.Model.ToggleList();
            Editing = new(Workspace, Clip, Store);
            Editing.Register(Commands);
            Files = new(Workspace, Editing, Io, Log);
        }

        public WorkspaceModel Model => Workspace.Model;
        public TabDocument Selected => Model.Selected;
        public Bitmap Current => Store.FindBitmap(Selected.Image!.Id)!;

        public string Image(string name, Color color, int width = 8, int height = 6, ImageFormat? format = null)
        {
            var path = Dir.File(name);
            using var b = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b)) g.Clear(color);
            b.Save(path, format ?? ImageFormat.Png);
            return path;
        }

        public CommandResult Paste(Color color, int width = 8)
        {
            var b = new Bitmap(width, 4);
            using (var g = Graphics.FromImage(b)) g.Clear(color);
            Clip.Next = new(new BitmapPixels(b));
            return Commands.Execute(new(CommandIds.PasteReplace, CommandRoute.Key));
        }

        public CommandResult Run(string id) => Commands.Execute(new(id, CommandRoute.Key));

        public void Mosaic() => Assert.Equal(CommandResultKind.Success,
            Commands.Execute(new(CommandIds.Mosaic, CommandRoute.Ribbon, null, new PixelRect(0, 0, 4, 4))).Kind);

        public void Dispose()
        {
            Editing.Dispose();
            Dir.Dispose();
        }
    }

    [Fact]
    public void Drag_export_writes_completed_pngs_in_list_order_and_keeps_bindings()
    {
        using var h = new Harness();
        var root = h.Dir.File("drag");
        var files = new ImageFileService(h.Workspace, h.Editing, h.Io, h.Log, root);
        var photo = h.Image("photo.png", Color.Red, 8, 6);
        h.Files.Open([photo]);
        var first = h.Selected;
        h.Run(CommandIds.NewTab);
        h.Paste(Color.Blue, 5);
        var second = h.Selected;
        h.Run(CommandIds.NewTab);
        var empty = h.Selected;

        Assert.Equal("status.drag.noImage", files.ExportForDrag([empty.Id]).Result.MessageKey);
        var (result, paths) = files.ExportForDrag([empty.Id, second.Id, first.Id]);
        Assert.Equal(CommandResultKind.Success, result.Kind);
        Assert.Equal(["01-photo.png", "02-image-2.png"], paths.Select(Path.GetFileName));
        Assert.All(paths, p => Assert.StartsWith(root, p));
        Assert.Equal((8, 6), Size(paths[0]));
        Assert.Equal((5, 4), Size(paths[1]));
        Assert.Equal(photo, first.Source!.Path);
        Assert.Null(second.Source);
        Assert.Contains(h.Log.Events, e => e.EventId == "file.dragOut" && e.Result == "success");

        // 1件でも書けなければ、その回に書いた分を消して失敗にする。
        h.Io.FailNames.Add("02-image-2.png");
        var failed = files.ExportForDrag([first.Id, second.Id]);
        Assert.Equal(CommandResultKind.Failure, failed.Result.Kind);
        Assert.Empty(failed.Paths);
        Assert.Single(Directory.GetDirectories(root));

        files.ClearDragFiles();
        Assert.False(Directory.Exists(root));

        static (int, int) Size(string path)
        {
            using var b = new Bitmap(path);
            return (b.Width, b.Height);
        }
    }

    [Fact]
    public void Drag_export_keeps_the_source_format_and_copies_unchanged_files_as_is()
    {
        using var h = new Harness();
        var root = h.Dir.File("drag");
        var files = new ImageFileService(h.Workspace, h.Editing, h.Io, h.Log, root);
        var photo = h.Image("photo.jpg", Color.Red, 8, 6, ImageFormat.Jpeg);
        var gif = h.Image("anim.gif", Color.Lime, 4, 4, ImageFormat.Gif);
        h.Files.Open([photo, gif]);
        var jpeg = h.Model.Tabs.First(t => t.Source?.FileName == "photo.jpg");
        var other = h.Model.Tabs.First(t => t.Source?.FileName == "anim.gif");

        // 変更がなければ元のファイルの中身をそのまま写す（作り直さない）。
        var (result, paths) = files.ExportForDrag([jpeg.Id, other.Id]);
        Assert.Equal(CommandResultKind.Success, result.Kind);
        // 一覧の順（開いたときの自然順でanim.gifが先）。
        Assert.Equal(["01-anim.gif", "02-photo.jpg"], paths.Select(Path.GetFileName));
        Assert.Equal(File.ReadAllBytes(gif), File.ReadAllBytes(paths[0]));
        Assert.Equal(File.ReadAllBytes(photo), File.ReadAllBytes(paths[1]));
        Assert.Equal(2, h.Io.Copies);
        Assert.Contains(h.Log.Events, e => e.EventId == "file.dragOut" && e.Data!["copied"] is true && (string)e.Data["format"]! == "jpeg");

        // 変更したタブは完成画像を元の形式で書く。
        h.Model.Select(jpeg.Id);
        h.Mosaic();
        var writes = h.Io.Writes;
        var (_, changed) = files.ExportForDrag([jpeg.Id]);
        Assert.Equal("01-photo.jpg", Path.GetFileName(changed[0]));
        Assert.Equal(writes + 1, h.Io.Writes);
        var read = new WindowsImageFiles().Read(changed[0]);
        read.Image?.Dispose();
        Assert.Equal(ImageFileFormat.Jpeg, read.Format);

        // 外部で更新されたファイルは写さず、タブの画像を書く。
        h.Run(CommandIds.Undo);
        Assert.False(h.Files.IsModified(jpeg));
        File.SetLastWriteTimeUtc(photo, DateTime.UtcNow.AddMinutes(5));
        var copies = h.Io.Copies;
        files.ExportForDrag([jpeg.Id]);
        Assert.Equal(copies, h.Io.Copies);
    }

    [Fact]
    public void Pasting_copied_image_files_opens_them_with_their_format_and_binding()
    {
        using var h = new Harness();
        var photo = h.Image("photo.jpg", Color.Red, 8, 6, ImageFormat.Jpeg);
        var shot = h.Image("shot.png", Color.Blue, 5, 4);

        // 開く処理をつながなければ画像なしとして拒否する。
        h.Clip.Next = new(null, Files: [photo]);
        var rejected = h.Run(CommandIds.Paste);
        Assert.Equal(CommandResultKind.Rejected, rejected.Kind);
        Assert.Equal("clipboard.noImage", rejected.ErrorCode);
        Assert.False(h.Selected.HasContent);

        h.Files.ConnectPaste();
        h.Clip.Next = new(null, Files: [shot, photo]);
        Assert.Equal(CommandResultKind.Success, h.Run(CommandIds.Paste).Kind);
        Assert.Equal(2, h.Model.Tabs.Count);
        Assert.Equal([ImageFileFormat.Jpeg, ImageFileFormat.Png], h.Model.Tabs.Select(t => t.Source!.Format));
        Assert.Equal(photo, h.Model.Tabs[0].Source!.Path);

        // 置き換えて貼り付けでも開くと同じ（開いているファイルはそのタブを読み直す）。
        h.Clip.Next = new(null, Files: [photo]);
        Assert.Equal(CommandResultKind.Success, h.Run(CommandIds.PasteReplace).Kind);
        Assert.Equal(2, h.Model.Tabs.Count);

        // 一部が読めなくても、開けた分は戻さない。
        var broken = h.Dir.File("broken.png");
        File.WriteAllText(broken, "not an image");
        var third = h.Image("third.bmp", Color.Green, 3, 3, ImageFormat.Bmp);
        h.Clip.Next = new(null, Files: [broken, third]);
        Assert.Equal("status.file.openPartial", h.Run(CommandIds.Paste).MessageKey);
        Assert.Contains(h.Model.Tabs, t => t.Source?.Format == ImageFileFormat.Bmp);
    }

    // ---- Infrastructure ----

    [Fact]
    public void Png_round_trip_keeps_alpha_and_the_file_is_not_locked_after_reading()
    {
        using var dir = new TempDir();
        var files = new WindowsImageFiles();
        using var source = new Bitmap(3, 2, PixelFormat.Format32bppArgb);
        source.SetPixel(0, 0, Color.FromArgb(128, 10, 20, 30));
        source.SetPixel(2, 1, Color.FromArgb(0, 0, 0, 0));
        var path = dir.File("a.png");
        Assert.Null(files.Write(path, new BitmapPixels((Bitmap)source.Clone()), ImageFileFormat.Png).ErrorCode);

        var read = files.Read(path);
        using var image = Assert.IsType<BitmapPixels>(read.Image);
        Assert.Equal(ImageFileFormat.Png, read.Format);
        Assert.Equal(Color.FromArgb(128, 10, 20, 30).ToArgb(), image.Bitmap.GetPixel(0, 0).ToArgb());
        Assert.Equal(0, image.Bitmap.GetPixel(2, 1).A);
        File.Delete(path); // つかんだままなら失敗する
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp", SearchOption.AllDirectories).Concat(Directory.GetFiles(dir.Path, ".*")));
    }

    [Theory]
    [InlineData(ImageFileFormat.Jpeg)]
    [InlineData(ImageFileFormat.Gif)]
    [InlineData(ImageFileFormat.Bmp)]
    public void Opaque_formats_are_written_on_white_and_read_back(ImageFileFormat format)
    {
        using var dir = new TempDir();
        var files = new WindowsImageFiles();
        var bitmap = new Bitmap(8, 8, PixelFormat.Format32bppArgb); // 全透明
        var path = dir.File("a" + ImageFileFormats.Extension(format));
        Assert.Null(files.Write(path, new BitmapPixels(bitmap), format).ErrorCode);

        var read = files.Read(path);
        using var image = Assert.IsType<BitmapPixels>(read.Image);
        Assert.Equal(format, read.Format);
        var p = image.Bitmap.GetPixel(4, 4);
        Assert.True(p.A == 255 && p.R > 240 && p.G > 240 && p.B > 240, p.ToString());
    }

    [Fact]
    public void Format_is_detected_from_content_and_errors_are_classified()
    {
        using var dir = new TempDir();
        var files = new WindowsImageFiles();
        var png = dir.File("named.jpg");
        using (var b = new Bitmap(2, 2)) b.Save(png, ImageFormat.Png);
        var read = files.Read(png);
        read.Image?.Dispose();
        Assert.Equal(ImageFileFormat.Png, read.Format);

        File.WriteAllText(dir.File("broken.png"), "not an image");
        Assert.Equal("image.unsupported", files.Read(dir.File("broken.png")).ErrorCode);
        Assert.Equal("file.notFound", files.Read(dir.File("missing.png")).ErrorCode);
        Assert.Equal("image.tooLarge", new WindowsImageFiles(inputBudgetBytes: 8).Read(png).ErrorCode);
        Assert.Equal("file.folderNotFound", files.Write(dir.File("no/such.png"), new BitmapPixels(new Bitmap(1, 1)), ImageFileFormat.Png).ErrorCode);
    }

    [Fact]
    public void Writing_a_read_only_file_fails_and_keeps_the_original()
    {
        using var dir = new TempDir();
        var files = new WindowsImageFiles();
        var path = dir.File("ro.png");
        using (var b = new Bitmap(2, 2)) b.Save(path, ImageFormat.Png);
        var before = File.ReadAllBytes(path);
        File.SetAttributes(path, FileAttributes.ReadOnly);

        var (_, error) = files.Write(path, new BitmapPixels(new Bitmap(5, 5)), ImageFileFormat.Png);

        Assert.Equal("file.accessDenied", error);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(dir.Path));
    }

    // ---- Domain ----

    [Fact]
    public void Serial_names_continue_after_the_highest_existing_number_across_extensions()
    {
        var paths = SerialFileNames.Next(@"C:\out\image.png", ImageFileFormat.Png, 3, ["image-001.png", "image-007.jpg", "Image-010.txt", "other-099.png", "image.png"]);
        Assert.Equal([@"C:\out\image-011.png", @"C:\out\image-012.png", @"C:\out\image-013.png"], paths);
        Assert.Equal(@"C:\out\shot-001.jpg", SerialFileNames.Next(@"C:\out\shot-005.jpg", ImageFileFormat.Jpeg, 1, [])[0]);
        Assert.Equal("1000", Path.GetFileNameWithoutExtension(SerialFileNames.Next(@"C:\o\a.png", ImageFileFormat.Png, 1, ["a-999.png"])[0])[2..]);
    }

    [Fact]
    public void Natural_order_sorts_numbers_by_value()
    {
        var sorted = new[] { @"C:\x\img10.png", @"C:\x\img2.png", @"C:\x\Img1.png", @"C:\x\a.png" }.Order(NaturalFileNameComparer.Instance);
        Assert.Equal([@"C:\x\a.png", @"C:\x\Img1.png", @"C:\x\img2.png", @"C:\x\img10.png"], sorted);
    }

    // ---- Application ----

    [Fact]
    public void Open_fills_the_empty_tab_first_then_adds_tabs_in_natural_order_and_selects_the_first()
    {
        using var h = new Harness();
        var p10 = h.Image("shot10.png", Color.Blue);
        var p2 = h.Image("shot2.png", Color.Red, 5);
        var first = h.Model.SelectedId;

        var result = h.Files.Open([p10, p2]);

        Assert.Equal(CommandResultKind.Success, result.Kind);
        Assert.Equal("status.file.openedMany", result.MessageKey);
        Assert.Equal(2, h.Model.Tabs.Count);
        Assert.Equal(first, h.Model.SelectedId);
        Assert.Equal("shot2.png", h.Model.Tabs[0].Source!.FileName);
        Assert.Equal(5, h.Model.Tabs[0].Image!.Width);
        Assert.Equal("shot10.png", h.Model.Tabs[1].Source!.FileName);
        // 2件以上開けたら一覧で最初の画像を選ぶ（L1）。
        Assert.True(h.Model.IsListMode);
        Assert.All(h.Model.Tabs, t => Assert.False(h.Files.IsModified(t)));
        Assert.All(h.Log.Events.Where(e => e.EventId == "file.open"), e =>
        {
            Assert.Equal("success", e.Result);
            Assert.DoesNotContain(e.Data!.Values, v => v is string s && s.Contains(h.Dir.Path, StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public void Reopening_an_open_file_replaces_that_tab_and_undo_restores_the_edit()
    {
        using var h = new Harness();
        var path = h.Image("a.png", Color.Red);
        h.Files.Open([path]);
        h.Mosaic();
        var edited = h.Selected.Image!.Id;
        Assert.True(h.Files.IsModified(h.Selected));
        h.Run(CommandIds.NewTab);

        var result = h.Files.Open([path.ToUpperInvariant()]);

        Assert.Equal(CommandResultKind.Success, result.Kind);
        Assert.Equal(2, h.Model.Tabs.Count);
        Assert.Equal(h.Model.Tabs[0].Id, h.Model.SelectedId);
        Assert.False(h.Files.IsModified(h.Selected));
        h.Run(CommandIds.Undo);
        Assert.Equal(edited, h.Selected.Image!.Id);
        Assert.True(h.Files.IsModified(h.Selected));
    }

    [Fact]
    public void Paste_detaches_the_file_and_undo_reattaches_it()
    {
        using var h = new Harness();
        h.Files.Open([h.Image("a.png", Color.Red)]);
        var binding = h.Selected.Source;

        h.Paste(Color.Green);
        Assert.Null(h.Selected.Source);
        Assert.Equal("status.file.needPath", h.Files.Save(h.Selected, false).MessageKey);

        h.Run(CommandIds.Undo);
        Assert.Same(binding, h.Selected.Source);
        Assert.False(h.Files.IsModified(h.Selected));
    }

    [Fact]
    public void Modified_flag_follows_edits_undo_and_pending_annotations()
    {
        using var h = new Harness();
        h.Files.Open([h.Image("a.png", Color.Red)]);
        var tab = h.Selected;
        h.Mosaic();
        Assert.True(h.Files.IsModified(tab));
        h.Run(CommandIds.Undo);
        Assert.False(h.Files.IsModified(tab));

        Assert.True(h.Editing.SetPending(tab.Id, new ArrowAnnotation(new(0, 0), new(5, 5), ArrowStyle.Default)));
        Assert.True(h.Files.IsModified(tab));
    }

    [Fact]
    public void Save_skips_unchanged_writes_modified_and_composes_the_pending_annotation_without_baking()
    {
        using var h = new Harness();
        var path = h.Image("a.png", Color.White, 20, 20);
        h.Files.Open([path]);
        var tab = h.Selected;

        Assert.Equal("status.file.unchanged", h.Files.Save(tab, false).MessageKey);
        Assert.Equal(0, h.Io.Writes);

        var arrow = new ArrowAnnotation(new(2, 10), new(18, 10), ArrowStyle.Default with { Argb = Color.Black.ToArgb() });
        h.Editing.SetPending(tab.Id, arrow);
        var image = tab.Image!.Id;
        Assert.Equal(CommandResultKind.Success, h.Files.Save(tab, false).Kind);

        Assert.Equal(image, tab.Image!.Id);
        Assert.Equal(arrow, h.Editing.PendingOf(tab.Id));
        Assert.False(h.Files.IsModified(tab));
        using var saved = new Bitmap(path);
        Assert.True(saved.GetPixel(10, 10).R < 128);
        Assert.Equal(255, h.Current.GetPixel(10, 10).R);
    }

    [Fact]
    public void Save_is_rejected_when_the_file_changed_externally_until_confirmed()
    {
        using var h = new Harness();
        var path = h.Image("a.png", Color.Red);
        h.Files.Open([path]);
        h.Mosaic();
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));

        var rejected = h.Files.Save(h.Selected, false);
        Assert.Equal("file.changedExternally", rejected.ErrorCode);
        Assert.Equal(0, h.Io.Writes);

        Assert.Equal(CommandResultKind.Success, h.Files.Save(h.Selected, true).Kind);
        Assert.False(h.Files.ChangedExternally(h.Selected));
    }

    [Fact]
    public void Save_as_rebinds_the_tab_and_history_so_undo_keeps_the_new_file()
    {
        using var h = new Harness();
        h.Files.Open([h.Image("a.png", Color.Red)]);
        h.Mosaic();
        var target = h.Dir.File("b.jpg");

        Assert.Equal(CommandResultKind.Success, h.Files.SaveAs(h.Selected, target, ImageFileFormat.Jpeg).Kind);
        Assert.Equal("b.jpg", h.Selected.Source!.FileName);
        Assert.Equal(ImageFileFormat.Jpeg, h.Selected.Source.Format);
        h.Run(CommandIds.Undo);
        Assert.Equal("b.jpg", h.Selected.Source!.FileName);
        Assert.True(h.Files.IsModified(h.Selected));
    }

    [Fact]
    public void Save_as_of_a_pasted_tab_binds_only_the_current_state()
    {
        using var h = new Harness();
        h.Paste(Color.Red);
        h.Paste(Color.Blue);
        Assert.Equal(CommandResultKind.Success, h.Files.SaveAs(h.Selected, h.Dir.File("new.png"), ImageFileFormat.Png).Kind);
        Assert.False(h.Files.IsModified(h.Selected));
        h.Run(CommandIds.Undo);
        Assert.Null(h.Selected.Source);
        h.Run(CommandIds.Redo);
        Assert.Equal("new.png", h.Selected.Source!.FileName);
    }

    [Fact]
    public void Save_rejects_empty_tabs()
    {
        using var h = new Harness();
        Assert.Equal(CommandResultKind.Rejected, h.Files.SaveAs(h.Selected, h.Dir.File("x.png"), ImageFileFormat.Png).Kind);
        Assert.False(File.Exists(h.Dir.File("x.png")));
    }

    [Fact]
    public void Save_all_overwrites_modified_skips_unchanged_and_numbers_new_tabs_in_tab_order()
    {
        using var h = new Harness();
        var a = h.Image("a.png", Color.Red);
        var b = h.Image("b.png", Color.Red);
        h.Image("image-004.png", Color.Black);
        h.Files.Open([a, b]);
        h.Mosaic(); // aを変更
        h.Run(CommandIds.NewTab);
        h.Paste(Color.Green, 3);
        h.Run(CommandIds.NewTab); // 空タブは対象外
        h.Run(CommandIds.NewTab);
        h.Paste(Color.Blue, 4);

        Assert.Equal(2, h.Files.NewCount());
        var plan = h.Files.PlanSaveAll(h.Dir.File("image.png"), ImageFileFormat.Png);

        Assert.Equal(1, plan.Unchanged);
        Assert.Equal(["a.png"], plan.Overwrites.Select(i => Path.GetFileName(i.Path)));
        Assert.Equal(["image-005.png", "image-006.png"], plan.News.Select(i => Path.GetFileName(i.Path)));
        var result = h.Files.SaveAll(plan);
        Assert.Equal(CommandResultKind.Success, result.Kind);
        Assert.Equal(3, h.Io.Writes);
        using (var saved = new Bitmap(h.Dir.File("image-006.png"))) Assert.Equal(4, saved.Width);
        Assert.All(h.Model.Tabs.Where(t => t.Image is not null), t => Assert.False(h.Files.IsModified(t)));
        Assert.Equal(0, h.Files.NewCount());
        Assert.Empty(h.Files.PlanSaveAll(null, ImageFileFormat.Png).Items);
    }

    [Fact]
    public void Save_all_continues_after_a_failure_and_reports_it()
    {
        using var h = new Harness();
        h.Paste(Color.Red);
        h.Run(CommandIds.NewTab);
        h.Paste(Color.Blue);
        h.Io.FailNames.Add("shot-001.png");
        var plan = h.Files.PlanSaveAll(h.Dir.File("shot.png"), ImageFileFormat.Png);

        var result = h.Files.SaveAll(plan);

        Assert.Equal(CommandResultKind.Failure, result.Kind);
        Assert.Equal("status.file.saveAllPartial", result.MessageKey);
        Assert.Null(h.Model.Tabs[0].Source);
        Assert.Equal("shot-002.png", h.Model.Tabs[1].Source!.FileName);
        Assert.False(File.Exists(h.Dir.File("shot-001.png")));
    }

    [Fact]
    public void Open_continues_after_a_bad_file_and_keeps_the_current_image_when_nothing_opens()
    {
        using var h = new Harness();
        File.WriteAllText(h.Dir.File("bad.png"), "x");
        var good = h.Image("good.png", Color.Red);

        var partial = h.Files.Open([h.Dir.File("bad.png"), good]);
        Assert.Equal("status.file.openPartial", partial.MessageKey);
        Assert.Single(h.Model.Tabs);
        Assert.Equal("good.png", h.Selected.Source!.FileName);
        // 開けたのが1件なら画像表示で開く（L1）。
        Assert.False(h.Model.IsListMode);
        h.Model.ToggleList();

        var image = h.Selected.Image;
        var failed = h.Files.Open([h.Dir.File("bad.png")]);
        Assert.Equal(CommandResultKind.Rejected, failed.Kind);
        Assert.Equal("status.file.openFailed", failed.MessageKey);
        Assert.Single(h.Model.Tabs);
        Assert.Equal(image, h.Selected.Image);
        Assert.True(h.Model.IsListMode);
    }

    // ---- Settings ----

    [Fact]
    public void File_dialog_defaults_round_trip_and_invalid_values_fall_back()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        var files = new FileDialogDefaults(@"C:\Shots", ImageFileFormat.Jpeg, "capture");
        Assert.True(store.Save(AppSettings.Default with { Files = files }).Success);
        Assert.Equal(files, store.Load().Settings.Files);

        File.WriteAllText(store.SettingsPath, """{"schemaVersion":1,"fileDialogs":{"folder":"relative","format":"tiff","baseName":"a/b"}}""");
        var loaded = store.Load();
        Assert.Equal(FileDialogDefaults.Default, loaded.Settings.Files);
        Assert.Equal(["fileDialogs.folder", "fileDialogs.format", "fileDialogs.baseName"], loaded.InvalidKeys);
    }
}
