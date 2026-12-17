namespace ClinicApi.Domain;

/// <summary>
/// Defines "available": unbooked slots starting on the given UTC calendar day,
/// optionally limited to one doctor, ordered by start time.
/// </summary>
public static class SlotSearch
{
    /// <summary>Drops slots that start before the cutoff, so the same rule serves any store.</summary>
    public static IQueryable<Slot> NotBefore(this IQueryable<Slot> slots, DateTime cutoffUtc) =>
        slots.Where(slot => slot.StartsAtUtc >= cutoffUtc);

    public static IReadOnlyList<Slot> ForDate(IEnumerable<Slot> slots, DateOnly date, Guid? doctorId) =>
        slots
            .Where(slot => !slot.IsBooked)
            .Where(slot => DateOnly.FromDateTime(slot.StartsAtUtc) == date)
            .Where(slot => doctorId is null || slot.DoctorId == doctorId)
            .OrderBy(slot => slot.StartsAtUtc)
            .ToList();
}
