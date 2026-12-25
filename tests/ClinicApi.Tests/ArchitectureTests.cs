using System.Text.RegularExpressions;

namespace ClinicApi.Tests;

public sealed class ArchitectureTests
{
    private static readonly Regex DomainForbiddenUsing = new(
        @"^using\s+(ClinicApi\.(Data|Platform|Api|Security|Bookings|Assistant|Waitlist)|"
        + @"Microsoft\.AspNetCore|Microsoft\.EntityFrameworkCore|Npgsql|StackExchange\.Redis)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex DirectClockRead = new(
        @"\bDateTime(Offset)?\.(UtcNow|Now)\b",
        RegexOptions.CultureInvariant);

    [Fact]
    public void DomainFiles_DoNotReferenceInfrastructureOrWebFrameworks()
    {
        var violations = SourceFiles("src", "ClinicApi", "Domain")
            .SelectMany(path => DomainForbiddenUsing.Matches(File.ReadAllText(path))
                .Select(match => $"{Relative(path)}: {match.Value.Trim()}"))
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    public void ProductionCode_ReadsTheClockThroughClinicTime()
    {
        var violations = SourceFiles("src", "ClinicApi")
            .Where(path => Relative(path) != "src/ClinicApi/Domain/ClinicTime.cs")
            .SelectMany(path => DirectClockRead.Matches(File.ReadAllText(path))
                .Select(match => $"{Relative(path)}: {match.Value}"))
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    public void LoggerTemplates_DoNotBindPatientPii()
    {
        var loggerCall = new Regex(
            "\\bLog(?:Information|Warning|Error|Debug|Critical|Trace)\\s*\\(\\s*"
            + "(?:[A-Za-z_][A-Za-z0-9_.]*\\s*,\\s*)?@?\"(?<template>[^\"]*)\"",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
        var forbidden = new Regex(
            @"\{[^}]*\b(Email|Password|PatientName|PatientEmail|Token)\b[^}]*\}",
            RegexOptions.CultureInvariant);

        var violations = SourceFiles("src", "ClinicApi")
            .SelectMany(path => loggerCall.Matches(File.ReadAllText(path))
                .Select(match => (path, template: match.Groups["template"].Value))
                .Where(call => forbidden.IsMatch(call.template))
                .Select(call => $"{Relative(call.path)}: {call.template}"))
            .ToList();

        Assert.Empty(violations);
    }

    private static IEnumerable<string> SourceFiles(params string[] parts)
    {
        var root = Path.Combine(RepoRoot(), Path.Combine(parts));
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private static string Relative(string path) =>
        Path.GetRelativePath(RepoRoot(), path).Replace(Path.DirectorySeparatorChar, '/');

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ClinicBooking.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
