# Virtual zones

In **Panel Config → Virtual Zones**, a slot identifies a virtual input. Installer section `[560][slot]` assigns it to a numbered panel zone. For example, slot 2 can feed zone 10. Send state changes to slot 2 and look for the resulting status on zone 10. Zone programming and partition state determine how the panel reacts. Opening an armed zone can cause an alarm.

```mermaid
sequenceDiagram
    participant N as NeoHubPro
    participant P as Panel
    N->>P: 0721 read section 560 from slot 1, count 32
    P-->>N: 4721 assignment data
    opt Bulk layout unavailable
        loop One slot at a time
            N->>P: 0721 read slot
            P-->>N: 4721 assignment
        end
    end
    opt Installer changes mapping
        N->>P: 0721 read current assignment and width
        N->>P: 0722 write zone number
        N->>P: 0721 verify assignment
        P-->>N: 4721 readback
    end
    opt Operator changes status
        N->>P: 0915 complete slot flags
        P-->>N: Command result
        N->>P: 0811 refresh zone status on acceptance
        P-->>N: Zone status data
    end
```

## Assignment format

All examples show hexadecimal ITv2 payloads after the [command header](TLink-ITv2-Protocol.md). Section and slot numbers in brackets are decimal.

| Operation | Payload | Interpretation |
| --- | --- | --- |
| Startup read `0721` | `12 02 30 00 01 20` | Two address words, section 560, first slot 1, count 32 |
| Single read `0721` | `10 02 30 00 02` | Slot 2, implicit count 1 |
| Write `0722` | `10 02 30 00 02 00 0A` | Slot 2 → zone 10 on a two-byte layout |
| Notification `0773` | `C(count)` then repeated `C(slot) C(zone)` | Each compact integer has a length byte followed by big-endian value bytes |

The startup reader accepts a matching `4721` address and count with no module, index zero and either 32 or 64 data bytes. Values are one byte or two bytes big-endian. Individual reads also establish the width before a write. On a one-byte layout the example ends in `0A` alone after the address. Zero clears a mapping. The editor supports slots 1–32 and zone numbers up to the smaller of 255 and the panel maximum. Verify the returned mapping before driving a newly assigned input.

## Status format

NeoHubPro sends one list item per `0915` command. `01 01 01 02 01 09` means count 1, slot 2 and flags `09` (open and low battery). Each pair starts with the compact integer length `01`.

| Hex mask | Meaning |
| --- | --- |
| `01` | Open |
| `02` | Tamper |
| `04` | Fault |
| `08` | Low battery |
| `10` | AC trouble |
| `20` | Masked |

The flag byte replaces the whole state. `00` clears all six conditions. NeoHubPro takes the panel lock before merging a checkbox change with current and previously sent values. A successful write records the requested flags. The subsequent status read checks the mapped zone independently. Alarm and alarm memory are panel observations, outside this write mask.

## Reading zone status

The `0811` status data contains `C(firstZone) C(count) bytesPerZone records`. NeoHubPro requests the range starting at zone 1 and decodes the first byte of each one- or two-byte record after reassembly. The second byte on Pro panels remains undecoded.

Keep the read and write masks separate. In the status record, `10` means delinquency, `20` alarm, `40` alarm memory and `80` bypass. Copying a status byte directly into a virtual input write would give those bits different meanings.

[Virtual zones screenshot](../SCREENSHOTS.md#virtual-zones) · [Payloads](../NeoHub/TLink/ITv2/Messages/PanelControls.cs) · [Readback and writes](../NeoHub/NeoHub/Services/PanelControlsService.cs)
