namespace ClinicApi.Domain;

public sealed record BookingEvent(
    Guid Id,
    Guid PatientId,
    string Kind,
    Guid? SlotId,
    DateTime OccurredAtUtc);
