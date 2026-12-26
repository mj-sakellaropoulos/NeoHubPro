using System.Globalization;

namespace DSC.TLink.DLSProNet;

public readonly record struct NeoEventDefinition(int? EventId, string Group, int? Index, string Description);

public static partial class NeoEventCatalog
{
    private sealed record Mapping(uint First, uint Last, int NumberingBase, int EventId, string Group, string Text);

    public static NeoEventDefinition Resolve(uint code)
    {
        int low = 0, high = Ranges.Length - 1;
        while (low <= high)
        {
            int mid = low + (high - low) / 2;
            var row = Ranges[mid];
            if (code < row.First) high = mid - 1;
            else if (code > row.Last) low = mid + 1;
            else
            {
                int? index = row.NumberingBase == 0 ? null : (int)code - row.NumberingBase + 1;
                var description = index is int number
                    ? row.Text.Replace("{0}", number.ToString(CultureInfo.InvariantCulture))
                    : row.Text;
                return new(row.EventId, row.Group, index, description);
            }
        }
        return new(null, "", null, $"Event 0x{code:X6}");
    }
}
