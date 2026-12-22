namespace ClinicApi.Domain;

public record Booking(
    Guid Id,
    Guid SlotId,
    Guid PatientId,
    DateTime CreatedAtUtc,
    DateTime SlotStartsAtUtc)
{
    public long Version { get; set; } = 1;
}
