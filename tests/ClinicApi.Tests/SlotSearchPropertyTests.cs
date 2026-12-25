using ClinicApi.Domain;
using FsCheck;
using FsCheck.Xunit;

namespace ClinicApi.Tests;

public class SlotSearchPropertyTests
{
    private static readonly Guid DoctorId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid OtherDoctorId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    [Property(MaxTest = 200)]
    public void ForDate_ReturnsExactlyTheAvailableSlotsInsideTheClinicDay(
        int dayOffset, int seed, int count, bool filterDoctor, bool booked)
    {
        var time = new ClinicTime(TimeProvider.System, NewYork);
        var date = new DateOnly(2027, 1, 1).AddDays((dayOffset & 0x7fffffff) % 3650);
        var (start, end) = time.DayRangeUtc(date);
        var random = new Random(seed & 0x7fffffff);
        var slots = new List<Slot>
        {
            new(Guid.NewGuid(), DoctorId, start, booked),
            new(Guid.NewGuid(), OtherDoctorId, end, false),
            new(Guid.NewGuid(), DoctorId, start.AddTicks(-1), false),
        };
        for (var index = 0; index < (count & 0x7fffffff) % 25; index++)
        {
            var startsAtUtc = start.AddTicks(
                random.NextInt64(-TimeSpan.FromDays(1).Ticks, TimeSpan.FromDays(2).Ticks));
            var doctor = random.Next(2) == 0 ? DoctorId : OtherDoctorId;
            var isBooked = random.Next(2) == 0;
            slots.Add(new Slot(Guid.NewGuid(), doctor, startsAtUtc, isBooked));
        }

        Guid? doctorFilter = filterDoctor ? DoctorId : null;
        var expected = slots
            .Where(slot => !slot.IsBooked && slot.StartsAtUtc >= start && slot.StartsAtUtc < end)
            .Where(slot => doctorFilter is null || slot.DoctorId == doctorFilter)
            .OrderBy(slot => slot.StartsAtUtc)
            .Select(slot => slot.Id)
            .ToArray();

        var actual = SlotSearch.ForDate(slots, date, doctorFilter, time);

        Assert.Equal(expected.Order(), actual.Select(slot => slot.Id).Order());
        Assert.True(actual.Zip(actual.Skip(1), (left, right) => left.StartsAtUtc <= right.StartsAtUtc).All(x => x));
    }

    [Property(MaxTest = 150)]
    public void OnDateAndNotBefore_MatchTheInMemoryFilter(int dayOffset, int seed, int cutoffOffset)
    {
        var time = new ClinicTime(TimeProvider.System, NewYork);
        var date = new DateOnly(2027, 1, 1).AddDays((dayOffset & 0x7fffffff) % 3650);
        var (start, end) = time.DayRangeUtc(date);
        var cutoff = start.AddTicks(
            (cutoffOffset & 0x7fffffff) % Math.Max(1, (long)(end - start).Ticks));
        var random = new Random(seed & 0x7fffffff);
        var slots = new List<Slot>
        {
            new(Guid.NewGuid(), DoctorId, start.AddTicks(-1), false),
            new(Guid.NewGuid(), DoctorId, start, false),
            new(Guid.NewGuid(), DoctorId, cutoff.AddTicks(-1), false),
            new(Guid.NewGuid(), DoctorId, cutoff, false),
            new(Guid.NewGuid(), DoctorId, end.AddTicks(-1), false),
            new(Guid.NewGuid(), DoctorId, end, false),
        };
        slots.AddRange(Enumerable.Range(0, 25)
            .Select(_ => new Slot(
                Guid.NewGuid(),
                random.Next(2) == 0 ? DoctorId : OtherDoctorId,
                start.AddTicks(random.NextInt64(-TimeSpan.FromDays(1).Ticks, TimeSpan.FromDays(2).Ticks)),
                random.Next(2) == 0))
            .ToList());

        var expected = slots
            .Where(slot => slot.StartsAtUtc >= start && slot.StartsAtUtc < end)
            .Where(slot => slot.StartsAtUtc >= cutoff)
            .Where(slot => slot.DoctorId == DoctorId)
            .OrderBy(slot => slot.StartsAtUtc)
            .Select(slot => slot.Id)
            .ToArray();

        var actual = SlotSearch.NotBefore(
                SlotSearch.OnDate(slots.AsQueryable(), date, time), cutoff)
            .Where(slot => slot.DoctorId == DoctorId)
            .OrderBy(slot => slot.StartsAtUtc)
            .Select(slot => slot.Id)
            .ToArray();

        Assert.Equal(expected, actual);
    }
}
