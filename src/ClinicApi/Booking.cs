namespace ClinicApi;

public record Booking(Guid Id, Guid SlotId, Guid PatientId, DateTime CreatedAtUtc);
