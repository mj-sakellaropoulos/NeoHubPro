# PowerG and Corbus devices

Open **Devices** and select a panel to see enrolled equipment by bus. Enrollment answers “what is assigned here?” Health reports answer “what trouble has the panel reported?” An enrolled device can be offline, and a clean trouble scan does not prove connectivity.

The HS3128 bench had one physical Corbus keypad. The tables describe the ranges and formats NeoHubPro implements. PowerG coverage and the other module families still need hardware validation. All payload examples below are illustrative and contain no enrollment identifiers.

## When reads run

```mermaid
sequenceDiagram
    participant N as NeoHubPro
    participant P as Panel
    participant H as Home Assistant
    opt Startup with installer access
        N->>P: Enter installer configuration
        loop Each family in batches of up to 29 slots
            N->>P: 0721 read enrollment range
            P-->>N: 4721 address, count and records
        end
        N->>P: Leave installer configuration
    end
    N->>P: Read partition and zone status
    N->>P: 0800 request for 0822 trouble summary
    P-->>N: 0822 device classes and trouble codes
    loop Up to 32 distinct categories
        N->>P: 0800 request for 0817 affected slots
        P-->>N: 0817 class, trouble and bitmap
    end
    N-->>H: Session device snapshot
    opt Live trouble change
        P-->>N: 0823 class, trouble, slot and state
        N-->>H: Replace session device list
    end
```

With a saved installer code, startup checks partition status and reads live enrollment before optional configuration sections, even when cached labels are reused. An armed or busy panel defers that read. After disarming, NeoHubPro checks again on its 15-second background cycle, even with the polling interval set to zero. An installer rejection requires correcting access or a manual refresh. Without a saved code use **Refresh inventory**. Missing or incomplete health information remains unknown.

During deferred startup the server uses the last verified zone numbers and partition assignments for that session and panel capacity. The small roster under `panel-cache` contains no labels, credentials or previous alarm states. It cannot trigger removal of Home Assistant entities. Without a roster, idle slots and label-only replies do not create placeholder zones while waiting for the first read. Live activity can add zones. Virtual keypad auto-start follows its connection setting independently of the installer read.

**Export** on Devices saves both buses as JSON or CSV. Panel trouble reports and the Diagnostics tab have separate export menus. Files can include enrollment IDs, labels and diagnostic bytes. Keep these files private.

**Refresh health** runs only the trouble queries. It works without installer access and cannot discover a newly enrolled module. System and unmatched trouble reports remain visible even without an inventory.

**Refresh inventory** reads enrollment separately and prompts for installer access when needed. A full **Read Panel** also reconciles runtime zones after a complete [001] response. Without verified definitions, the panel can initially report every supported slot. Home Assistant retires contacts and bypass switches only for explicitly unused slots in the corresponding session.

For the trouble summary (`0x0822`), a panel reply of `0x1A` means the requested list is empty. Failed reads still leave health incomplete. Matching enrollment records are flagged separately and do not invalidate unrelated devices. An integrated host is resolved before duplicate detection.

Set the two intervals separately in **Connections** and select **Save**.

| Interval | Default | Effect |
| --- | --- | --- |
| Device inventory | Off | Startup and manual enrollment scans only. Scheduled scans require installer access and generate Integration Lead In and Lead Out events. |
| Device health | 1 hour | Refresh trouble reports without entering installer mode. Live notifications continue between checks. |

Use `Off`, `manual` or `0` to disable a schedule. Bare numbers mean minutes. Examples include `90m`, `1h30m`, `every two weeks` and `1.5 days`. A month means 30 days and a year means 365 days. The total must be a whole number of minutes up to 365 days. The preview shows the normalized interval. These are elapsed durations since the last attempt, not calendar appointments.

The saved fields are `DeviceInventoryMinutes` and `DeviceHealthMinutes`. For profiles with only the legacy `DevicePollMinutes` setting, inventory scheduling starts off. A positive legacy value selects hourly health checks and zero keeps them disabled. Saving the connection stores the new fields.

The scheduler checks every 15 seconds. It waits for an initialized, idle panel with at least one disarmed partition, no exit delay and all other partitions disarmed or unknown. When both reads are due, it checks health first and rechecks eligibility before entering installer configuration.

## Enrollment reads

Command IDs and byte examples are hexadecimal. Bracketed section addresses, slots and class numbers are decimal. Examples omit the [ITv2 session envelope](TLink-ITv2-Protocol.md) and command sequence.

The installer address is `[section][000][first index]`. The third word selects an enrollment record. The interactive keypad confirmation menu uses a different navigation sequence.

