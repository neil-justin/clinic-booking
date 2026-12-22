namespace ClinicApi.Api;

public sealed record BookingRequest(Guid SlotId, Guid PatientId);

public sealed record SlotResponse(Guid Id, Guid DoctorId, DateTime StartsAtUtc);

public sealed record BookingResponse(Guid Id, Guid SlotId, Guid PatientId, DateTime CreatedAtUtc);

public sealed record BookingRescheduleRequest(Guid SlotId);

public sealed record BookingArchiveJobResponse(
    Guid Id,
    DateTime MonthStartUtc,
    string Status,
    long TotalRows,
    long MovedRows,
    DateTime RequestedAtUtc,
    DateTime? StartedAtUtc,
    DateTime? CompletedAtUtc,
    string? Error);

public sealed record BookingArchiveStartResponse(IReadOnlyList<BookingArchiveJobResponse> Jobs);

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public sealed record WaitlistRequest(Guid PatientId, Guid DoctorId);

public sealed record WaitlistResponse(Guid Id, Guid PatientId, Guid DoctorId, DateTime CreatedAtUtc);

public sealed record AssistantRequest(string? Message);

public sealed record AssistantResponse(string Reply, bool Fallback = false);

public sealed record TokenRequest(string? Email, string? Password);

public sealed record TokenResponse(string Token, DateTime ExpiresAtUtc, string Role);

public sealed record SlotRequest(Guid DoctorId, DateTime StartsAtUtc);
