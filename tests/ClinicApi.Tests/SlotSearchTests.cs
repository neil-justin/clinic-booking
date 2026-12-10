namespace ClinicApi.Tests;

public class SlotSearchTests
{
    private static readonly DateOnly Day = new(2026, 12, 9);

    private static Slot SlotAt(int hour, int minute = 0, bool booked = false, string doctorId = "dr-a", int day = 9) =>
        new(Guid.NewGuid(), doctorId, new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Utc), booked);

    [Fact]
    public void ForDate_ExcludesBookedSlots()
    {
        var available = SlotAt(9);
        var slots = new[] { available, SlotAt(10, booked: true) };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null);

        Assert.Single(result);
        Assert.Equal(available.Id, result[0].Id);
    }

    [Fact]
    public void ForDate_ExcludesSlotsFromOtherDates()
    {
        var onDay = SlotAt(9);
        var slots = new[] { onDay, SlotAt(9, day: 10), SlotAt(9, day: 8) };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null);

        Assert.Single(result);
        Assert.Equal(onDay.Id, result[0].Id);
    }

    [Fact]
    public void ForDate_WithDoctor_ReturnsOnlyThatDoctorsSlots()
    {
        var slots = new[]
        {
            SlotAt(9, doctorId: "dr-a"),
            SlotAt(9, doctorId: "dr-b"),
        };

        var result = SlotSearch.ForDate(slots, Day, doctorId: "dr-b");

        Assert.Single(result);
        Assert.Equal("dr-b", result[0].DoctorId);
    }

    [Fact]
    public void ForDate_WithoutDoctor_ReturnsSlotsForEveryDoctor()
    {
        var slots = new[]
        {
            SlotAt(9, doctorId: "dr-a"),
            SlotAt(10, doctorId: "dr-b"),
        };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void ForDate_IncludesSlotsAtTheStartAndEndOfTheDay()
    {
        var slots = new[] { SlotAt(0, 0), SlotAt(23, 59) };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void ForDate_OrdersByStartTime()
    {
        var slots = new[] { SlotAt(12), SlotAt(9), SlotAt(10) };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null);

        Assert.Equal(new[] { 9, 10, 12 }, result.Select(slot => slot.StartsAtUtc.Hour));
    }

    [Fact]
    public void ForDate_WithNoSlots_ReturnsEmpty()
    {
        var result = SlotSearch.ForDate(Array.Empty<Slot>(), Day, doctorId: null);

        Assert.Empty(result);
    }

    [Fact]
    public void ForDate_WhenEverySlotIsBooked_ReturnsEmpty()
    {
        var slots = new[] { SlotAt(9, booked: true) };

        var result = SlotSearch.ForDate(slots, Day, doctorId: null);

        Assert.Empty(result);
    }

    [Fact]
    public void ForDate_WithUnknownDoctor_ReturnsEmpty()
    {
        var slots = new[] { SlotAt(9, doctorId: "dr-a") };

        var result = SlotSearch.ForDate(slots, Day, doctorId: "dr-b");

        Assert.Empty(result);
    }
}
