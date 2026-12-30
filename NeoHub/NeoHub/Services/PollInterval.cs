using System.Globalization;
using System.Text.RegularExpressions;

namespace NeoHub.Services;

internal static class PollInterval
{
    public const int Maximum = 365 * 24 * 60;

    // Anchor every part so a typo cannot silently shorten an interval.
    private static readonly Regex Part = new(
        @"\G(?<amount>[0-9]+(?:\.[0-9]+)?|an?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s*(?<unit>minutes?|mins?|m(?!o)|hours?|hrs?|h|days?|d|weeks?|wks?|w|months?|mos?|years?|yrs?|y)",
        RegexOptions.CultureInvariant);
    private static readonly string[] Numbers =
        ["", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];

    public static bool TryParse(string? input, out int minutes)
    {
        minutes = 0;
        if (string.IsNullOrWhiteSpace(input) || input.Length > 100) return false;
        var value = input.Trim().ToLowerInvariant();
        if (value is "off" or "never" or "disabled" or "manual" or "0") return true;
        if (value.StartsWith("every ", StringComparison.Ordinal)) value = value[6..].TrimStart();
        value = value switch
        {
            "hourly" => "1h", "daily" => "1d", "weekly" => "1w",
            "monthly" => "1mo", "yearly" => "1y", _ => value
        };
        if (value.Length == 0) return false;
        if (value.All(char.IsAsciiDigit)) value += "m";
        if (Part.IsMatch("1" + value) && Part.Match("1" + value).Length == value.Length + 1 &&
            char.IsAsciiLetter(value[0])) value = "1" + value;

        decimal total = 0;
        for (int pos = 0; pos < value.Length;)
        {
            var match = Part.Match(value, pos);
            if (!match.Success) return false;
            var token = match.Groups["amount"].Value;
            if (!decimal.TryParse(token, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
                amount = token is "a" or "an" ? 1 : Array.IndexOf(Numbers, token);
            if (amount < 0 || amount > Maximum) return false;
            var unit = match.Groups["unit"].Value;
            total += amount * (unit[0] switch
            {
                'm' when unit.StartsWith("mo", StringComparison.Ordinal) => 43200,
                'm' => 1, 'h' => 60, 'd' => 1440, 'w' => 10080, 'y' => Maximum,
                _ => throw new InvalidOperationException()
            });
            pos += match.Length;
            if (pos == value.Length) break;
            while (pos < value.Length && char.IsWhiteSpace(value[pos])) pos++;
            if (pos < value.Length && value[pos] == ',') pos++;
            while (pos < value.Length && char.IsWhiteSpace(value[pos])) pos++;
            if (value.AsSpan(pos).StartsWith("and ")) pos += 4;
            while (pos < value.Length && char.IsWhiteSpace(value[pos])) pos++;
            if (pos == value.Length) return false;
        }
        if (total > Maximum || total != decimal.Truncate(total)) return false;
        minutes = (int)total;
        return true;
    }

    public static string Format(int minutes)
    {
        if (minutes <= 0) return "Off";
        var parts = new List<string>();
        foreach (var (size, unit) in new[] { (10080, "week"), (1440, "day"), (60, "hour"), (1, "minute") })
        {
            var count = minutes / size;
            if (count > 0) parts.Add($"{count} {unit}{(count == 1 ? "" : "s")}");
            minutes %= size;
        }
        return string.Join(" ", parts);
    }
}
