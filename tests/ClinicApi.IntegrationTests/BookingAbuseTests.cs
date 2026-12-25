using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ClinicApi.IntegrationTests;

public class BookingAbuseTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public BookingAbuseTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task BookingAttempts_OverLimit_Return429WithRetryAfterAndLeaveSlotOpen()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxBookingAttempts"] = "2",
            ["BookingAbuse:BookingWindowSeconds"] = "60",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "0",
        }, clock);
        var seeded = await SeedAsync(patientCount: 1, slotCount: 3, clock.Now.UtcDateTime.AddDays(30));
        var patientId = seeded.PatientIds[0];

        Assert.Equal(HttpStatusCode.Created, (await BookAsync(client, seeded.SlotIds[0], patientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await BookAsync(client, seeded.SlotIds[1], patientId)).StatusCode);

        var denied = await BookAsync(client, seeded.SlotIds[2], patientId);

        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
        Assert.Equal("booking_rate_limited", await ProblemCode(denied));
        Assert.True(denied.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.False((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[2])).IsBooked);
        Assert.False(await db.Bookings.AnyAsync(booking => booking.SlotId == seeded.SlotIds[2]));
    }

    [Fact]
    public async Task ActiveBookings_AtLimit_RejectNewBookingWithoutClaimingSlot()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "1",
            ["BookingAbuse:MaxBookingAttempts"] = "10",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "0",
        }, clock);
        var seeded = await SeedAsync(patientCount: 1, slotCount: 2, clock.Now.UtcDateTime.AddDays(30));
        var patientId = seeded.PatientIds[0];

        Assert.Equal(HttpStatusCode.Created, (await BookAsync(client, seeded.SlotIds[0], patientId)).StatusCode);

        var denied = await BookAsync(client, seeded.SlotIds[1], patientId);

        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Equal("booking_limit_reached", await ProblemCode(denied));
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.False((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[1])).IsBooked);
        Assert.False(await db.Bookings.AnyAsync(booking => booking.SlotId == seeded.SlotIds[1]));
    }

    [Fact]
    public async Task Cancellations_OverLimit_Return429AndKeepBooking()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "10",
            ["BookingAbuse:MaxBookingAttempts"] = "10",
            ["BookingAbuse:MaxCancellations"] = "2",
            ["BookingAbuse:CancellationWindowSeconds"] = "300",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "0",
        }, clock);
        var seeded = await SeedAsync(patientCount: 1, slotCount: 3, clock.Now.UtcDateTime.AddDays(30));
        var patientId = seeded.PatientIds[0];
        var bookingIds = new List<Guid>();
        foreach (var slotId in seeded.SlotIds)
        {
            var created = await BookAsync(client, slotId, patientId);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            bookingIds.Add((await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        }

        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(client, bookingIds[0], patientId)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(client, bookingIds[1], patientId)).StatusCode);

        var denied = await CancelAsync(client, bookingIds[2], patientId);

        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
        Assert.Equal("cancellation_rate_limited", await ProblemCode(denied));
        Assert.True(denied.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.True(await db.Bookings.AnyAsync(booking => booking.Id == bookingIds[2]));
        Assert.True((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[2])).IsBooked);
    }

    [Fact]
    public async Task ReleasedSlot_IsHeldForWaitlistedPatientsDuringWindow()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "10",
            ["BookingAbuse:MaxBookingAttempts"] = "20",
            ["BookingAbuse:MaxCancellations"] = "10",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "60",
        }, clock);
        var seeded = await SeedAsync(patientCount: 3, slotCount: 1, clock.Now.UtcDateTime.AddDays(30));
        var cancellingPatient = seeded.PatientIds[0];
        var otherPatient = seeded.PatientIds[1];
        var waitlistedPatient = seeded.PatientIds[2];

        var created = await BookAsync(client, seeded.SlotIds[0], cancellingPatient);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var joined = await JoinWaitlistAsync(client, seeded.DoctorId, waitlistedPatient);
        Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(client, bookingId, cancellingPatient)).StatusCode);

        var denied = await BookAsync(client, seeded.SlotIds[0], otherPatient);

        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Equal("slot_on_hold", await ProblemCode(denied));
        Assert.Equal(60, denied.Headers.RetryAfter?.Delta?.TotalSeconds);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.False((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[0])).IsBooked);
        }

        var allowed = await BookAsync(client, seeded.SlotIds[0], waitlistedPatient);

        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var slot = await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[0]);
            Assert.True(slot.IsBooked);
            Assert.Null(slot.ReleasedAtUtc);
        }
    }

    [Fact]
    public async Task ReleasedSlot_OpensToAnyPatientAfterHoldExpires()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "10",
            ["BookingAbuse:MaxBookingAttempts"] = "20",
            ["BookingAbuse:MaxCancellations"] = "10",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "60",
        }, clock);
        var seeded = await SeedAsync(patientCount: 2, slotCount: 1, clock.Now.UtcDateTime.AddDays(30));
        var first = seeded.PatientIds[0];
        var second = seeded.PatientIds[1];
        var created = await BookAsync(client, seeded.SlotIds[0], first);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(client, bookingId, first)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await BookAsync(client, seeded.SlotIds[0], second)).StatusCode);

        clock.Now = clock.Now.AddSeconds(61);

        Assert.Equal(
            HttpStatusCode.Created,
            (await BookAsync(client, seeded.SlotIds[0], second)).StatusCode);
    }

    [Fact]
    public async Task RescheduleIntoReleasedSlot_IsBlockedDuringHoldThenAllowedAfterExpiry()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "10",
            ["BookingAbuse:MaxBookingAttempts"] = "20",
            ["BookingAbuse:MaxCancellations"] = "10",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "60",
        }, clock);
        var seeded = await SeedAsync(patientCount: 2, slotCount: 2, clock.Now.UtcDateTime.AddDays(30));
        var first = seeded.PatientIds[0];
        var second = seeded.PatientIds[1];
        var firstBooking = await BookAsync(client, seeded.SlotIds[0], first);
        Assert.Equal(HttpStatusCode.Created, firstBooking.StatusCode);
        var firstBody = await firstBooking.Content.ReadFromJsonAsync<JsonElement>();
        var bookingId = firstBody.GetProperty("id").GetGuid();
        var etag = firstBooking.Headers.GetValues("ETag").Single();
        var secondBooking = await BookAsync(client, seeded.SlotIds[1], second);
        Assert.Equal(HttpStatusCode.Created, secondBooking.StatusCode);
        var secondBookingId = (await secondBooking.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(client, secondBookingId, second)).StatusCode);

        var denied = await RescheduleAsync(client, bookingId, seeded.SlotIds[1], first, etag);

        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Equal("slot_on_hold", await ProblemCode(denied));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var booking = await db.Bookings.AsNoTracking().SingleAsync(booking => booking.Id == bookingId);
            Assert.Equal(seeded.SlotIds[0], booking.SlotId);
            Assert.False((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[1])).IsBooked);
        }

        clock.Now = clock.Now.AddSeconds(61);

        var moved = await RescheduleAsync(client, bookingId, seeded.SlotIds[1], first, etag);

        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var booking = await db.Bookings.AsNoTracking().SingleAsync(booking => booking.Id == bookingId);
            var oldSlot = await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[0]);
            var newSlot = await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[1]);
            Assert.Equal(seeded.SlotIds[1], booking.SlotId);
            Assert.False(oldSlot.IsBooked);
            Assert.NotNull(oldSlot.ReleasedAtUtc);
            Assert.True(newSlot.IsBooked);
            Assert.Null(newSlot.ReleasedAtUtc);
        }
    }

    [Fact]
    public async Task ReleasedSlot_RejectsWaitlistJoinAfterReleaseDuringHold()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "10",
            ["BookingAbuse:MaxBookingAttempts"] = "20",
            ["BookingAbuse:MaxCancellations"] = "10",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "60",
        }, clock);
        var seeded = await SeedAsync(patientCount: 2, slotCount: 1, clock.Now.UtcDateTime.AddDays(30));
        var releasingPatient = seeded.PatientIds[0];
        var sniper = seeded.PatientIds[1];
        var created = await BookAsync(client, seeded.SlotIds[0], releasingPatient);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(client, bookingId, releasingPatient)).StatusCode);

        clock.Now = clock.Now.AddSeconds(1);
        var lateJoin = await JoinWaitlistAsync(client, seeded.DoctorId, sniper);
        Assert.Equal(HttpStatusCode.Created, lateJoin.StatusCode);
        var denied = await BookAsync(client, seeded.SlotIds[0], sniper);

        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Equal("slot_on_hold", await ProblemCode(denied));
    }

    [Fact]
    public async Task ReleasedSlot_RejectsWaitlistForDifferentDoctorDuringHold()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "10",
            ["BookingAbuse:MaxBookingAttempts"] = "20",
            ["BookingAbuse:MaxCancellations"] = "10",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "60",
        }, clock);
        var seeded = await SeedAsync(patientCount: 2, slotCount: 1, clock.Now.UtcDateTime.AddDays(30));
        var releasingPatient = seeded.PatientIds[0];
        var otherDoctorPatient = seeded.PatientIds[1];
        Guid otherDoctorId;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            otherDoctorId = ClinicId.New();
            db.Doctors.Add(new Doctor(otherDoctorId, "Dr Other"));
            await db.SaveChangesAsync();
        }
        var joined = await JoinWaitlistAsync(client, otherDoctorId, otherDoctorPatient);
        Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
        var created = await BookAsync(client, seeded.SlotIds[0], releasingPatient);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(client, bookingId, releasingPatient)).StatusCode);

        var denied = await BookAsync(client, seeded.SlotIds[0], otherDoctorPatient);

        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Equal("slot_on_hold", await ProblemCode(denied));
    }

    [Fact]
    public async Task PatientReschedule_UsesBookingAttemptWindow()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "10",
            ["BookingAbuse:MaxBookingAttempts"] = "1",
            ["BookingAbuse:BookingWindowSeconds"] = "60",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "0",
        }, clock);
        var seeded = await SeedAsync(patientCount: 1, slotCount: 3, clock.Now.UtcDateTime.AddDays(30));
        var patientId = seeded.PatientIds[0];
        var created = await BookAsync(client, seeded.SlotIds[0], patientId);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var etag = created.Headers.GetValues("ETag").Single();
        clock.Now = clock.Now.AddSeconds(61);

        var moved = await RescheduleAsync(client, bookingId, seeded.SlotIds[1], patientId, etag);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var nextEtag = moved.Headers.GetValues("ETag").Single();

        var denied = await RescheduleAsync(client, bookingId, seeded.SlotIds[2], patientId, nextEtag);

        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
        Assert.Equal("booking_rate_limited", await ProblemCode(denied));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var booking = await db.Bookings.AsNoTracking().SingleAsync(booking => booking.Id == bookingId);
            Assert.Equal(seeded.SlotIds[1], booking.SlotId);
            Assert.False((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[2])).IsBooked);
        }
    }

    [Fact]
    public async Task StaffRescheduleAndCancel_DoNotUsePatientWindows()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var seedClient = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "10",
            ["BookingAbuse:MaxBookingAttempts"] = "20",
            ["BookingAbuse:MaxCancellations"] = "10",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "0",
        }, clock);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "10",
            ["BookingAbuse:MaxBookingAttempts"] = "1",
            ["BookingAbuse:MaxCancellations"] = "1",
            ["BookingAbuse:BookingWindowSeconds"] = "300",
            ["BookingAbuse:CancellationWindowSeconds"] = "300",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "0",
        }, clock);
        var seeded = await SeedAsync(patientCount: 1, slotCount: 4, clock.Now.UtcDateTime.AddDays(30));
        var patientId = seeded.PatientIds[0];
        var first = await BookAsync(seedClient, seeded.SlotIds[0], patientId);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstBookingId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var firstEtag = first.Headers.GetValues("ETag").Single();
        var second = await BookAsync(seedClient, seeded.SlotIds[1], patientId);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var secondBookingId = (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        clock.Now = clock.Now.AddSeconds(301);

        var staffMoved = await RescheduleAsStaffAsync(client, firstBookingId, seeded.SlotIds[2], firstEtag);
        Assert.Equal(HttpStatusCode.OK, staffMoved.StatusCode);
        var movedEtag = staffMoved.Headers.GetValues("ETag").Single();
        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsStaffAsync(client, secondBookingId)).StatusCode);

        var patientMoved = await RescheduleAsync(client, firstBookingId, seeded.SlotIds[3], patientId, movedEtag);
        Assert.Equal(HttpStatusCode.OK, patientMoved.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(client, firstBookingId, patientId)).StatusCode);
    }

    [Fact]
    public async Task RescheduleFutureBooking_AtActiveLimit_ExcludesCurrentBooking()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "1",
            ["BookingAbuse:MaxBookingAttempts"] = "20",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "0",
        }, clock);
        var seeded = await SeedAsync(patientCount: 1, slotCount: 2, clock.Now.UtcDateTime.AddDays(30));
        var patientId = seeded.PatientIds[0];
        var created = await BookAsync(client, seeded.SlotIds[0], patientId);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var etag = created.Headers.GetValues("ETag").Single();

        var moved = await RescheduleAsync(client, bookingId, seeded.SlotIds[1], patientId, etag);

        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var booking = await db.Bookings.AsNoTracking().SingleAsync(booking => booking.Id == bookingId);
            Assert.Equal(seeded.SlotIds[1], booking.SlotId);
            Assert.True((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[1])).IsBooked);
            Assert.False((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[0])).IsBooked);
        }
    }

    [Fact]
    public async Task ReschedulePastBooking_AtActiveLimit_Returns409()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "1",
            ["BookingAbuse:MaxBookingAttempts"] = "20",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "0",
        }, clock);
        var pastStart = clock.Now.UtcDateTime.AddDays(-8);
        var futureStart = clock.Now.UtcDateTime.AddDays(30);
        var seeded = await SeedAsync(patientCount: 1, slotCount: 1, pastStart);
        var patientId = seeded.PatientIds[0];
        Guid futureSlot1;
        Guid futureSlot2;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            await BookingPartitions.EnsureMonthAsync(db, pastStart);
            futureSlot1 = ClinicId.New();
            futureSlot2 = ClinicId.New();
            db.Slots.Add(new Slot(futureSlot1, seeded.DoctorId, futureStart, false));
            db.Slots.Add(new Slot(futureSlot2, seeded.DoctorId, futureStart.AddMinutes(30), false));
            await db.SaveChangesAsync();
        }
        var pastBooking = await BookAsync(client, seeded.SlotIds[0], patientId);
        Assert.Equal(HttpStatusCode.Created, pastBooking.StatusCode);
        var pastBookingId = (await pastBooking.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var pastEtag = pastBooking.Headers.GetValues("ETag").Single();
        Assert.Equal(HttpStatusCode.Created, (await BookAsync(client, futureSlot1, patientId)).StatusCode);

        var denied = await RescheduleAsync(client, pastBookingId, futureSlot2, patientId, pastEtag);

        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Equal("booking_limit_reached", await ProblemCode(denied));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var booking = await db.Bookings.AsNoTracking().SingleAsync(booking => booking.Id == pastBookingId);
            Assert.Equal(seeded.SlotIds[0], booking.SlotId);
            Assert.False((await db.Slots.SingleAsync(slot => slot.Id == futureSlot2)).IsBooked);
        }
    }

    [Fact]
    public async Task ConcurrentBookings_AtActiveLimit_ClaimOnlyOneSlot()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "1",
            ["BookingAbuse:MaxBookingAttempts"] = "10",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "0",
        }, clock);
        var seeded = await SeedAsync(patientCount: 1, slotCount: 2, clock.Now.UtcDateTime.AddDays(30));
        var patientId = seeded.PatientIds[0];

        var responses = await Task.WhenAll(
            BookAsync(client, seeded.SlotIds[0], patientId),
            BookAsync(client, seeded.SlotIds[1], patientId));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        var denied = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("booking_limit_reached", await ProblemCode(denied));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var bookedSlots = await db.Slots.AsNoTracking()
                .CountAsync(slot => seeded.SlotIds.Contains(slot.Id) && slot.IsBooked);
            var bookings = await db.Bookings.AsNoTracking()
                .CountAsync(booking => seeded.SlotIds.Contains(booking.SlotId));
            Assert.Equal(1, bookedSlots);
            Assert.Equal(1, bookings);
        }
    }

    [Fact]
    public async Task ConcurrentBookingAttempts_EnforceSharedWindow()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["BookingAbuse:MaxActiveBookings"] = "10",
            ["BookingAbuse:MaxBookingAttempts"] = "1",
            ["BookingAbuse:BookingWindowSeconds"] = "60",
            ["BookingAbuse:ReleasedSlotHoldSeconds"] = "0",
        }, clock);
        var seeded = await SeedAsync(patientCount: 1, slotCount: 2, clock.Now.UtcDateTime.AddDays(30));
        var patientId = seeded.PatientIds[0];

        var responses = await Task.WhenAll(
            BookAsync(client, seeded.SlotIds[0], patientId),
            BookAsync(client, seeded.SlotIds[1], patientId));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        var denied = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.TooManyRequests);
        Assert.Equal("booking_rate_limited", await ProblemCode(denied));
    }

    [Fact]
    public async Task RetentionPurge_RemovesStaleBookingEventsAndKeepsRecentOnes()
    {
        var now = DateTime.UtcNow;
        var patientId = ClinicId.New();
        var oldEventId = ClinicId.New();
        var recentEventId = ClinicId.New();
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.BookingEvents.Add(new BookingEvent(
                oldEventId, patientId, "booking_attempt", null, now.AddDays(-8)));
            db.BookingEvents.Add(new BookingEvent(
                recentEventId, patientId, "booking_attempt", null, now.AddDays(-1)));
            await db.SaveChangesAsync();
        }

        RetentionPurgeResult result;
        using (var scope = _factory.CreateScope())
        {
            var purge = scope.ServiceProvider.GetRequiredService<RetentionPurge>();
            result = await purge.PurgeAsync(CancellationToken.None);
        }

        Assert.True(result.BookingEvents >= 1);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.False(await db.BookingEvents.AnyAsync(entry => entry.Id == oldEventId));
            Assert.True(await db.BookingEvents.AnyAsync(entry => entry.Id == recentEventId));
            var audit = await db.AuditLogs.AsNoTracking()
                .Where(entry => entry.Action == "retention.purged")
                .OrderByDescending(entry => entry.OccurredAtUtc)
                .FirstAsync();
            var details = JsonDocument.Parse(audit.Details!).RootElement;
            Assert.Equal(result.BookingEvents, details.GetProperty("bookingEvents").GetInt32());
            Assert.True(details.TryGetProperty("bookingEventCutoff", out var cutoff));
            Assert.Equal(JsonValueKind.String, cutoff.ValueKind);
        }
    }

    private HttpClient CreateClient(
        IDictionary<string, string?> settings,
        TimeProvider? clock)
    {
        return _factory.CreateClient("Testing", settings, clock is null
            ? null
            : services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
            });
    }

    private async Task<Seeded> SeedAsync(int patientCount, int slotCount, DateTime startUtc)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        db.Doctors.Add(new Doctor(doctorId, "Dr Abuse"));
        var patientIds = new List<Guid>();
        for (var i = 0; i < patientCount; i++)
        {
            var patientId = ClinicId.New();
            patientIds.Add(patientId);
            db.Patients.Add(new Patient(patientId, $"Abuse Patient {i}", $"{patientId:N}@example.test"));
        }
        var slotIds = new List<Guid>();
        for (var i = 0; i < slotCount; i++)
        {
            var slotId = ClinicId.New();
            slotIds.Add(slotId);
            db.Slots.Add(new Slot(slotId, doctorId, startUtc.AddMinutes(i * 30), false));
        }
        await db.SaveChangesAsync();
        return new Seeded(doctorId, patientIds, slotIds);
    }

    private static Task<HttpResponseMessage> BookAsync(HttpClient client, Guid slotId, Guid patientId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId, patientId }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.WithPatient(patientId);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> CancelAsync(HttpClient client, Guid bookingId, Guid patientId)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/v1/bookings/{bookingId}");
        request.WithPatient(patientId);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> RescheduleAsync(
        HttpClient client, Guid bookingId, Guid slotId, Guid patientId, string etag)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, $"/v1/bookings/{bookingId}")
        {
            Content = JsonContent.Create(new { slotId }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        request.WithPatient(patientId);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> RescheduleAsStaffAsync(
        HttpClient client, Guid bookingId, Guid slotId, string etag)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, $"/v1/bookings/{bookingId}")
        {
            Content = JsonContent.Create(new { slotId }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        request.WithStaff();
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> CancelAsStaffAsync(HttpClient client, Guid bookingId)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/v1/bookings/{bookingId}");
        request.WithStaff();
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> JoinWaitlistAsync(HttpClient client, Guid doctorId, Guid patientId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/waitlist")
        {
            Content = JsonContent.Create(new { patientId, doctorId }),
        };
        request.WithPatient(patientId);
        return client.SendAsync(request);
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed record Seeded(Guid DoctorId, IReadOnlyList<Guid> PatientIds, IReadOnlyList<Guid> SlotIds);

    private sealed class MutableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
