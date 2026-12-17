namespace ClinicApi.Domain;

public record Booking(Guid Id, Guid SlotId, Guid PatientId, DateTime CreatedAtUtc);
