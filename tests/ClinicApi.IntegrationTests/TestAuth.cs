using System.Net.Http.Headers;
using ClinicApi.Domain;
using ClinicApi.Security;

namespace ClinicApi.IntegrationTests;

public static class TestAuth
{
    public const string SigningKey = "integration-test-signing-key-at-least-32-bytes";

    public static string Token(
        string role,
        Guid? patientId = null,
        int lifetimeMinutes = 60,
        string signingKey = SigningKey)
    {
        var issuer = new AuthTokenIssuer(
            signingKey, "clinic-api", "clinic-clients", lifetimeMinutes, TimeProvider.System);
        var user = new ClinicUser(Guid.NewGuid(), $"{role}@example.test", role, patientId, "");
        return issuer.Issue(user, includeVersion: false).Token;
    }

    public static HttpClient AsPatient(this HttpClient client, Guid patientId)
    {
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", Token(ClinicAuth.PatientRole, patientId));
        return client;
    }

    public static HttpClient AsStaff(this HttpClient client)
    {
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", Token(ClinicAuth.StaffRole));
        return client;
    }

    public static HttpRequestMessage WithPatient(this HttpRequestMessage request, Guid patientId)
    {
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", Token(ClinicAuth.PatientRole, patientId));
        return request;
    }

    public static HttpRequestMessage WithStaff(this HttpRequestMessage request)
    {
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", Token(ClinicAuth.StaffRole));
        return request;
    }
}
