using Microsoft.Extensions.Configuration;

namespace ClinicApi.Domain;

/// <summary>
/// Maps the clinic's local calendar to UTC instants using the injected clock and configured time zone.
/// </summary>
public sealed class ClinicTime
{
    private readonly TimeProvider _timeProvider;

    public ClinicTime(TimeProvider timeProvider, TimeZoneInfo timeZone)
    {
        _timeProvider = timeProvider;
        TimeZone = timeZone;
    }

    public TimeZoneInfo TimeZone { get; }

    public DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    public static ClinicTime FromConfiguration(TimeProvider timeProvider, IConfiguration configuration)
    {
        var id = configuration["Clinic:TimeZone"];
        if (string.IsNullOrWhiteSpace(id))
            id = "Asia/Manila";
        try
        {
            return new ClinicTime(timeProvider, TimeZoneInfo.FindSystemTimeZoneById(id));
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new InvalidOperationException($"Clinic:TimeZone '{id}' is not a known IANA time zone.", ex);
        }
    }

    public DateOnly LocalDate(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZone));

    public (DateTime StartUtc, DateTime EndUtc) DayRangeUtc(DateOnly date) =>
        (StartOfLocalDayUtc(date), StartOfLocalDayUtc(date.AddDays(1)));

    private DateTime StartOfLocalDayUtc(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // A midnight transition can skip local midnight; advance to the first valid local time.
        while (TimeZone.IsInvalidTime(local))
            local = local.AddMinutes(1);
        // A repeated midnight starts the date at the earlier UTC instant.
        if (TimeZone.IsAmbiguousTime(local))
            return DateTime.SpecifyKind(local - TimeZone.GetAmbiguousTimeOffsets(local).Max(), DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeToUtc(local, TimeZone);
    }
}
