namespace ClinicApi.Domain;

/// <summary>
/// Defines "available": unbooked slots starting on the given clinic-local day,
/// optionally limited to one doctor, ordered by start time.
/// </summary>
public static class SlotSearch
{
    /// <summary>Keeps slots whose UTC start falls inside the clinic-local calendar day.</summary>
    public static IQueryable<Slot> OnDate(this IQueryable<Slot> slots, DateOnly date, ClinicTime clinicTime)
    {
        var (startUtc, endUtc) = clinicTime.DayRangeUtc(date);
        return slots.Where(slot => slot.StartsAtUtc >= startUtc && slot.StartsAtUtc < endUtc);
    }

    /// <summary>Drops slots that start before the cutoff, so the same rule serves any store.</summary>
    public static IQueryable<Slot> NotBefore(this IQueryable<Slot> slots, DateTime cutoffUtc) =>
        slots.Where(slot => slot.StartsAtUtc >= cutoffUtc);

    public static IReadOnlyList<Slot> ForDate(
        IEnumerable<Slot> slots, DateOnly date, Guid? doctorId, ClinicTime clinicTime)
    {
        var (startUtc, endUtc) = clinicTime.DayRangeUtc(date);
        return slots
            .Where(slot => !slot.IsBooked)
            .Where(slot => slot.StartsAtUtc >= startUtc && slot.StartsAtUtc < endUtc)
            .Where(slot => doctorId is null || slot.DoctorId == doctorId)
            .OrderBy(slot => slot.StartsAtUtc)
            .ToList();
    }
}
