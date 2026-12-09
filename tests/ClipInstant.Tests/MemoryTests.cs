using ClipInstant.Application.Commands;
using ClipInstant.Application.Editing;
using ClipInstant.Application.Memory;
using ClipInstant.Application.Ports;
using ClipInstant.Application.Workspace;
using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Editing;
using ClipInstant.Infrastructure.Imaging;
using ClipInstant.Infrastructure.Windows;

namespace ClipInstant.Tests;

public class MemoryTests
{
    private sealed class Source(SystemMemorySnapshot? snapshot) : ISystemMemorySource
    {
        public SystemMemorySnapshot? Snapshot = snapshot;
        public SystemMemorySnapshot? Read() => Snapshot;
    }
    [Theory]
    [InlineData(1100, 1000, 100, null)]
    [InlineData(1099, 1000, 100, "image.capacity")]
    [InlineData(1100, 355, 100, "memory.commit")]
    public void AdmissionChecksPhysicalAndCommitHeadroom(long available, long commit, long demand, string? expected)
    {
        var source = new Source(new(10000, available, commit));
        var service = new MemoryAdmissionService(source, new MemoryLog(), () => 9000,
            new() { MinimumPhysicalReserveBytes = 10, MinimumCommitReserveBytes = 256 });
        // 既に保持した9000バイトをavailableから再度引かない。
        if (expected is null) service.Demand("test", demand);
        else Assert.Equal(expected, Assert.Throws<MemoryAdmissionException>(() => service.Demand("test", demand)).ErrorCode);
    }
    [Fact]
    public void MissingSnapshotRejectsAndEachDemandReadsAgain()
    {
        var source = new Source(null);
        var log = new MemoryLog();
        var service = new MemoryAdmissionService(source, log, () => 0);
        using var scope = new MemoryOperationScope();
        Assert.Equal("memory.unavailable", Assert.Throws<MemoryAdmissionException>(() => service.Demand("test", 1)).ErrorCode);
        source.Snapshot = new(16L << 30, 8L << 30, 8L << 30);
        service.Demand("test", 1);
        Assert.All(log.Events, entry => Assert.Equal(MemoryOperationScope.Id, entry.Data!["operationId"]));
        Assert.Equal("rejected", log.Events[0].Result);
        Assert.Equal("success", log.Events[1].Result);
    }
    [Fact]
    public void WindowsSnapshotAndImageBoundsAreValid()
    {
        var snapshot = new WindowsMemorySource().Read();
        Assert.NotNull(snapshot);
        Assert.InRange(snapshot.AvailablePhysicalBytes, 0, snapshot.TotalPhysicalBytes);
        Assert.True(MemoryPolicy.AllowsImage(7680, 4320));
        Assert.False(MemoryPolicy.AllowsImage(32768, 1));
        Assert.False(MemoryPolicy.AllowsImage(16384, 16384));
    }
    private sealed class FailingAdmission : IMemoryAdmission
    {
        public string? FailOperation;
        public bool AllocationFailure;
        public readonly List<(string Operation, long Bytes)> Calls = [];
        public void Demand(string operation, long additionalPeakBytes)
        {
            Calls.Add((operation, additionalPeakBytes));
            if (operation != FailOperation) return;
            if (AllocationFailure) throw new OutOfMemoryException();
            throw new MemoryAdmissionException("image.capacity");
        }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedCropAfterBakeRestoresPixelsPendingHistoryAndNotifications(bool allocationFailure)
    {
        var admission = new FailingAdmission();
        var workspace = new WorkspaceService();
        workspace.Model.ToggleList(); // 画像の履歴は画像表示で戻す（L1）
        var clipboard = new AnnotationTests.Clipboard(20, 20);
        using var store = new BitmapImageStore(memory: admission);
        using var editing = new ImageEditingCommands(workspace, clipboard, store);
        var dispatcher = new CommandDispatcher(new MemoryLog());
        editing.Register(dispatcher);
        dispatcher.Execute(new(CommandIds.Paste, CommandRoute.Key));
        var original = workspace.Model.Selected.Image;
        var annotation = new ArrowAnnotation(new(1, 1), new(10, 10), new ArrowStyle(Color.Red.ToArgb(), 2));
        editing.SetPending(workspace.Model.SelectedId, annotation);
        var changed = 0;
        var pendingChanged = 0;
        workspace.Changed += (_, _) => changed++;
        editing.PendingChanged += (_, _) => pendingChanged++;
        admission.FailOperation = "crop";
        admission.AllocationFailure = allocationFailure;
        var result = dispatcher.Execute(new(CommandIds.Crop, CommandRoute.Key, null, new PixelRect(0, 0, 10, 10)));
        Assert.NotEqual(CommandResultKind.Success, result.Kind);
        Assert.Equal(original, workspace.Model.Selected.Image);
        Assert.Equal(annotation, editing.PendingOf(workspace.Model.SelectedId));
        Assert.Equal(1, store.Count);
        Assert.Equal(0, changed);
        Assert.Equal(0, pendingChanged);
        admission.FailOperation = null;
        Assert.Equal(CommandResultKind.Success, dispatcher.Execute(new(CommandIds.Crop, CommandRoute.Key, null, new PixelRect(0, 0, 10, 10))).Kind);
        Assert.Equal(1, changed);
        Assert.Null(editing.PendingOf(workspace.Model.SelectedId));
        dispatcher.Execute(new(CommandIds.Undo, CommandRoute.Key));
        Assert.Equal(20, workspace.Model.Selected.Image!.Width);
        dispatcher.Execute(new(CommandIds.Undo, CommandRoute.Key));
        Assert.Equal(original, workspace.Model.Selected.Image);
    }
    [Fact]
    public void RejectedFileEncodingPreservesDestinationAndCleansTemporaryFile()
    {
        using var folder = new TempDir();
        var path = folder.File("image.png");
        File.WriteAllText(path, "original");
        var admission = new FailingAdmission { FailOperation = "file.encode" };
        var files = new WindowsImageFiles(memory: admission);
        using var pixels = new BitmapPixels(new Bitmap(8, 8));
        var result = files.Write(path, pixels, ClipInstant.Domain.Workspace.ImageFileFormat.Png);
        Assert.Equal("image.capacity", result.ErrorCode);
        Assert.Equal("original", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(folder.Path));
    }
    [Fact]
    public void RejectedFileReadDoesNotDecodeAndMosaicIncludesWorkArray()
    {
        using var folder = new TempDir();
        var path = folder.File("invalid.png");
        File.WriteAllText(path, "invalid");
        var admission = new FailingAdmission { FailOperation = "file.read" };
        Assert.Equal("image.capacity", new WindowsImageFiles(memory: admission).Read(path).ErrorCode);
        admission.FailOperation = null;
        using var store = new BitmapImageStore(memory: admission);
        Assert.True(store.TryAdd(new BitmapPixels(new Bitmap(20, 20)), new HashSet<Guid>(), out var id));
        using var output = store.Mosaic(id, new PixelRect(0, 0, 10, 10), 2);
        Assert.Contains(admission.Calls, call => call.Operation == "mosaic" && call.Bytes >= 20 * 20 * 4 + 10 * 10 * 4);
    }

}
