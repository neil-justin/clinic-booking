using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClinicApi.Assistant;
using ClinicApi.Bookings;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using ClinicApi.Security;
using ClinicApi.Waitlist;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pgvector.EntityFrameworkCore;

namespace ClinicApi.Api;

public static class ClinicApiEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapClinicApi(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup("/v1");
        v1.MapPost("/auth/token", IssueTokenAsync)
            .Accepts<TokenRequest>("application/json")
            .Produces<TokenResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        v1.MapPost("/auth/revoke", RevokeTokensAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .RequireAuthorization();
        v1.MapGet("/slots", GetSlotsAsync)
            .Produces<PagedResponse<SlotResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        v1.MapPost("/slots", CreateSlotAsync)
            .Accepts<SlotRequest>("application/json")
            .Produces<SlotResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.StaffPolicy);
        v1.MapPost("/bookings", CreateBookingAsync)
            .Accepts<BookingRequest>("application/json")
            .Produces<BookingResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .RequireAuthorization(ClinicAuth.PatientPolicy);
        v1.MapGet("/bookings/{id:guid}", GetBookingAsync)
            .Produces<BookingResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization();
        v1.MapPatch("/bookings/{id:guid}", RescheduleBookingAsync)
            .Accepts<BookingRescheduleRequest>("application/json")
            .Produces<BookingResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .RequireAuthorization();
        v1.MapDelete("/bookings/{id:guid}", CancelBookingAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .RequireAuthorization();
        v1.MapPost("/bookings/archive", StartBookingArchiveAsync)
            .Produces<BookingArchiveStartResponse>(StatusCodes.Status202Accepted)
            .RequireAuthorization(ClinicAuth.StaffPolicy);
        v1.MapGet("/bookings/archive/jobs/{id:guid}", GetBookingArchiveJobAsync)
            .Produces<BookingArchiveJobResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.StaffPolicy);
        v1.MapPost("/waitlist", JoinWaitlistAsync)
            .Accepts<WaitlistRequest>("application/json")
            .Produces<WaitlistResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.PatientPolicy);
        v1.MapPost("/outbox/dead-letters/{id:guid}/replay", ReplayDeadLetterAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.StaffPolicy);
        // an LLM round trip cannot fit the 3s database deadline, so this endpoint gets its own
        v1.MapPost("/assistant/messages", AskAssistantAsync)
            .Accepts<AssistantRequest>("application/json")
            .Produces<AssistantResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization()
            .WithRequestTimeout(TimeSpan.FromSeconds(30));
        return app;
    }

    private static async Task<IResult> IssueTokenAsync(
        HttpRequest request,
        ClinicReadDbContext db,
        AuthTokenIssuer issuer,
        RequestRateLimiter rateLimiter,
        IConfiguration configuration,
        CancellationToken ct)
    {
        TokenRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<TokenRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (string.IsNullOrWhiteSpace(parsed?.Email) || string.IsNullOrWhiteSpace(parsed.Password))
            return Problem(400, "invalid_body", "Body must contain email and password.");

        var email = parsed.Email.Trim().ToLowerInvariant();
        if (configuration.GetValue("Auth:LoginRateLimit:Enabled", true))
        {
            var decision = await rateLimiter.AcquireAsync(
                "login",
                email,
                configuration.GetValue("Auth:LoginRateLimit:PermitLimit", 10),
                TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Auth:LoginRateLimit:WindowSeconds", 60))),
                ct);
            if (!decision.Allowed)
            {
                request.HttpContext.Response.Headers.RetryAfter =
                    Math.Max(1, decision.RetryAfterSeconds).ToString(CultureInfo.InvariantCulture);
                return Problem(429, "login_rate_limited", "Too many login attempts. Retry later.");
            }
        }

        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Email == email, ct)
            .WaitAsync(ct);
        if (user is null || !PasswordHasher.Verify(parsed.Password, user.PasswordHash))
            return Problem(401, "invalid_credentials", "Email or password is incorrect.");

        var token = issuer.Issue(user);
        return Results.Json(
            new TokenResponse(token.Token, token.ExpiresAtUtc, token.Role), JsonOptions);
    }

    private static async Task<IResult> RevokeTokensAsync(
        ClaimsPrincipal user, ClinicDbContext db, CancellationToken ct)
    {
        if (!Guid.TryParse(user.FindFirst("sub")?.Value, out var userId))
            return Problem(401, "unauthenticated", "Send a valid bearer token.");

        var updated = await db.Users
            .Where(candidate => candidate.Id == userId)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(candidate => candidate.TokenVersion, candidate => candidate.TokenVersion + 1),
                ct)
            .WaitAsync(ct);
        return updated == 0
            ? Problem(404, "user_not_found", "No user with that id.")
            : Results.NoContent();
    }

    private static async Task<IResult> CreateSlotAsync(
        HttpRequest request, ClinicDbContext db, SlotSearchCache cache, CancellationToken ct)
    {
        SlotRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<SlotRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null || parsed.DoctorId == Guid.Empty || parsed.StartsAtUtc == default)
            return Problem(400, "invalid_body", "Body must contain doctorId and startsAtUtc.");

        if (!await db.Doctors.AnyAsync(doctor => doctor.Id == parsed.DoctorId, ct).WaitAsync(ct))
            return Problem(404, "doctor_not_found", "No doctor with that id.");

        var startsAtUtc = parsed.StartsAtUtc.Kind switch
        {
            DateTimeKind.Utc => parsed.StartsAtUtc,
            DateTimeKind.Local => parsed.StartsAtUtc.ToUniversalTime(),
            _ => DateTime.SpecifyKind(parsed.StartsAtUtc, DateTimeKind.Utc),
        };
        var slot = new Slot(ClinicId.New(), parsed.DoctorId, startsAtUtc, false);
        db.Slots.Add(slot);
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        request.HttpContext.Response.Headers["X-Slot-Version"] =
            (await cache.InvalidateAsync()).ToString(CultureInfo.InvariantCulture);
        return Results.Json(
            new SlotResponse(slot.Id, slot.DoctorId, slot.StartsAtUtc),
            JsonOptions,
            statusCode: 201);
    }

    private static async Task<IResult> GetSlotsAsync(
        HttpRequest request,
        SlotSearchCache cache,
        FeatureFlags flags,
        ClinicTime clinicTime,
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
        if (!TryParseMinVersion(request.Query["minVersion"].ToString(), out var minVersion))
            return Problem(400, "invalid_min_version", "minVersion must be a non-negative integer.");

        DateTime? cutoffUtc = null;
        // the cohort is the doctor, so the rule can roll out one doctor at a time
        if (flags.IsOn("SameDayCutoff", doctorId?.ToString() ?? "all"))
        {
            var hours = flags.GetInt("SameDayCutoff", "Hours", 2);
            cutoffUtc = clinicTime.UtcNow.AddHours(hours);
        }

        var result = await cache.SearchAsync(
            new SlotSearchQuery(date, doctorId, page, pageSize, cutoffUtc), minVersion, ct);
        var response = request.HttpContext.Response;
        response.Headers.ETag = result.ETag;
        response.Headers["X-Slot-Version"] = result.Version.ToString(CultureInfo.InvariantCulture);
        response.Headers["X-Cache"] = result.CacheStatus;
        response.Headers.CacheControl = cache.CacheControl;
        response.Headers["CDN-Cache-Control"] = cache.EdgeCacheControl;
        response.Headers.Vary = "Accept-Encoding";
        if (IsNotModified(request.Headers.IfNoneMatch.ToString(), result.ETag))
            return Results.StatusCode(StatusCodes.Status304NotModified);

        return Results.Text(result.Body, "application/json", Encoding.UTF8);
    }

    private static async Task<IResult> GetBookingAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicReadDbContext db,
        ClinicDbContext writeDb,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        var booking = await db.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(booking => booking.Id == id, ct)
            .WaitAsync(ct);
        if (booking is null || (!IsStaff(user) && booking.PatientId != PatientId(user)))
            return Problem(404, "booking_not_found", "No booking with that id.");
        AuditTrail.Add(
            writeDb, request, user, clinicTime.UtcNow, "booking.viewed", "Booking", booking.Id, booking.PatientId);
        await writeDb.SaveChangesAsync(ct).WaitAsync(ct);
        request.HttpContext.Response.Headers.ETag = FormatETag(booking.Version);
        return Results.Json(
            new BookingResponse(booking.Id, booking.SlotId, booking.PatientId, booking.CreatedAtUtc),
            JsonOptions);
    }

    private static async Task<IResult> RescheduleBookingAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        SlotSearchCache cache,
        ClinicTime clinicTime,
        BookingAbuseGuard abuse,
        CancellationToken ct)
    {
        BookingRescheduleRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<BookingRescheduleRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null || parsed.SlotId == Guid.Empty)
            return Problem(400, "invalid_body", "Body must contain slotId.");
        var newSlotId = parsed.SlotId;
        var ifMatch = request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(ifMatch))
            return Problem(428, "precondition_required", "Send If-Match with the booking ETag.");
        if (!TryParseIfMatch(ifMatch, out var expectedVersion))
            return Problem(400, "invalid_if_match", "If-Match must be the booking ETag.");

        var booking = await db.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(booking => booking.Id == id, ct)
            .WaitAsync(ct);
        if (booking is null || (!IsStaff(user) && booking.PatientId != PatientId(user)))
            return Problem(404, "booking_not_found", "No booking with that id.");
        if (booking.SlotId == newSlotId)
            return Problem(400, "same_slot", "The booking is already on that slot.");
        var targetSlot = await db.Slots.AsNoTracking()
            .SingleOrDefaultAsync(slot => slot.Id == newSlotId, ct)
            .WaitAsync(ct);
        if (targetSlot is null)
            return Problem(404, "slot_not_found", "No slot with that id.");

        if (!IsStaff(user))
        {
            var attemptDenial = await abuse.RecordBookingAttemptAsync(booking.PatientId, newSlotId, ct);
            if (attemptDenial is not null)
                return Deny(request, attemptDenial);
        }

        return await TransactionRetry.RunAsync(async () =>
        {
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            try
            {
                var now = clinicTime.UtcNow;
                await abuse.LockPatientAsync(booking.PatientId, ct);
                var currentTarget = await db.Slots.AsNoTracking()
                    .SingleAsync(slot => slot.Id == newSlotId, ct)
                    .WaitAsync(ct);
                if (currentTarget.StartsAtUtc > now
                    && await abuse.IsAtActiveBookingLimitAsync(booking.PatientId, id, ct))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "booking_limit_reached", "This patient already has the maximum number of active bookings.");
                }

                var holdDenial = await abuse.CheckReleasedSlotHoldAsync(currentTarget, booking.PatientId, ct);
                if (holdDenial is not null)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Deny(request, holdDenial);
                }

                var claimed = await db.Slots
                    .Where(slot => slot.Id == newSlotId && !slot.IsBooked)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(slot => slot.IsBooked, true)
                        .SetProperty(slot => slot.ReleasedAtUtc, (DateTime?)null), ct)
                    .WaitAsync(ct);
                if (claimed == 0)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "slot_unavailable", "That slot is already booked.");
                }

                var updated = await db.Bookings
                    .Where(existing => existing.Id == id && existing.Version == expectedVersion)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(existing => existing.SlotId, newSlotId)
                        .SetProperty(existing => existing.SlotStartsAtUtc, currentTarget.StartsAtUtc)
                        .SetProperty(existing => existing.Version, existing => existing.Version + 1), ct)
                    .WaitAsync(ct);
                if (updated == 0)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(412, "version_mismatch", "The booking changed. Fetch it and retry.");
                }

                await db.Slots
                    .Where(slot => slot.Id == booking.SlotId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(slot => slot.IsBooked, false)
                        .SetProperty(slot => slot.ReleasedAtUtc, now), ct)
                    .WaitAsync(ct);
                AuditTrail.Add(
                    db, request, user, now, "booking.rescheduled", "Booking", id, booking.PatientId,
                    new { oldSlotId = booking.SlotId, newSlotId });
                await db.SaveChangesAsync(ct).WaitAsync(ct);
                await transaction.CommitAsync(ct).WaitAsync(ct);

                request.HttpContext.Response.Headers.ETag = FormatETag(expectedVersion + 1);
                request.HttpContext.Response.Headers["X-Slot-Version"] =
                    (await cache.InvalidateAsync()).ToString(CultureInfo.InvariantCulture);
                return Results.Json(
                    new BookingResponse(id, newSlotId, booking.PatientId, booking.CreatedAtUtc),
                    JsonOptions);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" } violation)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return Problem(409, "slot_unavailable", "That slot is already booked.");
            }
        }, () => db.ChangeTracker.Clear(), ct);
    }

    private static async Task<IResult> CreateBookingAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        SlotSearchCache cache,
        ClinicTime clinicTime,
        BookingAbuseGuard abuse,
        CancellationToken ct)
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
        if (parsed.PatientId != PatientId(user))
            return Problem(403, "forbidden", "Bookings can only be created for the authenticated patient.");
        var body = parsed;

        var hash = RequestHash(body);
        var existing = await db.IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(record => record.Key == key, ct)
            .WaitAsync(ct);
        if (existing is not null)
            return Replay(existing, hash);

        var attemptDenial = await abuse.RecordBookingAttemptAsync(body.PatientId, body.SlotId, ct);
        if (attemptDenial is not null)
            return Deny(request, attemptDenial);

        var slot = await db.Slots.AsNoTracking()
            .SingleOrDefaultAsync(slot => slot.Id == body.SlotId, ct)
            .WaitAsync(ct);
        if (slot is null)
            return Problem(404, "slot_not_found", "No slot with that id.");

        var patientExists = await db.Patients.AnyAsync(patient => patient.Id == body.PatientId, ct).WaitAsync(ct);
        if (!patientExists)
            return Problem(404, "patient_not_found", "No patient with that id.");

        return await TransactionRetry.RunAsync(async () =>
        {
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            try
            {
                await abuse.LockPatientAsync(body.PatientId, ct);
                if (await abuse.IsAtActiveBookingLimitAsync(body.PatientId, null, ct))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "booking_limit_reached", "This patient already has the maximum number of active bookings.");
                }

                var currentSlot = await db.Slots.AsNoTracking()
                    .SingleAsync(slot => slot.Id == body.SlotId, ct)
                    .WaitAsync(ct);
                var holdDenial = await abuse.CheckReleasedSlotHoldAsync(currentSlot, body.PatientId, ct);
                if (holdDenial is not null)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Deny(request, holdDenial);
                }

                var claimed = await db.Slots
                    .Where(slot => slot.Id == body.SlotId && !slot.IsBooked)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(slot => slot.IsBooked, true)
                        .SetProperty(slot => slot.ReleasedAtUtc, (DateTime?)null), ct)
                    .WaitAsync(ct);
                if (claimed == 0)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "slot_unavailable", "That slot is already booked.");
                }

                var now = clinicTime.UtcNow;
                var booking = new Booking(
                    ClinicId.New(), body.SlotId, body.PatientId, now, currentSlot.StartsAtUtc);
                db.Bookings.Add(booking);

                var response = new BookingResponse(booking.Id, booking.SlotId, booking.PatientId, booking.CreatedAtUtc);
                var json = JsonSerializer.Serialize(response, JsonOptions);
                db.IdempotencyRecords.Add(
                    new IdempotencyRecord(ClinicId.New(), key, hash, 201, json, now));
                AuditTrail.Add(
                    db, request, user, now, "booking.created", "Booking", booking.Id, booking.PatientId,
                    new { booking.SlotId });

                await db.SaveChangesAsync(ct).WaitAsync(ct);
                await transaction.CommitAsync(ct).WaitAsync(ct);
                ClinicMetrics.BookingsCreated.Add(1);
                request.HttpContext.Response.Headers.ETag = FormatETag(booking.Version);
                request.HttpContext.Response.Headers["X-Slot-Version"] =
                    (await cache.InvalidateAsync()).ToString(CultureInfo.InvariantCulture);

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
        }, () => db.ChangeTracker.Clear(), ct);
    }

    private static async Task<IResult> JoinWaitlistAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        WaitlistRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<WaitlistRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null || parsed.PatientId == Guid.Empty || parsed.DoctorId == Guid.Empty)
            return Problem(400, "invalid_body", "Body must contain patientId and doctorId.");
        if (parsed.PatientId != PatientId(user))
            return Problem(403, "forbidden", "Waitlist entries can only be created for the authenticated patient.");
        if (!await db.Patients.AnyAsync(patient => patient.Id == parsed.PatientId, ct).WaitAsync(ct))
            return Problem(404, "patient_not_found", "No patient with that id.");
        if (!await db.Doctors.AnyAsync(doctor => doctor.Id == parsed.DoctorId, ct).WaitAsync(ct))
            return Problem(404, "doctor_not_found", "No doctor with that id.");

        var now = clinicTime.UtcNow;
        var entry = new WaitlistEntry(ClinicId.New(), parsed.PatientId, parsed.DoctorId, now);
        db.Waitlist.Add(entry);
        AuditTrail.Add(
            db, request, user, now, "waitlist.joined", "WaitlistEntry", entry.Id, entry.PatientId,
            new { entry.DoctorId });
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        return Results.Json(
            new WaitlistResponse(entry.Id, entry.PatientId, entry.DoctorId, entry.CreatedAtUtc),
            JsonOptions,
            statusCode: 201);
    }

    private static async Task<IResult> ReplayDeadLetterAsync(
        Guid id, WaitlistOutbox outbox, CancellationToken ct) =>
        await outbox.ReplayAsync(id, ct)
            ? Results.NoContent()
            : Problem(404, "dead_letter_not_found", "No dead letter with that id.");

    private static async Task<IResult> CancelBookingAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        SlotSearchCache cache,
        ClinicTime clinicTime,
        BookingAbuseGuard abuse,
        CancellationToken ct)
    {
        var traceParent = request.Headers["traceparent"].ToString();
        if (string.IsNullOrWhiteSpace(traceParent))
            traceParent = Activity.Current?.Id;
        if (string.IsNullOrWhiteSpace(traceParent))
            traceParent = null;

        var booking = await db.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(booking => booking.Id == id, ct)
            .WaitAsync(ct);
        if (booking is null || (!IsStaff(user) && booking.PatientId != PatientId(user)))
            return Problem(404, "booking_not_found", "No booking with that id.");

        if (!IsStaff(user))
        {
            var cancellationDenial = await abuse.RecordCancellationAsync(booking.PatientId, booking.SlotId, ct);
            if (cancellationDenial is not null)
                return Deny(request, cancellationDenial);
        }

        var now = clinicTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        try
        {
            var deleted = await db.Bookings
                .Where(existing => existing.Id == id && existing.SlotStartsAtUtc == booking.SlotStartsAtUtc)
                .ExecuteDeleteAsync(ct)
                .WaitAsync(ct);
            if (deleted == 0)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return Problem(404, "booking_not_found", "No booking with that id.");
            }

            var slot = await db.Slots.AsNoTracking()
                .SingleAsync(slot => slot.Id == booking.SlotId, ct)
                .WaitAsync(ct);
            await db.Slots
                .Where(existing => existing.Id == booking.SlotId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(existing => existing.IsBooked, false)
                    .SetProperty(existing => existing.ReleasedAtUtc, now), ct)
                .WaitAsync(ct);

            var doctorName = await db.Doctors.AsNoTracking()
                .Where(doctor => doctor.Id == slot.DoctorId)
                .Select(doctor => doctor.FullName ?? "Doctor")
                .SingleAsync(ct)
                .WaitAsync(ct);
            var waitlist = await db.Waitlist.AsNoTracking()
                .Where(entry => entry.DoctorId == slot.DoctorId)
                .ToListAsync(ct)
                .WaitAsync(ct);
            var patientIds = waitlist.Select(entry => entry.PatientId).ToList();
            var patients = await db.Patients.AsNoTracking()
                .Where(patient => patientIds.Contains(patient.Id))
                .ToDictionaryAsync(patient => patient.Id, ct)
                .WaitAsync(ct);

            foreach (var entry in waitlist)
            {
                if (!patients.TryGetValue(entry.PatientId, out var patient))
                    continue;
                var notification = new WaitlistNotification(
                    patient.Id, patient.Email, patient.Name, doctorName, slot.StartsAtUtc);
                db.OutboxMessages.Add(new OutboxMessage(
                    ClinicId.New(),
                    "waitlist.slot_opened",
                    JsonSerializer.Serialize(notification, JsonOptions),
                    now,
                    traceParent));
            }

            AuditTrail.Add(
                db, request, user, now, "booking.cancelled", "Booking", booking.Id, booking.PatientId,
                new { booking.SlotId });

            await db.SaveChangesAsync(ct).WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            request.HttpContext.Response.Headers["X-Slot-Version"] =
                (await cache.InvalidateAsync()).ToString(CultureInfo.InvariantCulture);
            return Results.NoContent();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" } violation)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(409, "booking_conflict", "The booking could not be cancelled. Retry the request.");
        }
    }

    private static async Task<IResult> StartBookingArchiveAsync(
        BookingArchive archive,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        var jobs = await archive
            .EnqueueDueAsync(clinicTime.UtcNow, ct)
            .WaitAsync(ct);
        return Results.Json(
            new BookingArchiveStartResponse(jobs.Select(ToArchiveJobResponse).ToList()),
            JsonOptions,
            statusCode: StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> GetBookingArchiveJobAsync(
        Guid id, ClinicDbContext db, CancellationToken ct)
    {
        var job = await db.BookingArchiveJobs.AsNoTracking()
            .SingleOrDefaultAsync(job => job.Id == id, ct)
            .WaitAsync(ct);
        return job is null
            ? Problem(404, "archive_job_not_found", "No archive job with that id.")
            : Results.Json(ToArchiveJobResponse(job), JsonOptions);
    }

    private static BookingArchiveJobResponse ToArchiveJobResponse(BookingArchiveJob job) =>
        new(
            job.Id,
            job.MonthStartUtc,
            job.Status,
            job.TotalRows,
            job.MovedRows,
            job.RequestedAtUtc,
            job.StartedAtUtc,
            job.CompletedAtUtc,
            job.Error);

    private static async Task<IResult> AskAssistantAsync(
        HttpRequest request,
        ClinicReadDbContext db,
        FeatureFlags flags,
        GroqAssistant assistant,
        AssistantBudget budget,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        AssistantRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<AssistantRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (string.IsNullOrWhiteSpace(parsed?.Message) || parsed.Message.Length > assistant.MaxInputChars)
            return Problem(400, "invalid_message", $"Body must contain a message of at most {assistant.MaxInputChars} characters.");
        if (AssistantGuardrails.IsPromptInjection(parsed.Message))
            return Problem(400, "message_rejected", AssistantGuardrails.InjectionRefusal);
        if (!assistant.IsConfigured)
        {
            return await FallbackOrUnavailableAsync(
                parsed.Message, db, flags, clinicTime, ct,
                () => Problem(503, "assistant_unconfigured", "The assistant is not configured on this service."));
        }

        var caller = TrafficCaller.Key(request);
        if (await budget.IsExhaustedAsync(caller, ct))
        {
            request.HttpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(budget.TimeUntilReset().TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Problem(429, "assistant_budget_exhausted", "The assistant's daily token budget for this caller is used up.");
        }

        string reply;
        try
        {
            reply = await assistant.AskAsync(
                parsed.Message,
                (name, arguments) => name == "search_slots"
                    ? SearchSlotsToolAsync(arguments, db, flags, clinicTime, ct)
                    : SearchClinicInfoToolAsync(arguments, db, ct),
                ct,
                (tokens, usageCt) => budget.RecordAsync(caller, tokens, usageCt));
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
        {
            return await FallbackOrUnavailableAsync(
                parsed.Message, db, flags, clinicTime, ct,
                () => Problem(503, "assistant_unavailable", "The assistant could not be reached. Try again shortly."));
        }

        return Results.Json(new AssistantResponse(reply), JsonOptions);
    }

    // when the model is down, a message naming an ISO date can still be answered by plain slot search
    private static async Task<IResult> FallbackOrUnavailableAsync(
        string message,
        ClinicReadDbContext db,
        FeatureFlags flags,
        ClinicTime clinicTime,
        CancellationToken ct,
        Func<IResult> unavailable)
    {
        var match = Regex.Match(message, @"\b\d{4}-\d{2}-\d{2}\b");
        if (!match.Success || !TryParseDate(match.Value, out var date))
            return unavailable();

        var dateText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var json = await SearchSlotsToolAsync($"{{\"date\":\"{dateText}\"}}", db, flags, clinicTime, ct);
        var slots = JsonSerializer.Deserialize<List<SlotResponse>>(json, JsonOptions) ?? [];
        var reply = slots.Count == 0
            ? $"The assistant is unavailable. No slots are available on {dateText}."
            : $"The assistant is unavailable. Available slots on {dateText}: "
                + string.Join(", ", slots.Select(slot =>
                    slot.StartsAtUtc.ToString("HH:mm", CultureInfo.InvariantCulture) + " UTC"));
        return Results.Json(new AssistantResponse(reply, Fallback: true), JsonOptions);
    }

    // cosine-nearest clinic policy documents; the local embedder is lexical, so unrelated questions miss the threshold
    private static async Task<string> SearchClinicInfoToolAsync(
        string arguments, ClinicReadDbContext db, CancellationToken ct)
    {
        string? query = null;
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.TryGetProperty("query", out var queryElement))
                query = queryElement.GetString();
        }
        catch (JsonException)
        {
            return "{\"error\":\"invalid_arguments\"}";
        }

        if (string.IsNullOrWhiteSpace(query))
            return "{\"error\":\"query is required\"}";
        if (query.Length > 500)
            query = query[..500];

        var embedding = TextEmbedder.Embed(query);
        var matches = await db.ClinicDocuments.AsNoTracking()
            .Select(document => new
            {
                document.Title,
                document.Content,
                Distance = document.Embedding.CosineDistance(embedding),
            })
            .OrderBy(match => match.Distance)
            .Take(3)
            .ToListAsync(ct)
            .WaitAsync(ct);
        var relevant = matches
            .Where(match => match.Distance <= 0.65)
            .Select(match => new { match.Title, match.Content })
            .ToList();
        return JsonSerializer.Serialize(relevant, JsonOptions);
    }

    // the only data the model can reach: the same availability rule as GET /slots, capped at one page
    private static async Task<string> SearchSlotsToolAsync(
        string arguments,
        ClinicReadDbContext db,
        FeatureFlags flags,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        string? dateText = null;
        string? doctorText = null;
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.TryGetProperty("date", out var dateElement))
                dateText = dateElement.GetString();
            if (document.RootElement.TryGetProperty("doctorId", out var doctorElement))
                doctorText = doctorElement.GetString();
        }
        catch (JsonException)
        {
            return "{\"error\":\"invalid_arguments\"}";
        }

        if (!TryParseDate(dateText ?? "", out var date))
            return "{\"error\":\"date must be yyyy-MM-dd\"}";
        if (!TryParseOptionalGuid(doctorText ?? "", out var doctorId))
            return "{\"error\":\"doctorId must be a GUID\"}";

        var query = db.Slots.AsNoTracking()
            .Where(slot => !slot.IsBooked)
            .OnDate(date, clinicTime);
        if (doctorId is not null)
            query = query.Where(slot => slot.DoctorId == doctorId);
        if (flags.IsOn("SameDayCutoff", doctorId?.ToString() ?? "all"))
        {
            var hours = flags.GetInt("SameDayCutoff", "Hours", 2);
            query = query.NotBefore(clinicTime.UtcNow.AddHours(hours));
        }

        var items = await query
            .OrderBy(slot => slot.StartsAtUtc)
            .Take(20)
            .Select(slot => new SlotResponse(slot.Id, slot.DoctorId, slot.StartsAtUtc))
            .ToListAsync(ct)
            .WaitAsync(ct);
        return JsonSerializer.Serialize(items, JsonOptions);
    }

    private static IResult Replay(IdempotencyRecord record, string hash) =>
        record.RequestHash == hash
            ? Results.Text(record.Body, "application/json", statusCode: record.StatusCode)
            : Problem(409, "idempotency_conflict", "This key was used for a different request.");

    private static Guid? PatientId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(ClinicAuth.PatientIdClaim)?.Value, out var id) ? id : null;

    private static bool IsStaff(ClaimsPrincipal user) => user.IsInRole(ClinicAuth.StaffRole);

    private static IResult Deny(HttpRequest request, BookingDenial denial)
    {
        if (denial.RetryAfterSeconds > 0)
        {
            request.HttpContext.Response.Headers.RetryAfter =
                denial.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        }
        return Problem(denial.StatusCode, denial.Code, denial.Detail);
    }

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

    private static bool TryParseMinVersion(string value, out long minVersion)
    {
        minVersion = 0;
        return string.IsNullOrWhiteSpace(value) ||
               (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out minVersion) &&
                minVersion >= 0);
    }

    private static bool IsNotModified(string ifNoneMatch, string etag)
    {
        if (string.IsNullOrWhiteSpace(ifNoneMatch))
            return false;
        return ifNoneMatch.Split(',')
            .Select(tag => tag.Trim())
            .Any(tag => tag == "*" || tag == etag);
    }

    private static string FormatETag(long version) => $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";

    private static bool TryParseIfMatch(string value, out long version)
    {
        version = 0;
        var tag = value.Split(',')[0].Trim();
        if (tag.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
            return false;
        if (tag.StartsWith('"') && tag.EndsWith('"'))
            tag = tag[1..^1];
        return long.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version > 0;
    }
}
