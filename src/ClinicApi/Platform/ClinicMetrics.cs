using System.Diagnostics.Metrics;

namespace ClinicApi.Platform;

public static class ClinicMetrics
{
    public const string MeterName = "ClinicApi";

    private static readonly Meter Meter = new(MeterName);
    public static readonly Counter<long> BookingsCreated =
        Meter.CreateCounter<long>("clinic.bookings.created", description: "Bookings created successfully.");
}
