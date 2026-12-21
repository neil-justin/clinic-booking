using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Data;

/// <summary>
/// Same model as <see cref="ClinicDbContext"/>, opened with the read-only database role;
/// slot search uses it so a query bug cannot write.
/// </summary>
public sealed class ClinicReadDbContext(DbContextOptions<ClinicReadDbContext> options)
    : ClinicContextBase<ClinicReadDbContext>(options);
