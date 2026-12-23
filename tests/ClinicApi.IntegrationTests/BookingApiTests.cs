using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace ClinicApi.IntegrationTests;

public sealed class ClinicApiFactory : IDisposable
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg19")
        .Build();
    private readonly RedisContainer _redis = new RedisBuilder("redis:7.4-alpine").Build();
    private readonly WebApplicationFactory<Program> _factory;

    public ClinicApiFactory()
    {
        _postgres.StartAsync().GetAwaiter().GetResult();
        _redis.StartAsync().GetAwaiter().GetResult();
        var readerConnectionString = CreateReaderRole();

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Clinic"] = _postgres.GetConnectionString(),
                    ["ConnectionStrings:ClinicReadOnly"] = readerConnectionString,
                    ["ConnectionStrings:Redis"] = _redis.GetConnectionString(),
                    ["Clinic:TimeZone"] = "UTC",
                    ["Outbox:Enabled"] = "false",
                    ["Retention:Enabled"] = "false",
                    ["Archive:Enabled"] = "false",
                    ["Auth:SigningKey"] = TestAuth.SigningKey,
                }));
        });

        // touching Services starts the host, which applies the migrations the app runs at startup
        _ = _factory.Services;
        GrantReaderOnExistingTables();
    }

    // the read-only login exists before the migrations so default privileges cover their tables
    private string CreateReaderRole()
    {
        var builder = new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString());
        using var connection = new NpgsqlConnection(builder.ConnectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE ROLE clinic_reader LOGIN PASSWORD 'clinic_reader';
            GRANT CONNECT ON DATABASE {new NpgsqlCommandBuilder().QuoteIdentifier(builder.Database!)} TO clinic_reader;
            GRANT USAGE ON SCHEMA public TO clinic_reader;
            ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON TABLES TO clinic_reader;
            """;
        command.ExecuteNonQuery();

        builder.Username = "clinic_reader";
        builder.Password = "clinic_reader";
        return builder.ConnectionString;
    }

    private void GrantReaderOnExistingTables()
    {
        using var connection = new NpgsqlConnection(_postgres.GetConnectionString());
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = "GRANT SELECT ON ALL TABLES IN SCHEMA public TO clinic_reader;";
        command.ExecuteNonQuery();
    }

    public HttpClient CreateClient() => _factory.CreateClient();

    public HttpClient CreatePatientClient(Guid patientId) => _factory.CreateClient().AsPatient(patientId);

    public HttpClient CreateStaffClient() => _factory.CreateClient().AsStaff();

    public WebApplicationFactory<Program> CreateHost(
        string environment,
        IDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? configureServices = null) =>
        _factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            if (settings is not null)
            {
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
            }
            if (configureServices is not null)
                builder.ConfigureServices(configureServices);
        });

    public HttpClient CreateClient(
        string environment,
        IDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? configureServices = null) =>
        CreateHost(environment, settings, configureServices).CreateClient();

    public Task PauseDatabaseAsync(CancellationToken ct = default) => _postgres.PauseAsync(ct);

    public Task UnpauseDatabaseAsync(CancellationToken ct = default) => _postgres.UnpauseAsync(ct);

    public IServiceScope CreateScope() => _factory.Services.CreateScope();

    public void Dispose()
    {
        _factory.Dispose();
        _redis.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _postgres.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

public class BookingApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public BookingApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Slots_ReturnsAvailableSlotsPagedByStartTime()
    {
        var seeded = await SeedAsync(slotCount: 3);
        var client = _factory.CreateClient();
        var date = seeded.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var firstPage = await client.GetAsync($"/v1/slots?date={date}&page=1&pageSize=2");
        firstPage.EnsureSuccessStatusCode();
        var first = await firstPage.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(3, first.GetProperty("total").GetInt32());
        Assert.Equal(2, first.GetProperty("items").GetArrayLength());
        Assert.Equal(seeded.SlotIds[0], first.GetProperty("items")[0].GetProperty("id").GetGuid());

        var secondPage = await client.GetAsync($"/v1/slots?date={date}&page=2&pageSize=2");
        secondPage.EnsureSuccessStatusCode();
        var second = await secondPage.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(1, second.GetProperty("items").GetArrayLength());
        Assert.Equal(seeded.SlotIds[2], second.GetProperty("items")[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task SlotSearchLogin_CannotWrite()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicReadDbContext>();

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Slots.ExecuteUpdateAsync(setters => setters.SetProperty(slot => slot.IsBooked, true)));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState);
    }

    [Fact]
    public async Task Booking_ReplaysSameResponseForRepeatedKey()
    {
        var seeded = await SeedAsync();
        var client = _factory.CreatePatientClient(seeded.PatientId);
        var key = Guid.NewGuid().ToString();

        var first = await PostBookingAsync(client, seeded, key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        var bookingId = firstBody.GetProperty("id").GetGuid();

        var second = await PostBookingAsync(client, seeded, key);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(bookingId, secondBody.GetProperty("id").GetGuid());

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.Equal(1, await db.Bookings.CountAsync(booking => booking.SlotId == seeded.SlotIds[0]));
    }

    [Fact]
    public async Task Booking_WithDifferentKeyForBookedSlotConflicts()
    {
        var seeded = await SeedAsync();
        var client = _factory.CreatePatientClient(seeded.PatientId);

        Assert.Equal(HttpStatusCode.Created, (await PostBookingAsync(client, seeded, Guid.NewGuid().ToString())).StatusCode);

        var second = await PostBookingAsync(client, seeded, Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("slot_unavailable", await ProblemCode(second));
    }

    [Fact]
    public async Task Booking_WithoutKeyReturnsProblem()
    {
        var seeded = await SeedAsync();
        var client = _factory.CreatePatientClient(seeded.PatientId);

        var response = await PostBookingAsync(client, seeded, key: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("missing_idempotency_key", await ProblemCode(response));
    }

    [Fact]
    public async Task Slots_InvalidDateReturnsProblem()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/v1/slots?date=not-a-date");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_date", await ProblemCode(response));
    }

    private async Task<Seeded> SeedAsync(int slotCount = 1)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();

        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var slotIds = new List<Guid>();

        db.Doctors.Add(new Doctor(doctorId, "Dr Test"));
        db.Patients.Add(new Patient(patientId, "Test Patient", $"{patientId:N}@example.test"));

        for (var i = 0; i < slotCount; i++)
        {
            var slotId = ClinicId.New();
            var start = date.ToDateTime(new TimeOnly(9 + i, 0), DateTimeKind.Utc);
            db.Slots.Add(new Slot(slotId, doctorId, start, false));
            slotIds.Add(slotId);
        }

        await db.SaveChangesAsync();
        return new Seeded(patientId, slotIds, date);
    }

    private static Task<HttpResponseMessage> PostBookingAsync(
        HttpClient client,
        Seeded seeded,
        string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotIds[0], patientId = seeded.PatientId }),
        };
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);

        return client.SendAsync(request);
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed record Seeded(Guid PatientId, IReadOnlyList<Guid> SlotIds, DateOnly Date);
}
