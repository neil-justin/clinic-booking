using System.Diagnostics.Metrics;

namespace ClinicApi.Platform;

public static class ClinicMetrics
{
    public const string MeterName = "ClinicApi";

    private static readonly Meter Meter = new(MeterName);
    private static double _outboxLagSeconds;

    public static readonly Counter<long> BookingsCreated =
        Meter.CreateCounter<long>("clinic.bookings.created", description: "Bookings created successfully.");

    public static readonly Counter<long> SlotSearchDbLoads =
        Meter.CreateCounter<long>("clinic.slotsearch.db_loads", description: "Slot search loads that reached the database.");

    public static readonly ObservableGauge<double> OutboxLag =
        Meter.CreateObservableGauge(
            "clinic.outbox.lag",
            () => _outboxLagSeconds,
            unit: "s",
            description: "Age in seconds of the oldest pending outbox message.");

    public static void SetOutboxLag(double seconds) => _outboxLagSeconds = seconds;
}
