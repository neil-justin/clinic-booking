namespace ClinicApi.Domain;

public static class BookingArchiveStatus
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Completed = "completed";
    public const string Failed = "failed";
}

public sealed class BookingArchiveJob
{
    public Guid Id { get; set; }
    public DateTime MonthStartUtc { get; set; }
    public string Status { get; set; } = BookingArchiveStatus.Pending;
    public long TotalRows { get; set; }
    public long MovedRows { get; set; }
    public DateTime RequestedAtUtc { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public string? Error { get; set; }
}
