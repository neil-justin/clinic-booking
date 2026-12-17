namespace ClinicApi.Api;

public sealed record BookingRequest(Guid SlotId, Guid PatientId);

public sealed record SlotResponse(Guid Id, Guid DoctorId, DateTime StartsAtUtc);

public sealed record BookingResponse(Guid Id, Guid SlotId, Guid PatientId, DateTime CreatedAtUtc);

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public sealed record AssistantRequest(string? Message);

public sealed record AssistantResponse(string Reply, bool Fallback = false);
