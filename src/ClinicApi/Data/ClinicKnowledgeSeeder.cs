using ClinicApi.Assistant;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Data;

public static class ClinicKnowledgeSeeder
{
    public static readonly IReadOnlyList<(string Title, string Content)> Documents =
    [
        ("What to bring", "Bring a photo ID and your insurance card to every appointment. Arrive 10 minutes early."),
        ("Cancellation policy", "Cancel or reschedule at least 24 hours before your appointment to avoid a missed-appointment fee."),
        ("Location and parking", "The clinic is at 12 Main Street. Free parking is available behind the building."),
        ("Waitlist", "If no slot is free, join the waitlist and we will notify you when a matching slot opens."),
    ];

    public static async Task SeedAsync(ClinicDbContext db, CancellationToken ct = default)
    {
        if (await db.ClinicDocuments.AnyAsync(ct))
            return;

        foreach (var (title, content) in Documents)
        {
            db.ClinicDocuments.Add(new ClinicDocument(
                ClinicId.New(),
                title,
                content,
                TextEmbedder.Embed($"{title} {content}")));
        }
        await db.SaveChangesAsync(ct);
    }
}
