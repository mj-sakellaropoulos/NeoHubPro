# Programmable outputs (PGMs)

**Panel Config → PGM** edits physical slots and operates logical command outputs. A slot configured as type 121 belongs to command output 1 on each assigned partition. If slots 2 and 5 both have type 121 on partition 1, a single command can operate both. Check the displayed slot list and connected equipment before sending. A type change can also reset attributes.

## Configuration

```mermaid
sequenceDiagram
    participant U as PGM editor
    participant N as NeoHubPro
    participant P as Panel
    U->>N: Read slot
    N->>P: 0721 type and partition sections
    P-->>N: 4721 for each section
    opt Command output
        N->>P: 0721 attributes
        P-->>N: 4721 attribute bytes
    end
    U->>N: Save one setting
    N->>P: Read current configuration again
    alt Slot changed since edit
        N-->>U: Request refresh
    else Current values match
        N->>P: 0722 write selected section
        N->>P: Reload slot and read back changed section
        P-->>N: 4721 values
        N-->>U: Verified or mismatch
    end
```

The following hexadecimal payloads omit the [ITv2 command envelope](TLink-ITv2-Protocol.md). For a single slot, `10 section:u16be slot:u16be` selects a two-word installer address. A bulk read uses `12` and appends a one-byte count. A `4721` response or `0722` write carries data after the address and optional count.

| Decimal address | Data for one slot | Interpretation |
| --- | --- | --- |
| `[009][slot]` | One byte | Decimal 121–124 map to command outputs 1–4. Other types have no direct command channel here. |
| `[007][slot]` | Partition mask in panel-reported width | Least significant byte first. Bit 0 selects partition 1, bit 1 selects partition 2. |
| `[010][slot]` | Attribute bits in first byte | `01` true polarity, `02` timed, `04` require access code. Clear bits select inverted, latched and no code requirement respectively. |

For example, `10 00 09 00 02 79` in a read response identifies slot 2 as type 121. Attribute edits check the previous byte and preserve bits outside `07`. Readback verifies configuration only.

## Operating a channel

```mermaid
sequenceDiagram
    participant U as UI or Home Assistant
    participant N as NeoHubPro
    participant P as Panel
    U->>N: Partition, output, expected slots and desired state
    N->>N: Compare slots with current channel
    opt Matching channel
        N->>P: 0902 activate or deactivate
        P-->>N: Command result
    end
    opt Independent state notification
        P-->>N: 0244 partition mask, output, status
        N-->>U: Update affected channels
    end
```

- `0902` carries `C(partition) C(output) action BCD(accessCode)`. Each `C` has a byte count followed by big-endian value bytes. The optional code comes from **Connections**. Action `01` activates and `02` deactivates. Explicit state requests avoid toggle `00`.
- `0244` carries `maskLength mask C(output) status`. For example, `01 03 01 01 01` reports output 1 active on partitions 1 and 2. Status `00` means inactive, `01` active, other values unknown.

A command result alone cannot establish relay state. An unknown tile can mean no report has arrived. A timed channel may also deactivate after the initial command. The reported logical state cannot verify voltage or wiring.

[PGM screenshot](../SCREENSHOTS.md#programmable-outputs) · [Configuration and commands](../NeoHub/NeoHub/Services/PgmControls.cs) · [Channel grouping](../NeoHub/NeoHub/Services/PgmState.cs)
