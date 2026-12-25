using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using ClinicApi.Waitlist;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClinicApi.IntegrationTests;

public class PiiLogsTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public PiiLogsTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task LoginBookingAndWaitlistNotification_DoNotWritePatientPiiToLogs()
    {
        var patientId = ClinicId.New();
        var doctorId = ClinicId.New();
        var slotId = ClinicId.New();
        var userId = ClinicId.New();
        var patientName = "PII Patient Name";
        var email = $"pii-{patientId:N}@example.test";
        const string password = "correct horse battery staple";
        var slotStart = DateTime.UtcNow.AddDays(30);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Doctors.Add(new Doctor(doctorId, "Dr Pii"));
            db.Patients.Add(new Patient(patientId, patientName, email));
            db.Slots.Add(new Slot(slotId, doctorId, slotStart, false));
            db.Users.Add(new ClinicUser(userId, email, ClinicAuth.PatientRole, patientId, PasswordHasher.Hash(password)));
            await db.SaveChangesAsync();
        }
        using var client = _factory.CreateClient();

        var wrong = await client.PostAsJsonAsync("/v1/auth/token", new { email, password = "wrong-password" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        var login = await client.PostAsJsonAsync("/v1/auth/token", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var booking = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId, patientId }),
        };
        booking.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var booked = await client.SendAsync(booking);
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var waitlisted = await client.PostAsJsonAsync("/v1/waitlist", new { patientId, doctorId });
        Assert.Equal(HttpStatusCode.Created, waitlisted.StatusCode);

        var logger = new CaptureLogger<LogNotificationSender>();
        var sender = new LogNotificationSender(logger);
        await sender.SendAsync(
            new WaitlistNotification(patientId, email, patientName, "Dr Pii", slotStart),
            CancellationToken.None);

        var logs = string.Join('\n', logger.Messages);
        Assert.Contains("Waitlist notification for", logs, StringComparison.Ordinal);
        Assert.DoesNotContain(email, logs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(patientName, logs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(password, logs, StringComparison.Ordinal);
        Assert.DoesNotContain(token, logs, StringComparison.Ordinal);
    }

    private sealed class CaptureLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var line = formatter(state, exception);
            if (state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                line += " " + string.Join(
                    " ", values.Select(pair => pair.Value?.ToString() ?? ""));
            }
            Messages.Add(line);
        }
    }
}
