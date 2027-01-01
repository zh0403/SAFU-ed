using System.Globalization;
using System.Text.RegularExpressions;

namespace SafuEd.Lambdas.Shared;

/// <summary>Rules about times and tags that several functions share.</summary>
public static partial class SurplusRules
{
    // Times are compared as text, so they must all use this exact format.
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    // A date and time that ends in Z or an offset such as +08:00.
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex TimeWithZone();

    public static string FormatTime(DateTimeOffset time) =>
        time.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);

    /// <summary>Converts a time to UTC. Returns null if it is invalid or has no timezone.</summary>
    public static string? ToUtc(string? value)
    {
        if (value is null || !TimeWithZone().IsMatch(value)) return null;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, out var time) ? FormatTime(time) : null;
    }

    /// <summary>Trims and lowercases tags, and removes blanks and duplicates.</summary>
    public static List<string> NormaliseTags(IEnumerable<string> tags) =>
        [.. tags.Select(tag => tag.Trim().ToLowerInvariant()).Where(tag => tag != "").Distinct()];
}
