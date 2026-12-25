using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Bookings;

public sealed record BookingDenial(int StatusCode, string Code, string Detail, int RetryAfterSeconds = 0);

/// <summary>
/// Enforces per-patient booking, cancellation, active-booking and released-slot limits from
/// durable database rows so every replica sees the same state.
/// </summary>
public sealed class BookingAbuseGuard(
    ClinicDbContext db,
    IConfiguration configuration,
    ClinicTime clinicTime)
{
    public const string BookingAttemptKind = "booking_attempt";
    public const string CancellationKind = "booking_cancelled";

    private readonly int _maxActiveBookings = Math.Max(1, configuration.GetValue("BookingAbuse:MaxActiveBookings", 5));
    private readonly int _maxBookingAttempts = Math.Max(1, configuration.GetValue("BookingAbuse:MaxBookingAttempts", 5));
    private readonly TimeSpan _bookingWindow = TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("BookingAbuse:BookingWindowSeconds", 60)));
    private readonly int _maxCancellations = Math.Max(1, configuration.GetValue("BookingAbuse:MaxCancellations", 3));
    private readonly TimeSpan _cancellationWindow = TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("BookingAbuse:CancellationWindowSeconds", 300)));
    private readonly TimeSpan _releasedSlotHold = TimeSpan.FromSeconds(Math.Max(0, configuration.GetValue("BookingAbuse:ReleasedSlotHoldSeconds", 60)));

    public async Task<BookingDenial?> RecordBookingAttemptAsync(Guid patientId, Guid slotId, CancellationToken ct) =>
        await RecordWindowedAsync(patientId, BookingAttemptKind, slotId, _maxBookingAttempts, _bookingWindow,
            "booking_rate_limited", "Too many booking requests. Retry later.", ct);

    public async Task<BookingDenial?> RecordCancellationAsync(Guid patientId, Guid slotId, CancellationToken ct) =>
        await RecordWindowedAsync(patientId, CancellationKind, slotId, _maxCancellations, _cancellationWindow,
            "cancellation_rate_limited", "Too many cancellations. Retry later.", ct);

    public async Task<BookingDenial?> CheckReleasedSlotHoldAsync(Slot slot, Guid patientId, CancellationToken ct)
    {
        if (slot.ReleasedAtUtc is not { } releasedAt || _releasedSlotHold <= TimeSpan.Zero)
            return null;

        var now = clinicTime.UtcNow;
        var holdEndsAt = releasedAt + _releasedSlotHold;
        if (now >= holdEndsAt)
            return null;

        var waitlisted = await db.Waitlist.AsNoTracking()
            .AnyAsync(entry => entry.DoctorId == slot.DoctorId && entry.PatientId == patientId
                && entry.CreatedAtUtc < releasedAt, ct)
            .WaitAsync(ct);
        if (waitlisted)
            return null;

        return new BookingDenial(
            StatusCodes.Status409Conflict,
            "slot_on_hold",
            "This slot was recently released and is reserved for waitlisted patients during the hold window.",
            RetryAfter(holdEndsAt, now));
    }

    public async Task LockPatientAsync(Guid patientId, CancellationToken ct)
    {
        var key = $"booking-abuse-patient:{patientId:N}";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({key}))", ct).WaitAsync(ct);
    }

    public async Task<bool> IsAtActiveBookingLimitAsync(
        Guid patientId,
        Guid? excludingBookingId,
        CancellationToken ct)
    {
        var now = clinicTime.UtcNow;
        var active = await db.Bookings.AsNoTracking()
            .CountAsync(booking => booking.PatientId == patientId && booking.SlotStartsAtUtc > now
                && (!excludingBookingId.HasValue || booking.Id != excludingBookingId.Value), ct)
            .WaitAsync(ct);
        return active >= _maxActiveBookings;
    }

    private async Task<BookingDenial?> RecordWindowedAsync(
        Guid patientId,
        string kind,
        Guid slotId,
        int limit,
        TimeSpan window,
        string code,
        string detail,
        CancellationToken ct)
    {
        var now = clinicTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        await LockPatientAsync(patientId, ct);

        var windowStart = now - window;
        var occurrences = await db.BookingEvents.AsNoTracking()
            .Where(entry => entry.PatientId == patientId && entry.Kind == kind && entry.OccurredAtUtc > windowStart)
            .OrderBy(entry => entry.OccurredAtUtc)
            .Select(entry => entry.OccurredAtUtc)
            .ToListAsync(ct)
            .WaitAsync(ct);
        if (occurrences.Count >= limit)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return new BookingDenial(
                StatusCodes.Status429TooManyRequests,
                code,
                detail,
                RetryAfter(occurrences[0] + window, now));
        }

        db.BookingEvents.Add(new BookingEvent(ClinicId.New(), patientId, kind, slotId, now));
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        await transaction.CommitAsync(ct).WaitAsync(ct);
        return null;
    }

    private static int RetryAfter(DateTime resetAtUtc, DateTime now) =>
        Math.Max(1, (int)Math.Ceiling((resetAtUtc - now).TotalSeconds));
}
