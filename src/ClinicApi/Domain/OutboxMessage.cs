namespace ClinicApi.Domain;

public sealed record OutboxMessage(Guid Id, string Type, string Payload, DateTime CreatedAtUtc)
{
    public DateTime? ProcessedAtUtc { get; set; }
    public int Attempts { get; set; }
    public Guid? LeaseOwner { get; set; }
    public long? LeaseToken { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
}
