namespace ClinicApi.Domain;

public record IdempotencyRecord(Guid Id, string Key, string RequestHash, int StatusCode, string Body, DateTime CreatedAtUtc);
