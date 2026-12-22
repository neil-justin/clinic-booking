using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class BookingArchiveTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public BookingArchiveTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Bookings_ArePartitionedBySlotMonth()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var slotId = ClinicId.New();
        var startsAtUtc = DateTime.UtcNow.AddMonths(2);
        db.Doctors.Add(new Doctor(doctorId, "Dr Partition"));
        db.Patients.Add(new Patient(patientId, "Partition Patient", $"{patientId:N}@example.test"));
        db.Slots.Add(new Slot(slotId, doctorId, startsAtUtc, false));
        await db.SaveChangesAsync();

        var patient = _factory.CreatePatientClient(patientId);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId, patientId }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await patient.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var bookingId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var parentKind = await db.Database
            .SqlQueryRaw<string>("""SELECT relkind::text AS "Value" FROM pg_class WHERE relname = 'Bookings'""")
            .SingleAsync();
        Assert.Equal("p", parentKind);

        var tableName = await db.Database
            .SqlQueryRaw<string>(
                """SELECT tableoid::regclass::text AS "Value" FROM "Bookings" WHERE "Id" = {0}""",
                bookingId)
            .SingleAsync();
        var expected = BookingPartitions.Name(BookingPartitions.MonthStart(startsAtUtc));
        Assert.Equal(expected, tableName.Trim('"'));
    }

    [Fact]
    public async Task Reschedule_AcrossMonths_MovesBookingToTargetPartition()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var firstSlotId = ClinicId.New();
        var secondSlotId = ClinicId.New();
        var firstStart = DateTime.UtcNow.AddMonths(2);
        var secondStart = DateTime.UtcNow.AddMonths(3);
        db.Doctors.Add(new Doctor(doctorId, "Dr Move"));
        db.Patients.Add(new Patient(patientId, "Move Patient", $"{patientId:N}@example.test"));
        db.Slots.Add(new Slot(firstSlotId, doctorId, firstStart, false));
        db.Slots.Add(new Slot(secondSlotId, doctorId, secondStart, false));
        await db.SaveChangesAsync();

        var patient = _factory.CreatePatientClient(patientId);
        using var create = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId = firstSlotId, patientId }),
        };
        create.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var created = await patient.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var etag = created.Headers.GetValues("ETag").Single();

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/v1/bookings/{bookingId}")
        {
            Content = JsonContent.Create(new { slotId = secondSlotId }),
        };
        patch.Headers.TryAddWithoutValidation("If-Match", etag);
        patch.WithPatient(patientId);
        var moved = await _factory.CreateClient().SendAsync(patch);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        var tableName = await db.Database
            .SqlQueryRaw<string>(
                """SELECT tableoid::regclass::text AS "Value" FROM "Bookings" WHERE "Id" = {0}""",
                bookingId)
            .SingleAsync();
        var expected = BookingPartitions.Name(BookingPartitions.MonthStart(secondStart));
        Assert.Equal(expected, tableName.Trim('"'));
    }

    [Fact]
    public async Task ArchiveJob_MovesClosedPartitionAndReportsProgress()
    {
        var now = DateTime.UtcNow;
        var oldMonth = BookingPartitions.MonthStart(now.AddDays(-400));
        var oldSlotStart = oldMonth.AddDays(10);
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var bookingIds = new[] { ClinicId.New(), ClinicId.New() };

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            await BookingPartitions.EnsureMonthAsync(db, oldSlotStart);
            db.Doctors.Add(new Doctor(doctorId, "Dr Archive"));
            db.Patients.Add(new Patient(patientId, "Archive Patient", $"{patientId:N}@example.test"));
            for (var i = 0; i < bookingIds.Length; i++)
            {
                var slotId = ClinicId.New();
                db.Slots.Add(new Slot(slotId, doctorId, oldSlotStart.AddHours(i), true));
                db.Bookings.Add(new Booking(
                    bookingIds[i], slotId, patientId, oldSlotStart, oldSlotStart.AddHours(i)));
            }
            await db.SaveChangesAsync();
        }

        var staff = _factory.CreateStaffClient();
        var started = await staff.PostAsync("/v1/bookings/archive", null);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var startBody = await started.Content.ReadFromJsonAsync<JsonElement>();
        var job = startBody.GetProperty("jobs").EnumerateArray().Single();
        var jobId = job.GetProperty("id").GetGuid();
        Assert.Equal("pending", job.GetProperty("status").GetString());
        Assert.Equal(2, job.GetProperty("totalRows").GetInt64());
        Assert.Equal(0, job.GetProperty("movedRows").GetInt64());

        var pending = await staff.GetAsync($"/v1/bookings/archive/jobs/{jobId}");
        Assert.Equal(HttpStatusCode.OK, pending.StatusCode);
        var pendingBody = await pending.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pending", pendingBody.GetProperty("status").GetString());

        var patient = _factory.CreatePatientClient(patientId);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await patient.GetAsync($"/v1/bookings/archive/jobs/{jobId}")).StatusCode);

        using (var scope = _factory.CreateScope())
        {
            var archive = scope.ServiceProvider.GetRequiredService<BookingArchive>();
            var running = await archive.ProcessNextBatchAsync(CancellationToken.None, batchSize: 1);
            Assert.NotNull(running);
            Assert.Equal("running", running.Status);
            Assert.Equal(1, running.MovedRows);
        }

        var progress = await staff.GetAsync($"/v1/bookings/archive/jobs/{jobId}");
        var progressBody = await progress.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("running", progressBody.GetProperty("status").GetString());
        Assert.Equal(1, progressBody.GetProperty("movedRows").GetInt64());
        Assert.Equal(2, progressBody.GetProperty("totalRows").GetInt64());

        using (var scope = _factory.CreateScope())
        {
            var archive = scope.ServiceProvider.GetRequiredService<BookingArchive>();
            var completed = await archive.ProcessNextBatchAsync(CancellationToken.None, batchSize: 1);
            Assert.NotNull(completed);
            Assert.Equal("completed", completed.Status);
            Assert.Equal(2, completed.MovedRows);
            Assert.Null(await archive.ProcessNextBatchAsync(CancellationToken.None));
        }

        var done = await staff.GetAsync($"/v1/bookings/archive/jobs/{jobId}");
        var doneBody = await done.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("completed", doneBody.GetProperty("status").GetString());
        Assert.Equal(2, doneBody.GetProperty("movedRows").GetInt64());
        Assert.Equal(2, doneBody.GetProperty("totalRows").GetInt64());

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(0, await db.Bookings.CountAsync(booking => bookingIds.Contains(booking.Id)));
            Assert.Equal(2, await db.BookingsArchive.CountAsync(booking => bookingIds.Contains(booking.Id)));
            var partition = BookingPartitions.Name(oldMonth);
            var existing = await db.Database
                .SqlQueryRaw<long>(
                    """SELECT count(*)::bigint AS "Value" FROM pg_class WHERE relname = {0}""",
                    partition)
                .SingleAsync();
            Assert.Equal(0, existing);
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await staff.GetAsync($"/v1/bookings/archive/jobs/{Guid.NewGuid()}")).StatusCode);
    }
}
