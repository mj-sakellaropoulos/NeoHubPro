# NeoHubPro remaining work

See the [feature guide](FEATURES.md) for shipped functionality and [protocol guides](README.md#protocol-guides) for current behavior.

## Operational priorities

- [ ] Investigate repeated invalid-partition responses during initialization and refresh. Distinguish unsupported partitions from failed reads of enabled partitions. Keep the inventory safety check when partition status is uncertain.
- [ ] Identify which optional section read is rejected after disarm. Include the section and requested range in failure diagnostics without logging codes or payloads.
- [ ] Add authentication and authorization for the web interface, WebSocket and embedded keypad. Limit access to trusted networks in the meantime.

## Protocol and hardware questions

- [ ] **Wireless keys** — Confirm whether a separate notification carries a key slot or enrollment ID. The observed disarm contained a source record and a user record. Neither identified the individual key. Do not infer identity from user assignments.
- [ ] **Device health** — Confirm selectors, units and device scope for `0x0842`, `0x0243` and `0x0816` before exposing measurements. Verify supervision and low-battery transitions against real faults. See [device diagnostics](docs/Devices.md).
- [ ] **Enrollment** — Extend model coverage beyond confirmed IDs. Verify slot moves, replacement, multiple radio hosts and ambiguous keypad reports on more installations.
- [ ] **Keypad** — Check partition-only banner rendering across firmware versions and verify how combined targeting affects other physical keypads. Confirm the upper control bits before exposing additional options. See [banner behavior](docs/VirtualKeypad.md#banners-and-sound).
- [ ] **PGMs** — Verify initial state retrieval, expander ranges, grouped outputs and timed restores. Preserve unknown state until feedback arrives.
- [ ] **History** — Validate the alternate history driver and additional buffer layouts on hardware. Check partial downloads, ring wrap and live reconnection. Track ITv2 history support separately from live `0x0110` reporting.

## Regression and release checks

- [ ] Exercise independent polling schedules, disarm deferral, interrupted inventory ranges and recovery after a failed scan.
- [ ] Cover short and extended reporting bitmaps, reserved-bit preservation, concurrent edits, rejected writes and mismatched readback.
- [ ] Cover overlapping openings and closings on multiple partitions, missing or delayed user labels, and disconnects during correlation.
- [ ] Exercise automatic emulator startup, missing acknowledgements, unrelated feedback and disconnects with queued keypresses.
- [ ] Cover PGM assignment changes, attribute preservation, rejected writes and grouped state notifications.
- [ ] Run the offline suites before release. Check fresh installation, upgrade with saved settings, container build and Home Assistant app packaging.
- [ ] Expand compatibility coverage beyond the HS3128 using redacted fixtures and hardware verification.
