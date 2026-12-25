using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class AuthApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public AuthApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task ProtectedEndpoint_WithoutToken_Returns401Problem()
    {
        var response = await _factory.CreateClient().GetAsync($"/v1/bookings/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthenticated", await ProblemCode(response));
    }

    [Fact]
    public async Task ExpiredOrForeignToken_Returns401()
    {
        var seeded = await SeedAsync();
        var expired = TestAuth.Token(ClinicAuth.PatientRole, seeded.PatientId, lifetimeMinutes: -5);
        var foreign = TestAuth.Token(
            ClinicAuth.PatientRole, seeded.PatientId, signingKey: "another-signing-key-at-least-32-bytes");

        foreach (var token in new[] { expired, foreign })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/bookings/00000000-0000-0000-0000-000000000001");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var response = await _factory.CreateClient().SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Login_WithValidCredentials_ReturnsTokenThatReadsOwnBooking()
    {
        var seeded = await SeedAsync();
        var bookingId = await SeedBookingAsync(seeded);
        var email = $"patient-{seeded.PatientId:N}@example.test";
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Users.Add(new ClinicUser(
                ClinicId.New(), email, ClinicAuth.PatientRole, seeded.PatientId,
                PasswordHasher.Hash("correct horse battery staple")));
            await db.SaveChangesAsync();
        }

        var login = await _factory.CreateClient().PostAsJsonAsync(
            "/v1/auth/token",
            new { email, password = "correct horse battery staple" });

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(ClinicAuth.PatientRole, body.GetProperty("role").GetString());
        var token = body.GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/bookings/{bookingId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token!);
        var booking = await _factory.CreateClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, booking.StatusCode);
    }

    [Fact]
    public async Task Login_WithWrongCredentials_Returns401()
    {
        var seeded = await SeedAsync();
        var email = $"wrong-{seeded.PatientId:N}@example.test";
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Users.Add(new ClinicUser(
                ClinicId.New(), email, ClinicAuth.PatientRole, seeded.PatientId,
                PasswordHasher.Hash("right-password")));
            await db.SaveChangesAsync();
        }

        var wrongPassword = await _factory.CreateClient().PostAsJsonAsync(
            "/v1/auth/token", new { email, password = "wrong-password" });
        var unknownEmail = await _factory.CreateClient().PostAsJsonAsync(
            "/v1/auth/token", new { email = $"missing-{email}", password = "right-password" });

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal("invalid_credentials", await ProblemCode(wrongPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, unknownEmail.StatusCode);
        Assert.Equal("invalid_credentials", await ProblemCode(unknownEmail));
    }

    [Fact]
    public async Task Patient_CannotBookOrJoinWaitlistForAnotherPatient()
    {
        var seeded = await SeedAsync();
        var otherPatientId = await SeedPatientAsync();
        var client = _factory.CreatePatientClient(seeded.PatientId);

        using var bookingRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotId, patientId = otherPatientId }),
        };
        bookingRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var booking = await client.SendAsync(bookingRequest);
        var waitlist = await client.PostAsJsonAsync(
            "/v1/waitlist", new { patientId = otherPatientId, doctorId = seeded.DoctorId });

        Assert.Equal(HttpStatusCode.Forbidden, booking.StatusCode);
        Assert.Equal("forbidden", await ProblemCode(booking));
        Assert.Equal(HttpStatusCode.Forbidden, waitlist.StatusCode);
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.False(await db.Bookings.AnyAsync(b => b.PatientId == otherPatientId));
        Assert.False(await db.Waitlist.AnyAsync(w => w.PatientId == otherPatientId));
    }

    [Fact]
    public async Task Patient_CannotReadOrCancelAnotherPatientsBooking()
    {
        var owner = await SeedAsync();
        var strangerId = await SeedPatientAsync();
        var bookingId = await SeedBookingAsync(owner);
        var stranger = _factory.CreatePatientClient(strangerId);

        var read = await stranger.GetAsync($"/v1/bookings/{bookingId}");
        var cancel = await stranger.DeleteAsync($"/v1/bookings/{bookingId}");

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.True(await db.Bookings.AnyAsync(b => b.Id == bookingId));
        Assert.True((await db.Slots.SingleAsync(s => s.Id == owner.SlotId)).IsBooked);
    }

    [Fact]
    public async Task Staff_CanCreateSlotAndReadAnyBooking()
    {
        var seeded = await SeedAsync();
        var bookingId = await SeedBookingAsync(seeded);
        var staff = _factory.CreateStaffClient();
        var start = DateTime.UtcNow.AddDays(40);

        var created = await staff.PostAsJsonAsync(
            "/v1/slots", new { doctorId = seeded.DoctorId, startsAtUtc = start });
        var booking = await staff.GetAsync($"/v1/bookings/{bookingId}");

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, booking.StatusCode);
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.True(await db.Slots.AnyAsync(s => s.DoctorId == seeded.DoctorId && s.StartsAtUtc == start));
    }

    [Fact]
    public async Task Patient_CannotManageScheduleOrReplayDeadLetter()
    {
        var seeded = await SeedAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);

        var slot = await patient.PostAsJsonAsync(
            "/v1/slots", new { doctorId = seeded.DoctorId, startsAtUtc = DateTime.UtcNow.AddDays(41) });
        var replay = await patient.PostAsync(
            $"/v1/outbox/dead-letters/{Guid.NewGuid()}/replay", content: null);

        Assert.Equal(HttpStatusCode.Forbidden, slot.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, replay.StatusCode);
    }

    [Fact]
    public async Task Staff_CannotBookForPatients()
    {
        var seeded = await SeedAsync();
        var staff = _factory.CreateStaffClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotId, patientId = seeded.PatientId }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await staff.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", await ProblemCode(response));
    }

    [Fact]
    public async Task RevokedToken_Returns401_AndNextLoginGetsWorkingToken()
    {
        var seeded = await SeedAsync();
        var email = $"revoke-{seeded.PatientId:N}@example.test";
        const string password = "correct horse battery staple";
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Users.Add(new ClinicUser(
                ClinicId.New(), email, ClinicAuth.PatientRole, seeded.PatientId, PasswordHasher.Hash(password)));
            await db.SaveChangesAsync();
        }
        var client = _factory.CreateClient();

        var login = await client.PostAsJsonAsync("/v1/auth/token", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var firstToken = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        Assert.Equal(HttpStatusCode.NotFound, (await GetBookingAsync(client, firstToken, Guid.NewGuid())).StatusCode);

        var revoke = await RevokeAsync(client, firstToken);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);

        var afterRevoke = await GetBookingAsync(client, firstToken, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Unauthorized, afterRevoke.StatusCode);
        Assert.Equal("unauthenticated", await ProblemCode(afterRevoke));

        var relogin = await client.PostAsJsonAsync("/v1/auth/token", new { email, password });
        Assert.Equal(HttpStatusCode.OK, relogin.StatusCode);
        var secondToken = (await relogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        Assert.Equal(HttpStatusCode.NotFound, (await GetBookingAsync(client, secondToken, Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task Login_OverRateLimit_Returns429AndBlocksCorrectPassword()
    {
        var seeded = await SeedAsync();
        var email = $"throttle-{seeded.PatientId:N}@example.test";
        const string password = "correct horse battery staple";
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Users.Add(new ClinicUser(
                ClinicId.New(), email, ClinicAuth.PatientRole, seeded.PatientId, PasswordHasher.Hash(password)));
            await db.SaveChangesAsync();
        }
        using var host = _factory.CreateHost("Testing", new Dictionary<string, string?>
        {
            ["Auth:LoginRateLimit:PermitLimit"] = "2",
            ["Auth:LoginRateLimit:WindowSeconds"] = "60",
        });
        using var client = host.CreateClient();

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var wrong = await client.PostAsJsonAsync("/v1/auth/token", new { email, password = "wrong-password" });
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        var limited = await client.PostAsJsonAsync("/v1/auth/token", new { email, password });

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("login_rate_limited", await ProblemCode(limited));
        Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);
    }

    private static Task<HttpResponseMessage> GetBookingAsync(HttpClient client, string token, Guid bookingId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/bookings/{bookingId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> RevokeAsync(HttpClient client, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/auth/revoke");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private async Task<Seeded> SeedAsync()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var slotId = ClinicId.New();
        var patientId = ClinicId.New();
        db.Doctors.Add(new Doctor(doctorId, "Dr Auth"));
        db.Patients.Add(new Patient(patientId, "Auth Patient", $"{patientId:N}@example.test"));
        db.Slots.Add(new Slot(slotId, doctorId, DateTime.UtcNow.AddDays(30), false));
        await db.SaveChangesAsync();
        return new Seeded(patientId, doctorId, slotId);
    }

    private async Task<Guid> SeedPatientAsync()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var patientId = ClinicId.New();
        db.Patients.Add(new Patient(patientId, "Other Patient", $"{patientId:N}@example.test"));
        await db.SaveChangesAsync();
        return patientId;
    }

    private async Task<Guid> SeedBookingAsync(Seeded seeded)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var bookingId = ClinicId.New();
        var startsAtUtc = await db.Slots
            .Where(slot => slot.Id == seeded.SlotId)
            .Select(slot => slot.StartsAtUtc)
            .SingleAsync();
        db.Bookings.Add(new Booking(bookingId, seeded.SlotId, seeded.PatientId, DateTime.UtcNow, startsAtUtc));
        await db.SaveChangesAsync();
        await db.Slots
            .Where(slot => slot.Id == seeded.SlotId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(slot => slot.IsBooked, true));
        return bookingId;
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed record Seeded(Guid PatientId, Guid DoctorId, Guid SlotId);
}
