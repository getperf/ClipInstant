namespace ClipInstant.Application.Ports;

public sealed record SystemMemorySnapshot(long TotalPhysicalBytes, long AvailablePhysicalBytes, long AvailableCommitBytes);
public interface ISystemMemorySource
{
    SystemMemorySnapshot? Read();
}

/// <summary>追加で確保するピーク容量。既に確保した画素を重複計上しない。</summary>
public interface IMemoryAdmission
{
    void Demand(string operation, long additionalPeakBytes);
}

public sealed class MemoryAdmissionException(string errorCode) : Exception(errorCode)
{
    public string ErrorCode { get; } = errorCode;
}
