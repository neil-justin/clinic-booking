using System.Diagnostics.Metrics;
using ClinicApi.Platform;

namespace ClinicApi.Tests;

public class ClinicMetricsTests
{
    [Fact]
    public void OutboxLag_ReportsLatestRecordedValue()
    {
        ClinicMetrics.SetOutboxLag(42);
        double? observed = null;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == ClinicMetrics.MeterName && instrument.Name == "clinic.outbox.lag")
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((_, measurement, _, _) => observed = measurement);
        listener.Start();

        listener.RecordObservableInstruments();

        Assert.Equal(42, observed);
    }
}
