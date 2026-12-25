namespace ClinicApi.Domain;

public record Slot(Guid Id, Guid DoctorId, DateTime StartsAtUtc, bool IsBooked)
{
    public DateTime? ReleasedAtUtc { get; set; }
}
