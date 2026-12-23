using System.Security.Claims;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;

namespace ClinicApi.Security;

/// <summary>Adds a patient-data audit row to the caller's DbContext so it commits with the change.</summary>
public static class AuditTrail
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void Add(
        ClinicDbContext db,
        HttpRequest request,
        ClaimsPrincipal user,
        DateTime occurredAtUtc,
        string action,
        string resourceType,
        Guid? resourceId,
        Guid? patientId,
        object? details = null)
    {
        var role = user.IsInRole(ClinicAuth.StaffRole) ? ClinicAuth.StaffRole : ClinicAuth.PatientRole;
        db.AuditLogs.Add(new AuditLog(
            ClinicId.New(),
            occurredAtUtc,
            Guid.TryParse(user.FindFirst("sub")?.Value, out var actorId) ? actorId : null,
            role,
            action,
            resourceType,
            resourceId,
            patientId,
            request.HttpContext.Items[CorrelationIdMiddleware.ItemKey] as string,
            details is null ? null : JsonSerializer.Serialize(details, JsonOptions)));
    }
}
