# Device health

See the [Devices protocol guide](Devices.md) for enrollment ranges, device identification, sequence diagrams and worked trouble reports.

Open **Devices** and choose a panel. **Refresh health** reads the trouble summary and affected slots without entering installer programming. Enrollment uses separate installer reads. Even if enrollment fails, the lower table shows system and unmatched reports.

The initial scan runs after partition and zone status. The same interval in **Connections** controls scheduled enrollment and health reads. Zero leaves startup, live notifications and manual refresh available. The scheduled scan defers while busy or armed. Each health scan has a ten-second budget and requests at most 32 distinct categories. A failed or incomplete scan displays a warning. Previous observations for unresolved categories may be stale.

A report identifies a device class, condition and slot. A generic keypad slot that could identify devices on either bus remains unmatched. A zone report only maps to a PowerG device when that slot is enrolled as a wireless zone. Some faults apply to the entire panel. Absence of a matching fault does not prove connectivity. Low battery is a warning, not a percentage.

## ITv2 layouts

The HS3128 rejects an empty 0x0822 request with InvalidCommandLength. The request inside 0x0800 uses the bytes `08 22 01 00 01 01 00` for the system group and a single zero selector.

The following layouts were inferred from the local protocol reference. Hardware coverage is pending. Compact numbers contain a byte length followed by big-endian value bytes.

| Command | Interpretation |
| --- | --- |
| 0x0822 | Repeated compact device class, byte count and that many compact trouble codes. Zero trouble code means no trouble. |
| 0x0817 | Device class byte and trouble code byte, followed in the reply by a bitmap. The low bit of the first byte is slot 1. |
| 0x0823 | Repeated compact class, compact trouble code, compact slot and state byte. States 0, 1 and 2 mean restored, active and in memory. |

A summary scan reconciles active reports. It does not manufacture restore timestamps. Live changes during a scan override the affected bitmap entries. Memory and explicit restores remain visible as the last report for their condition during the connection.

## Diagnostic commands under investigation

| Command | Observed layout | What still needs validation |
| --- | --- | --- |
| 0x0816 | Bus identifier and state, one byte each | Bus identities, state codes and whether they distinguish particular bus faults. No individual module slot is present. |
| 0x0243 | Signal type, status and format bytes followed by a compact strength value | Signal source, encoding, units and whether it describes a communicator. No device slot is present. |
| 0x0842 | Compact device class and measurement type, one factor byte, compact count and pairs of compact values | Request selectors, pair order, scaling, signedness and units. This is the best candidate for per-device measurements. |

These three commands are not polled or used as health evidence. For validation, correlate a known slot and a timestamped physical diagnostic reading with a matching response, then repeat with a second slot and a different value. Check a controlled trouble and restore against the keypad and verify a fresh scan after reconnection. Use redacted fixtures only.

### Manual diagnostics

Open **Devices → Diagnostics**, choose a command and select **Read once**. Each click sends one command request (0x0800). The preview shows the inner command and payload. The session keeps the latest 30 entries in memory, newest first, including unsolicited reports received while the tab was closed. Copy relevant rows before disconnecting.

The request layouts are experimental. Full layout includes selectors and zeroed result fields. Selectors only sends the device class and measurement for 0x0842, signal type for 0x0243 or bus identifier for 0x0816. Empty omits the payload. For 0x0842, the single-slot option adds one pair containing the slot and zero. Change one field at a time and compare the transmitted bytes with the reply.

An acknowledgement alone provides no reading. A rejection can apply to the chosen layout, and a notification may arrive independently of any request. Compare UTC times and selectors before associating an incoming report with a request. Unrecognized layouts retain the raw bytes.

## Enrollment and Home Assistant

The inventory reads eight bytes per PowerG entry in [804] and four per Corbus entry in [903]. All-zero and all-FF records are empty. The address range determines the device family and slot. Wireless zone addresses are linked to their panel zone labels. The Devices page retains the original hex for hardware validation.

The WebSocket full state includes a devices array on each session. A devices_update replaces that session's array after enrollment, a trouble scan or a live report. The device_id combines the bus with the first 96 bits of SHA-256 over the enrollment record. Home Assistant scopes this to the panel session ID. Labels and slots can change without changing identity if the record stays the same. Identical records on one bus are flagged and excluded from export. A changed record produces a new identity. No raw enrollment bytes are sent to Home Assistant.

A device reports active trouble, tamper, low battery and supervision loss. Incomplete scans leave unconfirmed conditions unknown. A generic keypad trouble that cannot be uniquely attributed leaves matching keypad health incomplete. Restores and trouble memory are not active faults.

Hardware validation remains open for the exact serial, model, sticker ID and mutable fields within enrollment records. Capture paired inventory and physical labels for multiple devices, including one before and after moving slots. Verify that changes to device settings do not change the record. The current ID is an enrollment fingerprint, not a manufacturer serial.

## Home Assistant telemetry

Each session in `full_state` and each `devices_update` includes a `diagnostics` snapshot. It carries session start and initialization, enrollment and health scan times, inventory completeness and device count, confirmed active reports and the last recognized live alarm. A missing inventory or unresolved duplicate leaves the physical device count unknown. Health observations in memory, restored or stale do not count as confirmed active reports. These fields do not trigger new reads.

The separate `panel_activity` WebSocket message carries `session_id` and an `activity` object for recognized live `0110` events. Fields are `partition`, `code`, `received_at`, `wireless_key_action`, `alarm_source` and `zone_number`. A snapshot can restore the last alarm without replaying an action. The server retains it for the panel connection only.

| Live code (hex) | Interpretation |
| --- | --- |
| 215206 / 225206 | Wireless key disarm / arm |
| 010304–010306 | Wireless key fire, medical or panic |
| 020304–020306 | Corresponding wireless key restores |
| 010001–010200 | Zone alarm |
| 010301–010303 | Interactive fire, medical or panic |
| 015179–01517D | Smoke output or auxiliary input alarm |
| 01517F–0151DE | Keypad fire, medical or panic |

These associations use the event catalog. Panel firmware and reporting configuration determine which notifications actually arrive. Verify wireless key reporting on hardware before relying on automations. There is no fob identifier in these action codes. Generic arming notifications, opening a zone, retained alarm memory and downloaded history do not produce wireless key events.
