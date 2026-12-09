namespace ClipInstant.Application.Memory;

/// <summary>同じコマンド内の複数の確保判定を診断ログで結ぶ。</summary>
public sealed class MemoryOperationScope : IDisposable
{
    private static readonly AsyncLocal<string?> Current = new();
    private readonly string? _previous = Current.Value;
    public static string? Id => Current.Value;
    public MemoryOperationScope() => Current.Value = Guid.NewGuid().ToString("N");
    public void Dispose() => Current.Value = _previous;
}
