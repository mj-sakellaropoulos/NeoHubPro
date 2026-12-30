# NeoHubPro feature guide

[Setup](README.md) · [Screenshots](SCREENSHOTS.md) · [Open work](TODO.md)

NeoHubPro connects a panel to a local web interface and a WebSocket feed. The HS3128 is the only model tested with this fork. Other models may expose different sections, limits or commands. Keep the server on a trusted network and restrict access to its management interface.

## Choose a workflow

| Goal | Where to start | What to expect |
| --- | --- | --- |
| Connect a panel | Connections | One profile per integration number. Live traffic and history downloads have separate settings. |
| Check protection | Overview | Partition state, exit delay, zones and alarm indicators |
| Use a keypad | Virtual Keypad | Monitor or emulate a keypad, inspect indicators and send messages |
| Change a mapping | Panel Config | Zone assignments, virtual slots and programmable outputs |
| Find a fault | Devices | Enrollment, device identity, trouble details and last refresh |
| Identify who armed | Event Buffer | Live records, user attribution and reporting settings |
| Recover earlier events | Event Buffer > DLS history | On-demand download with panel timestamps |
| Inspect a connection | Diagnostics | Session, initialization and request failures |

## Connections and startup

Follow the [HS3128 setup](README.md#hs3128-integration-details-powerseries-pro) to configure the panel and server. A successful handshake establishes the transport. Wait for initialization to complete before editing configuration. The panel can report a maximum of 128 zones even when only a few are assigned.

- **Startup reads** collect capabilities, partition state, configured zones and available mappings. With installer access, inventory is deferred while the server cannot confirm that enabled partitions are disarmed. A previously verified zone list can keep unused zones out of the UI during that interval.
- **Optional caching** reuses compatible configuration for up to 12 hours. Live status and user credentials are excluded. Use **Panel Config > Read Panel** after programming changes. See [cache behavior](README.md#optional-startup-cache).
- **Panel Users** reads labels, attributes and partition assignments on demand using the master code. Label-only lookups for live activity never create editable user slots.
- **Large reads** support fragmented replies. A reconnect or incomplete read can leave data unavailable. Check the last successful read before making changes.

## Daily operation

**Overview** shows partition state and zone activity. During an exit delay the displayed mode is arming. A zone in alarm is different from an alarm retained in memory. Check active zones before treating a past alarm as current.

**Virtual Keypad** shares one panel-side display across clients. Monitor mode observes traffic. Emulator mode accepts keypresses after each browser explicitly enables keys. Automatic emulator startup defaults to partition 1, keypad 1 and can be disabled per connection. The LCD, status indicators, light bar and audible feedback follow incoming notifications. Browser audio policy can require a user gesture.

When delivery is uncertain, inspect the LCD before repeating a key. A repeated digit may change the command being entered. The banner controls send two lines with control value `0x04`. Partition and keypad targeting can produce different results, including incomplete text on the virtual LCD. Buzzer commands are separate. See [keypad behavior](docs/VirtualKeypad.md).

## Zones and outputs

| Feature | Configuration | Operational effect |
| --- | --- | --- |
| Bypass | Choose the zone and partition | Excludes the zone from protection according to panel rules |
| [Virtual zones](docs/VirtualZones.md) | Map a zone to a virtual slot in section 560 | Set open, tamper, fault, low battery, AC trouble or masked status |
| [Programmable outputs](docs/PGM.md) | Review type, attributes, partitions and command output | On or Off affects every slot sharing that partition and command |

Read back mappings before using controls in automations. A successful command acknowledgement alone cannot establish the electrical state of an output. Unknown feedback stays unknown. Virtual contacts can cause real alarms.

## Devices and maintenance

The **PowerG** and **Corbus** tabs separate wireless devices from wired modules. Stable identity follows enrollment data when a device moves to another slot. An integrated radio host can appear beneath its keypad. A decoded wireless enrollment ID and a manufacturing serial serve different purposes.

Inventory and health are separate. A completed scan establishes enrollment. Live faults and restores update trouble, tamper, supervision and battery indications where supported. Partial scans retain confirmed faults. An empty or incomplete report cannot establish that a particular device is online. Health checks default to hourly. Inventory defaults to startup and manual reads because each installer scan creates integration lead-in and lead-out records. In **Connections**, set either interval to `Off` or enter a duration such as `90m`, `1 day 6 hours` or `every two weeks`. Check the preview and save. Startup reads and live updates continue when scheduling is off.

Export inventory as JSON or CSV for comparisons. Remove identifiers and location labels before sharing. See [device identity](docs/Devices.md) and [health reporting](docs/Device-health.md).

## Events and attribution

1. Open **Event Buffer > Event Reporting Configuration** and read the current flags. The panel can send arm/disarm notifications while suppressing live buffer records.
2. If required, enable server-side editing with `EventReporting__AllowWrite=true`. While disarmed, select **Panel event buffer** and **Save**. The server checks for intervening changes, preserves reserved bits and verifies the result. **Discard changes** cancels local edits.
3. Check **Live events** for individual records. The page keeps the latest 250 notifications for the connection. Timestamps reflect server receipt.
4. For earlier records, use the [history reader](docs/DLSProNet.md). Close competing download sessions first. A download may interrupt live traffic and generate its own lead-in and lead-out records. Downloaded records use the panel clock.

The server streams every live record to Home Assistant. It also groups compatible opening or closing records for two seconds per partition. For example, interactive closing, user 1 and Away mode can arrive as three records describing one action. A missing label triggers a bounded lookup for that slot. Unavailable details stay empty. A user number alone cannot identify a wireless key.

Export events as JSON to preserve raw values or CSV for spreadsheet review. See [reporting flags, message layouts and examples](docs/EventBuffer.md).

## Home Assistant

The [integration guide](https://github.com/mj-sakellaropoulos/NeoHubPro-Home-Assistant-Integration/blob/master/FEATURES.md) covers entity discovery, daily controls, event triggers and the embedded keypad. Keep enrollment and installer programming on the panel or in the configuration tools. Use the live feed for automations and downloaded history for investigation.
