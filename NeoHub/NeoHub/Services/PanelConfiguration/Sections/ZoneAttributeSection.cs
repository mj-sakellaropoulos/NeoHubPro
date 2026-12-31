using DSC.TLink.ITv2.Messages;

namespace NeoHub.Services.PanelConfiguration.Sections;

/// <summary>
/// Zone attribute flags from installer programming section [002].
/// Address: [002][zone] — two bytes per zone (big-endian ushort).
/// </summary>
public class ZoneAttributeSection(PanelCapabilities capabilities)
    : SectionGroup<ZoneAttributes>(capabilities)
{
    public override string DisplayName => "Zone Attributes";
    public override int MaxItems => Capabilities.MaxZones;

    protected override ushort[] GetItemAddress(int item) => [2, (ushort)item];

    public bool Verified { get; private set; }
    public int BatchReads { get; private set; }
    public int SingleReads { get; private set; }

    public override async Task ReadAllAsync(SendSectionRead send, CancellationToken ct)
    {
        Verified = false;
        BatchReads = SingleReads = 0;
        if (MaxItems is < 1 or > 255) throw new InvalidDataException("Invalid [002] zone count.");
        var data = new byte[MaxItems * 2];
        // Keep the entire snapshot private until every requested zone is accounted for.
        for (int first = 1; first <= MaxItems;)
        {
            var count = Math.Min(32, MaxItems - first + 1);
            if (count > 1 && await TryRead(first, count))
            {
                BatchReads++;
                first += count;
                continue;
            }

            for (int i = 0; i < count; i++, first++)
            {
                if (!await TryRead(first, 1))
                    throw new InvalidDataException($"Could not verify [002][{first:D3}]. Zone attribute editing disabled.");
                SingleReads++;
            }
        }
        Import(data);
        Verified = true;

        async Task<bool> TryRead(int first, int count)
        {
            ct.ThrowIfCancellationRequested();
            var address = GetItemAddress(first);
            var reply = await send(new SectionRead { SectionAddress = address, Count = (byte)count }, ct);
            ct.ThrowIfCancellationRequested();
            if (reply is not { Module: null, Index: 0, SectionData: { } bytes } ||
                !address.SequenceEqual(reply.SectionAddress) || reply.Count != count || bytes.Length != count * 2)
                return false;
            bytes.CopyTo(data, (first - 1) * 2);
            return true;
        }
    }

    public override Task<SectionResult> WriteAsync(SendSectionWrite send, int item, ZoneAttributes value, CancellationToken ct)
        => Verified ? base.WriteAsync(send, item, value, ct)
            : Task.FromResult(new SectionResult(false, "Zone attributes have not been verified."));

    protected override ZoneAttributes[] DeserializeAll(byte[] data, int count)
    {
        var result = new ZoneAttributes[count];
        int elementCount = Math.Min(data.Length / 2, count);
        for (int i = 0; i < elementCount; i++)
            result[i] = new ZoneAttributes(
                (ZoneFunctionalAttributes)data[i * 2],
                (ZonePhysicalAttributes)data[i * 2 + 1]);
        return result;
    }

    protected override byte[] SerializeAll(ZoneAttributes[] values)
    {
        var data = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
        {
            data[i * 2] = (byte)values[i].Functional;
            data[i * 2 + 1] = (byte)values[i].Physical;
        }
        return data;
    }

    public override string FormatItemValue(int item)
    {
        var attrs = this[item];
        if ((byte)attrs.Functional == 0 && (byte)attrs.Physical == 0)
            return "";

        return $"F:{FormatByte((byte)attrs.Functional, attrs.Functional)} | P:{FormatByte((byte)attrs.Physical, attrs.Physical)}";
    }

    private static string FormatByte<TEnum>(byte raw, TEnum value) where TEnum : struct, Enum
    {
        var bits = Convert.ToString(raw, 2).PadLeft(8, '0');
        var flags = FormatFlags(value);
        return $"{raw:X2} [{bits[..4]} {bits[4..]}]{(flags.Length > 0 ? $" ({flags})" : "")}";
    }

    private static string FormatFlags<TEnum>(TEnum value) where TEnum : struct, Enum
    {
        var names = Enum.GetValues<TEnum>()
            .Where(f => Convert.ToByte(f) != 0
                     && (Convert.ToByte(f) & (Convert.ToByte(f) - 1)) == 0
                     && value.HasFlag(f))
            .Select(f => f.ToString().Replace("Is", ""));
        return string.Join(", ", names);
    }
}

public readonly record struct ZoneAttributes(ZoneFunctionalAttributes Functional, ZonePhysicalAttributes Physical);

[Flags]
public enum ZoneFunctionalAttributes : byte
{
    IsAudible = 0x01,
    IsPulsedOrSteady = 0x02,
    IsDoorChime = 0x04,
    IsBypassable = 0x08,
    IsForceArmable = 0x10,
    IsSwingerShutdown = 0x20,
    IsTransmissionDelay = 0x40,
    IsBurglaryVerified = 0x80,
}
[Flags]
public enum ZonePhysicalAttributes : byte
{
    IsNormallyClosedLoop = 0x01,
    IsSingleEOLResistor = 0x02,
    IsDoubleEOLResistor = 0x04,
    IsFastLoopResponse = 0x08,
    IsTwoWayAudio = 0x10,
    IsHoldupVerified = 0x20,
}
