using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ClinicApi.Api;

public static class ClinicApiEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapClinicApi(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup("/v1");
        v1.MapGet("/slots", GetSlotsAsync)
            .Produces<PagedResponse<SlotResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        v1.MapPost("/bookings", CreateBookingAsync)
            .Accepts<BookingRequest>("application/json")
            .Produces<BookingResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        v1.MapGet("/bookings/{id:guid}", GetBookingAsync)
            .Produces<BookingResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        return app;
    }

    private static async Task<IResult> GetSlotsAsync(
        HttpRequest request,
        ClinicDbContext db,
        FeatureFlags flags,
        CancellationToken ct)
    {
        if (!TryParseDate(request.Query["date"].ToString(), out var date))
            return Problem(400, "invalid_date", "Use a date in yyyy-MM-dd format.");
        if (!TryParseOptionalGuid(request.Query["doctorId"].ToString(), out var doctorId))
            return Problem(400, "invalid_doctor_id", "doctorId must be a GUID.");
        if (!TryParsePage(request.Query["page"].ToString(), 1, out var page) ||
            !TryParsePage(request.Query["pageSize"].ToString(), 20, out var pageSize) ||
            pageSize > 100)
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");

        var start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = start.AddDays(1);
        var query = db.Slots.AsNoTracking()
            .Where(slot => !slot.IsBooked && slot.StartsAtUtc >= start && slot.StartsAtUtc < end);
        if (doctorId is not null)
            query = query.Where(slot => slot.DoctorId == doctorId);

        // the cohort is the doctor, so the rule can roll out one doctor at a time
        if (flags.IsOn("SameDayCutoff", doctorId?.ToString() ?? "all"))
        {
            var hours = flags.GetInt("SameDayCutoff", "Hours", 2);
            query = query.NotBefore(DateTime.UtcNow.AddHours(hours));
        }

        var total = await query.CountAsync(ct).WaitAsync(ct);
        var items = await query
            .OrderBy(slot => slot.StartsAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(slot => new SlotResponse(slot.Id, slot.DoctorId, slot.StartsAtUtc))
            .ToListAsync(ct)
            .WaitAsync(ct);

        return Results.Json(new PagedResponse<SlotResponse>(items, page, pageSize, total), JsonOptions);
    }

    private static async Task<IResult> GetBookingAsync(Guid id, ClinicDbContext db, CancellationToken ct)
    {
        var booking = await db.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(booking => booking.Id == id, ct)
            .WaitAsync(ct);
        return booking is null
            ? Problem(404, "booking_not_found", "No booking with that id.")
            : Results.Json(
                new BookingResponse(booking.Id, booking.SlotId, booking.PatientId, booking.CreatedAtUtc),
                JsonOptions);
    }

    private static async Task<IResult> CreateBookingAsync(HttpRequest request, ClinicDbContext db, CancellationToken ct)
    {
        var key = request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key))
            return Problem(400, "missing_idempotency_key", "Send an Idempotency-Key header.");

        BookingRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<BookingRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null || parsed.SlotId == Guid.Empty || parsed.PatientId == Guid.Empty)
            return Problem(400, "invalid_body", "Body must contain slotId and patientId.");
        var body = parsed;

        var hash = RequestHash(body);
        var existing = await db.IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(record => record.Key == key, ct)
            .WaitAsync(ct);
        if (existing is not null)
            return Replay(existing, hash);

        var slotExists = await db.Slots.AnyAsync(slot => slot.Id == body.SlotId, ct).WaitAsync(ct);
        if (!slotExists)
            return Problem(404, "slot_not_found", "No slot with that id.");

        var patientExists = await db.Patients.AnyAsync(patient => patient.Id == body.PatientId, ct).WaitAsync(ct);
        if (!patientExists)
            return Problem(404, "patient_not_found", "No patient with that id.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        try
        {
            var claimed = await db.Slots
                .Where(slot => slot.Id == body.SlotId && !slot.IsBooked)
                .ExecuteUpdateAsync(setters => setters.SetProperty(slot => slot.IsBooked, true), ct)
                .WaitAsync(ct);
            if (claimed == 0)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return Problem(409, "slot_unavailable", "That slot is already booked.");
            }

            var booking = new Booking(ClinicId.New(), body.SlotId, body.PatientId, DateTime.UtcNow);
            db.Bookings.Add(booking);

            var response = new BookingResponse(booking.Id, booking.SlotId, booking.PatientId, booking.CreatedAtUtc);
            var json = JsonSerializer.Serialize(response, JsonOptions);
            db.IdempotencyRecords.Add(
                new IdempotencyRecord(ClinicId.New(), key, hash, 201, json, DateTime.UtcNow));

            await db.SaveChangesAsync(ct).WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            ClinicMetrics.BookingsCreated.Add(1);

            return Results.Json(response, JsonOptions, statusCode: 201);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" } violation)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);

            if (violation.ConstraintName == "IX_IdempotencyRecords_Key")
            {
                var seen = await db.IdempotencyRecords.AsNoTracking()
                    .SingleOrDefaultAsync(record => record.Key == key, ct)
                    .WaitAsync(ct);
                return seen is not null
                    ? Replay(seen, hash)
                    : Problem(409, "idempotency_conflict", "Retry the request.");
            }

            return Problem(409, "slot_unavailable", "That slot is already booked.");
        }
    }

    private static IResult Replay(IdempotencyRecord record, string hash) =>
        record.RequestHash == hash
            ? Results.Text(record.Body, "application/json", statusCode: record.StatusCode)
            : Problem(409, "idempotency_conflict", "This key was used for a different request.");

    private static IResult Problem(int status, string code, string detail) =>
        Results.Problem(
            statusCode: status,
            title: code.Replace('_', ' '),
            detail: detail,
            extensions: new Dictionary<string, object?> { ["code"] = code });

    private static string RequestHash(BookingRequest body)
    {
        var bytes = Encoding.UTF8.GetBytes($"{body.SlotId:N}:{body.PatientId:N}");
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static bool TryParseDate(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static bool TryParseOptionalGuid(string value, out Guid? id)
    {
        id = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        if (!Guid.TryParse(value, out var parsed))
            return false;

        id = parsed;
        return true;
    }

    private static bool TryParsePage(string value, int fallback, out int page)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            page = fallback;
            return true;
        }

        return int.TryParse(value, out page) && page >= 1;
    }
}
