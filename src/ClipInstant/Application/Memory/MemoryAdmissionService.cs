using ClipInstant.Application.Ports;

namespace ClipInstant.Application.Memory;

public sealed class MemoryAdmissionService(ISystemMemorySource source, IAppLog log,
    Func<long> retainedBytes, MemoryPolicy? policy = null) : IMemoryAdmission
{
    private readonly MemoryPolicy _policy = policy ?? new();
    public void Demand(string operation, long additionalPeakBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(additionalPeakBytes);
        var snapshot = source.Read();
        var reserve = snapshot is null ? 0 : _policy.PhysicalReserve(snapshot.TotalPhysicalBytes);
        var error = snapshot is null ? "memory.unavailable"
            : snapshot.AvailablePhysicalBytes < reserve || additionalPeakBytes > snapshot.AvailablePhysicalBytes - reserve
                ? "image.capacity"
            : snapshot.AvailableCommitBytes < _policy.MinimumCommitReserveBytes
                || additionalPeakBytes > snapshot.AvailableCommitBytes - _policy.MinimumCommitReserveBytes
                ? "memory.commit" : null;
        log.Write(new LogEvent(error is null ? LogLevel.Info : LogLevel.Warning, "memory", "memory.admission")
        {
            Result = error is null ? "success" : "rejected", ErrorCode = error,
            Data = new Dictionary<string, object?>
            {
                ["operationId"] = MemoryOperationScope.Id,
                ["operation"] = operation, ["retainedBytes"] = retainedBytes(),
                ["additionalPeakBytes"] = additionalPeakBytes, ["physicalReserveBytes"] = reserve,
                ["availablePhysicalBytes"] = snapshot?.AvailablePhysicalBytes,
                ["availableCommitBytes"] = snapshot?.AvailableCommitBytes,
            },
        });
        if (error is not null) throw new MemoryAdmissionException(error);
    }

    public void Observe()
    {
        var snapshot = source.Read();
        log.Write(new LogEvent(LogLevel.Debug, "memory", "memory.observed")
        {
            Data = new Dictionary<string, object?>
            {
                ["operationId"] = MemoryOperationScope.Id, ["retainedBytes"] = retainedBytes(),
                ["availablePhysicalBytes"] = snapshot?.AvailablePhysicalBytes,
                ["availableCommitBytes"] = snapshot?.AvailableCommitBytes,
            },
        });
    }
}
