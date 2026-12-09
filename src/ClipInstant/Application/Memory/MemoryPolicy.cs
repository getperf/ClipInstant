namespace ClipInstant.Application.Memory;

public sealed record MemoryPolicy
{
    public const long MaxImageBytes = 256L * 1024 * 1024;
    public const int MaxDimension = 32767;
    public long MinimumPhysicalReserveBytes { get; init; } = 1024L * 1024 * 1024;
    public long MinimumCommitReserveBytes { get; init; } = 256L * 1024 * 1024;
    public long PhysicalReserve(long total) => Math.Max(MinimumPhysicalReserveBytes, total / 10);
    public static bool AllowsImage(int width, int height) => width > 0 && height > 0
        && width <= MaxDimension && height <= MaxDimension && (long)width * height * 4 <= MaxImageBytes;
}
