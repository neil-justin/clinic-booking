using ClinicApi.Domain;
using ClinicApi.Security;
using Microsoft.IdentityModel.JsonWebTokens;

namespace ClinicApi.Tests;

public class AuthTests
{
    [Fact]
    public void PasswordHasher_VerifiesCorrectPasswordAndRejectsWrongOne()
    {
        var stored = PasswordHasher.Hash("correct horse battery staple");

        Assert.True(PasswordHasher.Verify("correct horse battery staple", stored));
        Assert.False(PasswordHasher.Verify("wrong password", stored));
        Assert.NotEqual(stored, PasswordHasher.Hash("correct horse battery staple"));
    }

    [Fact]
    public void PasswordHasher_RejectsMalformedHash()
    {
        Assert.False(PasswordHasher.Verify("anything", "not-a-hash"));
    }

    [Fact]
    public void TokenIssuer_ProducesRoleAndPatientClaimsWithLifetime()
    {
        var now = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var issuer = new AuthTokenIssuer(
            "unit-test-signing-key-at-least-32-bytes",
            "clinic-api",
            "clinic-clients",
            60,
            new FixedTime(now));
        var patientId = Guid.NewGuid();
        var user = new ClinicUser(Guid.NewGuid(), "patient@example.test", ClinicAuth.PatientRole, patientId, "");
        var token = issuer.Issue(user);
        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(token.Token);

        Assert.Equal(ClinicAuth.PatientRole, jwt.GetClaim("role").Value);
        Assert.Equal(patientId.ToString(), jwt.GetClaim(ClinicAuth.PatientIdClaim).Value);
        Assert.Equal(now.UtcDateTime.AddMinutes(60), token.ExpiresAtUtc);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