| Request `0721` | Meaning |
| --- | --- |
| `22 03 87 00 00 00 01 10` | Corbus `[903][000][001]`, 16 keypad records, 64 data bytes expected |
| `22 03 24 00 00 00 01 1D` | PowerG `[804][000][001]`, 29 wireless zone records, 232 data bytes expected |
| `20 03 87 00 00 01 CD` | Corbus `[903][000][461]`, implicit count of one |

The first byte encodes three big-endian address words (`20`) and an optional count byte (`02` flag). The `4721` response must match the address and count, omit the module selector, use index zero and contain exactly `count × record width` data bytes. An all-zero or all-`FF` record is empty. Other records occupy their original positions, including gaps between devices.

The reader stops the affected family on a mismatched or rejected batch and continues with other families. Check inventory warnings before interpreting an absent row. If the scan is interrupted, NeoHubPro retains the previous snapshot with a warning. The enrollment read has a 20-second budget.

### PowerG · section 804 · eight bytes per record

| Enrollment indices | Family | Matching trouble classes |
| --- | --- | --- |
| 1–248, capped at the panel zone limit | Wireless zone | 1 |
| 521–528 | Repeater | 6 |
| 551–566 | Siren | 3, 35, 36, 40 |
| 601–632 | Wireless key | 4, 37 |
| 701–716 | Wireless keypad | 2, 32, 33 |

#### PowerG identification

The Devices page shows the PowerG enrollment ID and hexadecimal label code alongside the separate NeoHub device ID. The PowerG ID matched seven wireless zones and one wireless key on an HS3128. A PG9945 package QR code provided an independent check of the label code.

| Byte offsets | Interpretation |
| --- | --- |
| 0–1 | Little-endian prefix, formatted as three decimal digits |
| 2–5 | Little-endian 32-bit package code, displayed as eight hex digits (QR field `q`) |
| 2–3, low 13 bits | Observed four-digit decimal suffix. Combine with the prefix for QR field `g` |
| 6–7 | Unknown. An enrollment counter and flags have not been established. |

Synthetic example: `65 00 2A 80 14 06 01 01` yields `q=0614802A` and `g=101-0042`. The QR field `e` matched the printed manufacturing serial on the sample box. No corresponding serial field has been identified in this enrollment record.

The low-13-bit interpretation cannot represent suffixes above 8191. The upper 19 bits of the package code have no confirmed independent meaning. The observed combination of prefix 101 and high word `0614` is associated with PG9945 contacts. Treat this model lookup as provisional. Other combinations retain the generic family. Further samples should include different production runs and devices with independently verified suffixes above 8191.

The WebSocket fields `powerg_id`, `powerg_label_code` and `device_model` are optional display metadata. They do not change the fingerprint, device hierarchy or registry identifiers. Redact the IDs, package codes and QR data in shared captures.

### Corbus · section 903 · four bytes per record

| Enrollment indices | Family | Matching trouble classes |
| --- | --- | --- |
| 1–16 | Keypad | 2, 24, 39 |
| 101–115 | Zone expander | 18 |
| 201–216 | Output module | 22 |
| 301–315 | 8 I/O expander | 17 |
| 461 | HSM2HOST serial field | May share the enrollment of a wired RF keypad |
| 481 | Single module | Unresolved |
| 501–504 | Power supply | 20 |
| 521–524 | High-current output | 21 |
| 551–554 | 3 A power supply | 30 |
| 601–608 | Corbus repeater | 29 |

A family’s slot is `index − first index + 1`. For example, PowerG index 552 is siren slot 2. Corbus index 552 is 3 A power supply slot 2. The section distinguishes the families. Only a wireless zone uses its index as a panel zone number and inherits that zone’s label.

## Device identity and Home Assistant

NeoHubPro derives the family from the address and the device identity from the record bytes. The identifier is `PowerG-` or `Corbus-` followed by the first 24 uppercase hexadecimal characters of SHA-256 over the raw record. Home Assistant scopes this identifier to the panel session.

```mermaid
flowchart TD
    R[Enrollment record] --> E{All zero or all FF?}
    E -->|Yes| S[Skip empty slot]
    E -->|No| F[Derive bus and family slot from address]
    F --> I[Compute fingerprint from raw bytes]
    I --> H{Exactly one keypad and one matching host?}
    H -->|Yes| K[Keep keypad with integrated host] --> M
    H -->|No| D{Unique on this bus?}
    D -->|No| W[Flag duplicate and omit both from export]
    D -->|Yes| M[Match health by class and slot]
    M --> A[Export device and diagnostic state]
```

Changing a label or moving a device preserves the ID only if the record bytes stay identical. A changed byte creates a new fingerprint. On an HS3128 with an HS2LCDRFPRO9, the HSM2HOST serial at [903][000][461] matched the keypad even though the standalone host showed unenrolled. NeoHubPro interprets this exact pair as one physical keypad with an integrated radio. Other collisions remain unresolved and excluded from export.

