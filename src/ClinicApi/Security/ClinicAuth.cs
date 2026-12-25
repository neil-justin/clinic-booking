using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ClinicApi.Security;

/// <summary>Wires bearer-token authentication and the patient/staff authorization policies.</summary>
public static class ClinicAuth
{
    public const string PatientRole = "patient";
    public const string StaffRole = "staff";
    public const string PatientIdClaim = "patient_id";
    public const string TokenVersionClaim = "ver";
    public const string PatientPolicy = "patient";
    public const string StaffPolicy = "staff";

    public static IServiceCollection AddClinicAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(serviceProvider =>
        {
            var config = serviceProvider.GetRequiredService<IConfiguration>();
            return new AuthTokenIssuer(
                ReadSigningKey(config),
                config["Auth:Issuer"] ?? "clinic-api",
                config["Auth:Audience"] ?? "clinic-clients",
                config.GetValue("Auth:TokenLifetimeMinutes", 60),
                serviceProvider.GetRequiredService<TimeProvider>());
        });

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IConfiguration>((options, config) =>
            {
                var signingKey = ReadSigningKey(config);
                var issuer = config["Auth:Issuer"] ?? "clinic-api";
                var audience = config["Auth:Audience"] ?? "clinic-clients";
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = issuer,
                    ValidateAudience = true,
                    ValidAudience = audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    RoleClaimType = "role",
                    NameClaimType = "sub",
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        var versionClaim = context.Principal?.FindFirst(TokenVersionClaim)?.Value;
                        // tokens issued before versioning existed stay valid until they expire
                        if (string.IsNullOrEmpty(versionClaim))
                            return;
                        var subject = context.Principal?.FindFirst("sub")?.Value;
                        if (!long.TryParse(versionClaim, out var version) ||
                            !Guid.TryParse(subject, out var userId))
                        {
                            context.Fail("Token is revoked.");
                            return;
                        }

                        var db = context.HttpContext.RequestServices.GetRequiredService<ClinicReadDbContext>();
                        var current = await db.Users.AsNoTracking()
                            .Where(user => user.Id == userId)
                            .Select(user => (long?)user.TokenVersion)
                            .SingleOrDefaultAsync(context.HttpContext.RequestAborted)
                            .ConfigureAwait(false);
                        if (current != version)
                            context.Fail("Token is revoked.");
                    },
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        context.Response.Headers.WWWAuthenticate = "Bearer";
                        await Results.Problem(
                            statusCode: StatusCodes.Status401Unauthorized,
                            title: "unauthenticated",
                            detail: "Send a valid bearer token.",
                            extensions: new Dictionary<string, object?> { ["code"] = "unauthenticated" })
                            .ExecuteAsync(context.HttpContext);
                    },
                    OnForbidden = async context =>
                    {
                        await Results.Problem(
                            statusCode: StatusCodes.Status403Forbidden,
                            title: "forbidden",
                            detail: "Your role cannot access this endpoint.",
                            extensions: new Dictionary<string, object?> { ["code"] = "forbidden" })
                            .ExecuteAsync(context.HttpContext);
                    },
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(PatientPolicy, policy =>
                policy.RequireAuthenticatedUser().RequireRole(PatientRole))
            .AddPolicy(StaffPolicy, policy =>
                policy.RequireAuthenticatedUser().RequireRole(StaffRole));

        return services;
    }

    private static string ReadSigningKey(IConfiguration configuration)
    {
        var signingKey = configuration["Auth:SigningKey"];
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
            throw new InvalidOperationException("Auth:SigningKey must be set to at least 32 bytes.");
        return signingKey;
    }
}

public sealed record IssuedToken(string Token, DateTime ExpiresAtUtc, string Role);

/// <summary>Signs short-lived bearer tokens with the service's HMAC key.</summary>
public sealed class AuthTokenIssuer
{
    private readonly SigningCredentials _credentials;
    private readonly string _issuer;
    private readonly string _audience;
    private readonly int _lifetimeMinutes;
    private readonly TimeProvider _timeProvider;
    private readonly JsonWebTokenHandler _handler = new();

    public AuthTokenIssuer(
        string signingKey,
        string issuer,
        string audience,
        int lifetimeMinutes,
        TimeProvider timeProvider)
    {
        _credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            SecurityAlgorithms.HmacSha256);
        _issuer = issuer;
        _audience = audience;
        _lifetimeMinutes = lifetimeMinutes;
        _timeProvider = timeProvider;
    }

    public IssuedToken Issue(ClinicUser user, bool includeVersion = true)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(_lifetimeMinutes);
        var claims = new List<Claim>
        {
            new("sub", user.Id.ToString()),
            new("role", user.Role),
        };
        if (includeVersion)
            claims.Add(new Claim(ClinicAuth.TokenVersionClaim, user.TokenVersion.ToString(CultureInfo.InvariantCulture)));
        if (user.PatientId is { } patientId)
            claims.Add(new Claim(ClinicAuth.PatientIdClaim, patientId.ToString()));

        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _issuer,
            Audience = _audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            SigningCredentials = _credentials,
        });
        return new IssuedToken(token, expires, user.Role);
    }
}

public static class PasswordHasher
{
    private const int Iterations = 100_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" || !int.TryParse(parts[1], out var iterations))
            return false;

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        var actual = Rfc2898DeriveBytes.Pbkdf2(
            password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
