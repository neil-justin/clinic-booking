namespace ClinicApi.Domain;

public sealed class ArchivedBooking
{
    public Guid Id { get; set; }
    public Guid SlotId { get; set; }
    public Guid PatientId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime SlotStartsAtUtc { get; set; }
    public long Version { get; set; }
    public DateTime ArchivedAtUtc { get; set; }
}
