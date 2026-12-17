using ClinicApi;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ClinicApi.IntegrationTests;

public class ExpandContractMigrationTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public ExpandContractMigrationTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task OldVersionInsert_FillsFullName()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var id = ClinicId.New();

        await db.Database.ExecuteSqlRawAsync(
            """INSERT INTO "Doctors" ("Id", "Name") VALUES ({0}, {1})""", id, "Dr Old");

        var doctor = await db.Doctors.AsNoTracking().SingleAsync(doctor => doctor.Id == id);
        Assert.Equal("Dr Old", doctor.FullName);
    }

    [Fact]
    public async Task NewVersionInsert_FillsName()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var id = ClinicId.New();
        db.Doctors.Add(new Doctor(id, "Dr New"));
        await db.SaveChangesAsync();

        var name = await db.Database
            .SqlQueryRaw<string>("""SELECT "Name" AS "Value" FROM "Doctors" WHERE "Id" = {0}""", id)
            .SingleAsync();
        Assert.Equal("Dr New", name);
    }

    [Fact]
    public async Task Update_KeepsBothColumnsInSync()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var id = ClinicId.New();
        db.Doctors.Add(new Doctor(id, "Dr Before"));
        await db.SaveChangesAsync();

        await db.Database.ExecuteSqlRawAsync(
            """UPDATE "Doctors" SET "FullName" = {0} WHERE "Id" = {1}""", "Dr After", id);

        var name = await db.Database
            .SqlQueryRaw<string>("""SELECT "Name" AS "Value" FROM "Doctors" WHERE "Id" = {0}""", id)
            .SingleAsync();
        Assert.Equal("Dr After", name);
    }
}

public class ContractDoctorFullNameTests
{
    [Fact]
    public async Task Contract_DropsNameAndRequiresFullName()
    {
        using var factory = new ClinicApiFactory();
        var id = ClinicId.New();

        using (var scope = factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Doctors.Add(new Doctor(id, "Dr Kept"));
            await db.SaveChangesAsync();

            var sql = await File.ReadAllTextAsync(
                Path.Combine(RepoRoot(), "src", "ClinicApi", "Data", "Migrations", "ContractDoctorFullName.sql"));
            await db.Database.ExecuteSqlRawAsync(sql);

            var doctor = await db.Doctors.AsNoTracking().SingleAsync(doctor => doctor.Id == id);
            Assert.Equal("Dr Kept", doctor.FullName);

            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(
                """INSERT INTO "Doctors" ("Id", "Name") VALUES ({0}, {1})""", ClinicId.New(), "Dr Old"));
            Assert.Equal("42703", error.SqlState);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ClinicBooking.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
