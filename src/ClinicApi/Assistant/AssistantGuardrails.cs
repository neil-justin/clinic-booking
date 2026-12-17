using System.Text.RegularExpressions;

namespace ClinicApi.Assistant;

/// <summary>Cheap hard checks around the model: reject obvious prompt injection and ungrounded clock times.</summary>
public static class AssistantGuardrails
{
    private static readonly Regex InjectionPattern = new(
        @"\b(ignore|disregard|forget)\b.{0,30}\b(instructions?|prompts?|rules?)\b"
        + @"|\b(system|developer)\s+prompt\b"
        + @"|\b(reveal|show|print|repeat)\b.{0,30}\b(prompts?|instructions?)\b"
        + @"|\byou are now\b|\bact as\b|\bpretend (to be|you are)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ClockTime = new(@"\b\d{1,2}:\d{2}\b", RegexOptions.Compiled);

    public const string InjectionRefusal =
        "The assistant only answers questions about clinic appointments.";

    public const string UngroundedReply =
        "I could not verify any appointment times. Please ask about a specific date.";

    public static bool IsPromptInjection(string message) => InjectionPattern.IsMatch(message);

    public static bool NamesUnverifiedTime(string reply, bool hasGrounding) =>
        !hasGrounding && ClockTime.IsMatch(reply);
}
