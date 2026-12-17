namespace ClinicApi.Domain;

/// <summary>
/// Creates identifiers in one place: UUIDv7, ordered by creation time.
/// </summary>
public static class ClinicId
{
    public static Guid New() => Guid.CreateVersion7();
}
