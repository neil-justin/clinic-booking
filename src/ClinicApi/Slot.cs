namespace ClinicApi;

public record Slot(Guid Id, string DoctorId, DateTime StartsAtUtc, bool IsBooked);
