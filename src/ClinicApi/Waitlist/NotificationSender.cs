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
        logger.LogInformation(
            "Waitlist notification for {Email}: {DoctorName} has a slot at {SlotStartsAtUtc:O}",
            notification.Email,
            notification.DoctorName,
            notification.SlotStartsAtUtc);
        return Task.CompletedTask;
    }
}