The keypad keeps its enrollment ID. Its integrated host accepts transceiver trouble class 19 at host slot 1 independently of the keypad slot. The API publishes `is_powerg_host` and `integrated_host_address`. PowerG devices reference the host through `parent_device_id`. This describes logical enrollment and does not identify individual RF repeater paths. A distinct host enrollment remains separate. The fingerprint is provisional until the serial, model and mutable fields are understood.

The WebSocket full state includes `devices` for each session. A `devices_update` replaces that session’s entire list. Consumers should match by `device_id` rather than array position. Raw enrollment bytes stay out of this export. The local Devices page displays them for comparison, so redact both records and fingerprints from public captures.

## Health messages and reconciliation

`C(x)` means a byte length followed by big-endian value bytes. Other fields below are single bytes unless marked as a bitmap. The two queries use the `0800` request wrapper. Live changes arrive independently.

| ID | Payload | Interpretation |
| --- | --- | --- |
| `0822` | Repeated `C(class) count` followed by `count` compact trouble codes | Summary of categories. Ignore trouble code zero. |
| `0817` | `class trouble` followed in the reply by a slot bitmap | Bit 0 of byte 0 is slot 1. Bit 0 of byte 1 is slot 9. |
| `0823` | Repeated `C(class) C(trouble) C(slot) state` | 0 restored, 1 active, 2 in memory. Slot zero remains unmatched. |

For example, a hypothetical low-battery report for wireless zones 1 and 9 would decode as follows.

1. Send `08 22 01 00 01 01 00` inside `0800`. This selects the system group and one zero selector. The HS3128 rejected an empty summary request.
2. An `0822` body of `01 01 01 01 03` means class 1, one trouble code, low battery (3).
3. Request `08 17 01 03` inside `0800`. An `0817` body of `01 03 01 01` sets the first bit of each of two bitmap bytes. Match each slot only if that wireless zone is enrolled.
4. A live `0823` body of `01 01 01 03 01 09 00` restores slot 9. If it arrives during the scan, it takes precedence over the bitmap for that condition and slot.

A scan has ten seconds to resolve up to 32 distinct categories. Detail selectors must fit in one byte each. A missing reply, mismatched category or bitmap with no set bits leaves the reported category unresolved. A summary refresh can reconcile active observations without assigning a fictitious restore time. Explicit restores and memory reports remain visible during the session.

### Interpreting diagnostics

| Exported condition | Active trouble codes, decimal |
| --- | --- |
| Trouble | Any confirmed active code matched to this device |
| Tamper | 1 or 129 |
| Low battery | 3, 134 or 156 |
| Supervision loss | 128 |

A confirmed active condition yields **true**. Its absence yields **false** only when inventory and health are complete for that device. Otherwise the value is **unknown**. A previous observation can become stale after a failed scan. Restored and memory states do not count as active.

Class 2 is a generic keypad report. If both buses have keypad slot 1, an active class 2 report for slot 1 cannot identify which keypad is affected. NeoHubPro leaves the report unmatched and marks both keypads incomplete. It also requires a complete inventory before resolving generic keypad reports. Use the unmatched reports table to investigate these cases.

## Remaining protocol questions

**Devices → Diagnostics** supports manual probes. The following layouts describe the decoder’s expectations. None of these messages currently supplies automatic per-device telemetry.

| ID | Candidate fields | What remains unknown |
| --- | --- | --- |
| `0842` | `C(class) C(measurement) factor C(count)` followed by compact value pairs | Valid selector combinations, whether either value is a slot, pair ordering, scale, signedness and units. Trouble class numbers may not apply here. |
| `0243` | `type status format C(strength)` | Which radio or communicator is measured, what triggers a notification and how to convert units. No slot is explicit. |
| `0816` | `bus state` | Bus numbering, state meanings and fault coverage. No individual module address is present. |

A low-battery warning gives no percentage. A supervision loss indicates a reported problem, while the absence of one provides no continuous online check. An acknowledgement alone supplies no measurement.

The most useful next captures would pair a known physical device with its enrollment record before and after a slot move and a settings change. Compare two devices of the same model to isolate stable fields. For measurements, record one known change at a time and compare the selector, timestamp, raw reply and an independent reading. Keep the identifying data private.

[Health and diagnostic controls](Device-health.md) · [Devices screenshots](../SCREENSHOTS.md#device-health) · [Inventory reader](../NeoHub/NeoHub/Services/DeviceInventory.cs) · [Class matching](../NeoHub/NeoHub/Services/DeviceTroubleLabels.cs) · [Health reconciliation](../NeoHub/NeoHub/Services/DeviceHealth.cs) · [Device export](../NeoHub/NeoHub/Services/DeviceChannel.cs)
