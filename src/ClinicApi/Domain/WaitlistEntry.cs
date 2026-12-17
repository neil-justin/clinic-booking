namespace ClinicApi.Domain;

public record WaitlistEntry(Guid Id, Guid PatientId, Guid DoctorId, DateTime CreatedAtUtc);
