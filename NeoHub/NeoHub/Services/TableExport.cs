using System.Text;
using System.Text.Json;

namespace NeoHub.Services;

internal static class TableExport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    internal static byte[] Encode(IEnumerable<object> rows, bool csv)
    {
        if (!csv) return JsonSerializer.SerializeToUtf8Bytes(rows, Options);
        using var output = new MemoryStream();
        using (var writer = new StreamWriter(output, new UTF8Encoding(true)) { NewLine = "\r\n" })
        {
            bool first = true;
            foreach (var row in rows)
            {
                var fields = JsonSerializer.SerializeToElement(row, Options).EnumerateObject();
                if (first)
                {
                    writer.WriteLine(string.Join(",", fields.Select(f => f.Name)));
                    first = false;
                }
                writer.WriteLine(string.Join(",", fields.Select(f => Cell(f.Value))));
            }
        }
        return output.ToArray();
    }

    private static string Cell(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return "";
        if (value.ValueKind != JsonValueKind.String) return value.GetRawText();
        var text = value.GetString()!;
        // Quoting alone does not stop spreadsheet formula interpretation.
        if (text.TrimStart() is [ '=' or '+' or '-' or '@', .. ]) text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
