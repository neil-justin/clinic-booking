using ClinicApi.Domain;

namespace ClinicApi.Tests;

public class SlotSearchTests
{
    private static readonly DateOnly Day = new(2026, 12, 9);
    private static readonly Guid DrA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid DrB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly ClinicTime Utc = new(TimeProvider.System, TimeZoneInfo.Utc);

    private static Slot SlotAt(int hour, int minute = 0, bool booked = false, Guid? doctorId = null, int day = 9) =>
        new(Guid.NewGuid(), doctorId ?? DrA, new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Utc), booked);

    [Fact]
    public void ForDate_ExcludesBookedSlots()
    {
        var available = SlotAt(9);
        var slots = new[] { available, SlotAt(10, booked: true) };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null, Utc);

        Assert.Single(result);
        Assert.Equal(available.Id, result[0].Id);
    }

    [Fact]
    public void ForDate_ExcludesSlotsFromOtherDates()
    {
        var onDay = SlotAt(9);
        var slots = new[] { onDay, SlotAt(9, day: 10), SlotAt(9, day: 8) };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null, Utc);

        Assert.Single(result);
        Assert.Equal(onDay.Id, result[0].Id);
    }

    [Fact]
    public void ForDate_WithDoctor_ReturnsOnlyThatDoctorsSlots()
    {
        var slots = new[]
        {
            SlotAt(9, doctorId: DrA),
            SlotAt(9, doctorId: DrB),
        };

        var result = SlotSearch.ForDate(slots, Day, doctorId: DrB, Utc);

        Assert.Single(result);
        Assert.Equal(DrB, result[0].DoctorId);
    }

    [Fact]
    public void ForDate_WithoutDoctor_ReturnsSlotsForEveryDoctor()
    {
        var slots = new[]
        {
            SlotAt(9, doctorId: DrA),
            SlotAt(10, doctorId: DrB),
        };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null, Utc);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void ForDate_IncludesSlotsAtTheStartAndEndOfTheDay()
    {
        var slots = new[] { SlotAt(0, 0), SlotAt(23, 59) };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null, Utc);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void ForDate_OrdersByStartTime()
    {
        var slots = new[] { SlotAt(12), SlotAt(9), SlotAt(10) };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null, Utc);

        Assert.Equal(new[] { 9, 10, 12 }, result.Select(slot => slot.StartsAtUtc.Hour));
    }

    [Fact]
    public void ForDate_WithNoSlots_ReturnsEmpty()
    {
        var result = SlotSearch.ForDate(Array.Empty<Slot>(), Day, doctorId: null, Utc);

        Assert.Empty(result);
    }

    [Fact]
    public void ForDate_WhenEverySlotIsBooked_ReturnsEmpty()
    {
        var slots = new[] { SlotAt(9, booked: true) };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null, Utc);

        Assert.Empty(result);
    }

    [Fact]
    public void ForDate_WithUnknownDoctor_ReturnsEmpty()
    {
        var slots = new[] { SlotAt(9, doctorId: DrA) };

        var result = SlotSearch.ForDate(slots, Day, doctorId: DrB, Utc);

        Assert.Empty(result);
    }

    [Fact]
    public void NotBefore_DropsSlotsThatStartEarlier()
    {
        var slots = new[] { SlotAt(8), SlotAt(10) };

        var result = slots.AsQueryable().NotBefore(new DateTime(2026, 12, 9, 9, 0, 0, DateTimeKind.Utc)).ToList();

        Assert.Single(result);
        Assert.Equal(10, result[0].StartsAtUtc.Hour);
    }

    [Fact]
    public void NotBefore_KeepsTheSlotExactlyAtTheCutoff()
    {
        var cutoff = new DateTime(2026, 12, 9, 9, 0, 0, DateTimeKind.Utc);

        var result = new[] { SlotAt(9) }.AsQueryable().NotBefore(cutoff).ToList();

        Assert.Single(result);
    }
}
