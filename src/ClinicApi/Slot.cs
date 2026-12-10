namespace ClinicApi;

public record Slot(Guid Id, Guid DoctorId, DateTime StartsAtUtc, bool IsBooked);
