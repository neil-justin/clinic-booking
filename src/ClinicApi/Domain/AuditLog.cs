namespace ClinicApi.Domain;

/// <summary>Append-only record of who read or changed patient data, holding identifiers only.</summary>
public sealed record AuditLog(
    Guid Id,
    DateTime OccurredAtUtc,
    Guid? ActorId,
    string ActorRole,
    string Action,
    string ResourceType,
    Guid? ResourceId,
    Guid? PatientId,
    string? CorrelationId,
    string? Details);
