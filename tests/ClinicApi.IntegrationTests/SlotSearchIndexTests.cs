using ClinicApi.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class SlotSearchIndexTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public SlotSearchIndexTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task SlotSearchPlans_UsePartialAvailabilityIndexes()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SET LOCAL enable_seqscan = off");

        var allDoctors = await ExplainAsync(
            db,
            """
            SELECT "Id", "DoctorId", "StartsAtUtc"
            FROM "Slots"
            WHERE NOT "IsBooked"
              AND "StartsAtUtc" >= TIMESTAMPTZ '2027-01-15 00:00:00+00'
              AND "StartsAtUtc" < TIMESTAMPTZ '2027-01-16 00:00:00+00'
            ORDER BY "StartsAtUtc"
            LIMIT 20
            """);
        var oneDoctor = await ExplainAsync(
            db,
            """
            SELECT "Id", "DoctorId", "StartsAtUtc"
            FROM "Slots"
            WHERE NOT "IsBooked"
              AND "DoctorId" = '11111111-1111-1111-1111-111111111111'
              AND "StartsAtUtc" >= TIMESTAMPTZ '2027-01-15 00:00:00+00'
              AND "StartsAtUtc" < TIMESTAMPTZ '2027-01-16 00:00:00+00'
            ORDER BY "StartsAtUtc"
            LIMIT 20
            """);
        await transaction.RollbackAsync();

        Assert.Contains(allDoctors, line => line.Contains("IX_Slots_Available_StartsAtUtc"));
        Assert.Contains(oneDoctor, line => line.Contains("IX_Slots_Available_DoctorId_StartsAtUtc"));
    }

    private static async Task<List<string>> ExplainAsync(ClinicDbContext db, string query)
    {
        var command = db.Database.GetDbConnection().CreateCommand();
        await using (command)
        {
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = "EXPLAIN (FORMAT TEXT) " + query;
            await using var reader = await command.ExecuteReaderAsync();
            var lines = new List<string>();
            while (await reader.ReadAsync())
                lines.Add(reader.GetString(0));
            return lines;
        }
    }
}
