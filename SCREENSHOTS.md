# NeoHubPro screenshots

[Back to the README](README.md) · HS3128 test bench · Device identifiers redacted

[Virtual keypad](#virtual-keypad) · [Banners and buzzer](#banners-and-buzzer) · [Panel overview](#panel-overview) · [Virtual zones](#virtual-zones) · [Programmable outputs](#programmable-outputs) · [Zone configuration](#zone-configuration) · [Partitions](#partitions) · [Panel users](#panel-users) · [Device health](#device-health) · [Device diagnostics](#device-diagnostics) · [Event buffer](#event-buffer) · [Connection options](#connection-options) · [Startup cache](#startup-cache)

## Virtual keypad

The emulator mirrors the panel LCD, indicators and light bar. **Enable keys** applies only to the current browser tab. Use Monitor mode for a read-only display.

![Virtual keypad in NeoHubPro](docs/screenshots/virtual-keypad.png)

## Banners and buzzer

Below the keypad, send two lines of text to a partition, a keypad or both. The buzzer controls select the pattern and duration independently.

![Banners and buzzer in NeoHubPro](docs/screenshots/banners-and-buzzer.png)

## Panel overview

Check the connection, partition state and zone contacts before choosing an arming mode.

![Panel overview in NeoHubPro](docs/screenshots/panel-overview.jpg)

## Virtual zones

**Panel Config → Virtual Zones** maps virtual slots to panel zones. The first two slots here control zones 10 and 11. **Send** writes all six flags and can trigger an alarm.

![Virtual zones in NeoHubPro](docs/screenshots/virtual-zones.jpg)

## Programmable outputs

**Panel Config → PGM** groups outputs by partition and command. On and Off affect every PGM in the group. Unknown means the panel has not confirmed the state.

![Programmable outputs in NeoHubPro](docs/screenshots/programmable-outputs.jpg)

## Zone configuration

Compare zone definitions, current states, attributes and partition assignments in one table.

![Zone configuration in NeoHubPro](docs/screenshots/zone-configuration.jpg)

## Partitions

Check which partitions are enabled and how many zones are assigned to each.

![Partitions in NeoHubPro](docs/screenshots/partitions.jpg)

## Panel users

Review active and disabled slots, code types, attributes and partition access. The labels and codes are hidden in this capture.

![Panel users in NeoHubPro](docs/screenshots/panel-users.jpg)

## Device health

The Corbus tab shows one enrolled keypad. The battery and bell troubles below it belong to the panel. See [device health](docs/Device-health.md) for how NeoHubPro matches reports.

![Device health in NeoHubPro](docs/screenshots/device-health.jpg)

## Device diagnostics

The experimental Diagnostics tab sends a single request and records replies. A rejection or a missing report leaves the measurement unconfirmed.

![Device diagnostics in NeoHubPro](docs/screenshots/device-diagnostics.jpg)

## Event buffer

Read recent or complete [DLS event history](docs/DLSProNet.md) on demand. Live ITv2 notifications appear separately. This view shows the controls before a download.

![Event buffer in NeoHubPro](docs/screenshots/event-buffer.jpg)

## Connection options

Each connection has its own keypad startup option, inventory interval and DLS profile. Set the interval to zero to keep startup reads and live updates without periodic scans.

![Connection options in NeoHubPro](docs/screenshots/connection-options.jpg)

## Startup cache

**Settings → Application Settings** lets you reuse recent configuration on reconnect. Status and enrollment still refresh from the panel.

![Startup cache in NeoHubPro](docs/screenshots/startup-cache.jpg)
