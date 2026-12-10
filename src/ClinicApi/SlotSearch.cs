namespace ClinicApi;

/// <summary>
/// Defines "available": unbooked slots starting on the given UTC calendar day,
/// optionally limited to one doctor, ordered by start time.
/// </summary>
public static class SlotSearch
{
    public static IReadOnlyList<Slot> ForDate(IEnumerable<Slot> slots, DateOnly date, string? doctorId) =>
        slots
            .Where(slot => !slot.IsBooked)
            .Where(slot => DateOnly.FromDateTime(slot.StartsAtUtc) == date)
            .Where(slot => doctorId is null || slot.DoctorId == doctorId)
            .OrderBy(slot => slot.StartsAtUtc)
            .ToList();
}
