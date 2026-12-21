namespace ClinicApi.Waitlist;

public sealed record WaitlistNotification(
    Guid PatientId,
    string Email,
    string PatientName,
    string DoctorName,
    DateTime SlotStartsAtUtc);

public interface INotificationSender
{
    Task SendAsync(WaitlistNotification notification, CancellationToken ct);
}

/// <summary>Default free-path sender: records the notification as a structured log instead of email.</summary>
public sealed class LogNotificationSender(ILogger<LogNotificationSender> logger) : INotificationSender
{
    public Task SendAsync(WaitlistNotification notification, CancellationToken ct)
    {
        // logs keep identifiers, not the patient's name or email; the outbox row carries the delivery fields
        logger.LogInformation(
            "Waitlist notification for {PatientId}: {DoctorName} has a slot at {SlotStartsAtUtc:O}",
            notification.PatientId,
            notification.DoctorName,
            notification.SlotStartsAtUtc);
        return Task.CompletedTask;
    }
}
