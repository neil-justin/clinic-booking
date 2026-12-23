using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using ClinicApi;
using ClinicApi.Domain;

BenchmarkRunner.Run<SlotSearchBenchmarks>();

[MemoryDiagnoser]
public class SlotSearchBenchmarks
{
    private static readonly DateOnly TargetDate = new(2027, 1, 10);
    private static readonly Guid TargetDoctor = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly ClinicTime Utc = new(TimeProvider.System, TimeZoneInfo.Utc);
    private readonly Slot[] _slots = BuildSlots();

    [Benchmark]
    public IReadOnlyList<Slot> ForDate_OneDoctorOneDay() =>
        SlotSearch.ForDate(_slots, TargetDate, TargetDoctor, Utc);

    private static Slot[] BuildSlots()
    {
        var random = new Random(42);
        var slots = new Slot[10_000];
        var start = new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < slots.Length; i++)
        {
            var doctor = i % 100 == 0 ? TargetDoctor : Guid.NewGuid();
            var moment = i % 20 == 0
                ? TargetDate.ToDateTime(new TimeOnly(8 + (i % 8), 0), DateTimeKind.Utc)
                : start.AddMinutes(i * 15);
            slots[i] = new Slot(Guid.NewGuid(), doctor, moment, random.Next(4) == 0);
        }
        return slots;
    }
}
