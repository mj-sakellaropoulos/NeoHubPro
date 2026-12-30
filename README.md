# NeoHubPro

NeoHubPro connects an alarm panel to a local web interface and Home Assistant. It is a fork of [NeoHub by Brian Humlicek](https://github.com/BrianHumlicek/NeoHub).

**Hardware coverage** — Only the HS3128 has been tested with this fork. Other PowerSeries Pro models and panels supported by upstream NeoHub are likely to work, but available commands, configuration layouts and firmware behavior can differ. Some features still need hardware verification even on the HS3128.

[Feature guide](FEATURES.md) · [Screenshot gallery](SCREENSHOTS.md) · [Remaining work](TODO.md)

## Disclaimer, maintenance, stability and other notes

- This software is not a life-safety device. As stated in the GPLv3, this software has NO WARRANTY. Use at your own risk.
    - Use of Virtual Zones and/or the Virtual Keypad can trigger false alarms. You assume responsibility for all consequences. Consult local laws before using. None of these functions are CP-01 compliant or have been evaluated by UL.
- The fork was developed by Codex 6.3 Astra Light with minimal human intervention. I simply added the features that I needed to finish my personal setup, but I will not be dedicating any time to maintaining this.
    - I may considering cleaning up the changes and upstreaming the changes at a later date.
    - I will not be publishing Docker images or any ready to use binaries.
- As of Dec. 26th 2026, most things seem to work stable on an bench-top test setup of HS3128. Your mileage may vary on other panels.
    - The virtual Keypad is still unstable with keypresses being missed, I would only use it for basic tasks.
- PowerSeries Pro panels have been available on Ebay at low-cost. They have more Zones, Users, PGMs, etc and a built-in communicator and Ethernet port, with the caveat that only Pro keypads can be reliably used on Pro panels (HS2LCDPRO and HS2LCDRFPRO9) which are more expensive and harder to source.
  
## Screenshots

| Virtual keypad | Virtual zones | Programmable outputs | Device health |
| :---: | :---: | :---: | :---: |
| [<img src="docs/screenshots/virtual-keypad.png" alt="Virtual keypad" width="145">](SCREENSHOTS.md#virtual-keypad) | [<img src="docs/screenshots/virtual-zones.jpg" alt="Virtual zones" width="260">](SCREENSHOTS.md#virtual-zones) | [<img src="docs/screenshots/programmable-outputs.jpg" alt="Programmable outputs" width="260">](SCREENSHOTS.md#programmable-outputs) | [<img src="docs/screenshots/device-health.jpg" alt="Device health" width="280">](SCREENSHOTS.md#device-health) |

[View all 13 screenshots](SCREENSHOTS.md)

## Run locally

From the repository root with the .NET 8 build tools installed, run

```sh
dotnet run --project NeoHub/NeoHub/NeoHub.csproj --no-launch-profile
```

Alternatively run `docker compose up -d --build` to build the fork locally. Open [Connections](http://localhost:8080/connections). The panel initiates the ITv2 connection to the server on TCP 3072 by default. Configure the panel integration address and port, match the integration identifier and access settings, and wait for initialization. Preserve existing monitoring settings. Use an isolated bench before enabling writes.

The web interface and WebSocket endpoint can operate the panel. Restrict access to trusted clients. The WebSocket endpoint does not enforce bearer-token authentication. Keep settings, key material, event exports and diagnostics private. Back up the persistence directory before upgrades. Use `NEOHUB_PERSIST_PATH` to override its location.

### HS3128 integration details (PowerSeries Pro)

**DLS 5 is optional.** You can read the ITv2 and event history connection settings from the LCD keypad. Enter `[*][8]` followed by the **panel installer code** to open installer programming. Before editing, back up the panel and confirm the session is free. Changing a shared access code can disconnect an existing service.

1. **Find the integration number.** Open `[851][422]`. Note all 12 characters, this should match the auto-detected entry in **Connections → Integration number (Session ID)** in NeoHubPro.
2. **Find the Session 1 key.** Open `[851][423]` (Integration Access Code). Note all 32 characters. For security, it is ideal to change this from the default of `12345678123456781234567812345678`.
3. **Configure Session 1.** Use the Ethernet settings below under `[851]`. The toggle patterns show options 1 through 8 from left to right. A dash means OFF.

| Section | Subsection | Enable | Disable | Pattern |
| --- | ---        | --- | --- | --- |
| `[851]` | `[425]` Integration Options 2 | 3 Ethernet, 4 Type 2 encryption, 5 ITv2 protocol | 1 Serial, 2 Cellular, 6–8 | `--345---` |
| `[851]` | `[426]` Integration Options 3 | 3 Real-time notification | 1 UDP polling, 2 TCP polling, **4 Notification follows poll**, 5 Firewall Friendly IP, 6–8 | `--3-----` |

**Keep option 4 ON in `[851][425]` and OFF in `[851][426]`.** On the HS3128 bench, only option 3 was enabled in `[426]`. The panel initiates a direct TCP connection to the notification port with both polling options disabled. On some firmware, the keypad shows `[425]` option 4 without a name. If DLS 5 lists it as reserved or gives it a different function, verify the firmware and driver mapping before writing.

| Section | Subsection | Setting | Value |
| ---     | --- | --- | --- |
| `[851]` | `[427]` | Polling interval | `00005` seconds |
| `[851]` | `[428]` | Integration server IP | NeoHubPro host's LAN address reachable from the panel. Replace the example `192.0.2.10` with your host address. |
| `[851]` | `[429]` | Notification port | `03072` by default. Match the NeoHubPro TCP listener. |
| `[851]` | `[430]` | Polling port | Leave at `03073`. Polling is disabled. |
| `[851]` | `[431]` | Server DNS name | Leave blank when using the IP address in `[428]`. |
| `[851]` | `[432]` | Outgoing port | `03076` **Change this from the default!** |

Enter ports in decimal. Exit programming with `[#]`. If your settings are correct, the ethernet port should become Active and the panel will start reaching out to NeoHubPro. As soon as the connection is detected, NeoHubPro will add a placeholder entry in the **Connections** page and start reading Panel configuration.

If you have changed the ITv2 Encryption Key in section `[851].[423]`, the automatic pull will not work until you update the value.

On the HS3128 bench, **ADC Enable** at `[382]` option 5 was OFF. This setting is outside `[851]`. Check existing monitoring requirements before changing it on another installation.

**Pro versus Neo:** The generic Connections hint lists `[851][700]` for Session 1 Type 2 on Neo. On the HS3128, use the 32-character field at `[851][423]` for Type 2 even though the generic hint also mentions `[423]` for an eight-digit Type 1 code. The DLS access code and installer code are separate credentials.

See the PowerSeries Pro reference manual for [the integration number](https://docs.johnsoncontrols.com/dsc/r/DSC/en-US/PowerSeries-Pro-Reference-Manual/1.3.1/Programming/Programming-descriptions/Communicator-Programming/851-Alternate-Communicator-Programming/Cellular-Options/422-Integration-Identification-Number) and [the Session 1 access code](https://docs.johnsoncontrols.com/dsc/r/DSC/en-US/PowerSeries-Pro-Reference-Manual/1.3.1/Programming/Programming-descriptions/Communicator-Programming/851-Alternate-Communicator-Programming/Cellular-Options/423-Session-1-Integration-Access-Code).

### DLSProNet setup for Event Buffer history (HS3128)

Live events arrive over ITv2. For historical reads, **NeoHubPro connects to the panel** over a separate TCP connection. Check that the NeoHubPro host can reach the panel's DLS port on the private network. An ITv2 session marked **Ready** only confirms the panel-to-server connection.

In **Connections**, edit the matching panel, enable **DLS event history** and save the following settings for that panel. Preserve leading zeros in all IDs and codes.

| NeoHubPro field | Where to find the value |
| --- | --- |
| Panel IP address | The panel communicator's LAN address. Section `[851][428]` contains the server address, so do not copy it here. |
| DLS port | Check [DLS Incoming Port](https://docs.johnsoncontrols.com/dsc/r/DSC/en-US/PowerSeries-Pro-Reference-Manual/1.3.1/Programming/Programming-descriptions/Communicator-Programming/851-Alternate-Communicator-Programming/Programming-Options/012-DLS-Incoming-Port) at `[851][012]`. Enter the decimal TCP port, normally `3062`. |
| DLS driver | Select **HS3128 · DLS5 (E1 / E3)**. The experimental **DLSProNet (94 / 92)** driver timed out on the HS3128 bench. |
| DLS panel ID | Check `[404]` (DLS/SA Panel ID). Leave blank if it matches the integration number at `[851][422]`. Otherwise enter the 12 hexadecimal digits from `[404]`. |
| TLink account | Read the four-digit hexadecimal **TLink access code** at `[851][011]`, also called the [Communicator Installer Code](https://docs.johnsoncontrols.com/dsc/r/DSC/en-US/PowerSeries-Pro-Reference-Manual/1.3.1/Programming/Programming-descriptions/Communicator-Programming/851-Alternate-Communicator-Programming/Programming-Options/011-Communicator-Installer-Code). The default is `CAFE`. This is separate from the panel installer code used with `[*][8]`. |
| DLS access code | Read the six hexadecimal digits at `[403]`. The HS3128 default is `312800`. |

Sections `[403]` and `[404]` are under [DLS Programming](https://docs.johnsoncontrols.com/dsc/r/DSC/en-US/PowerSeries-Pro-Reference-Manual/1.3.1/Programming-worksheets/DLS-Programming), outside `[851]`. When editing an existing profile, leave saved credential fields blank to keep their values.

1. Use the values currently programmed on the panel, which may differ from the defaults. Exit installer programming with `[#]` until the normal display returns. Close DLS 5 if it is running and let ITv2 initialization finish. A history download can briefly interrupt ITv2 and create connection events in the panel log.
2. Open **Event Buffer → DLS event history**, select **1 · Main** and click **Read counters** to verify access.
3. Set **Latest slots** to `10`, leave **Entire buffer** unchecked and click **Read history**. Empty slots can yield fewer than ten events.

See the [DLSProNet guide](docs/DLSProNet.md) for CLI use and troubleshooting, and the [Event Buffer guide](docs/EventBuffer.md) for protocol details.

## Optional listener restrictions

By default the web and panel listeners bind on all interfaces. Set `NEOHUB_PANEL_IP` to bind the panel listener to a specific local address. The following two environment variables control web access independently of the panel listener.

- Setting either `NEOHUB_WEB_IP` or `NEOHUB_CLIENTS` enables restricted mode. HTTP listens on localhost plus the optional local address in `NEOHUB_WEB_IP`. Built-in HTTPS stays on localhost in this mode.
- `NEOHUB_CLIENTS` accepts comma-separated client IP addresses for web and WebSocket requests. Loopback remains allowed. An empty list permits only loopback. Behind a proxy the check sees the direct peer, so restrict access at the proxy too.

Restart after changing these values. Keep addresses in deployment configuration. Access by IP does not authenticate individual users.

## What changed

| Component | Additions and fixes |
| --- | --- |
| Web app | Virtual keypad with monitor and emulator modes, LCD, indicator lights, audio, press and hold, banners and buzzer. The emulator starts on partition 1, keypad 1 by default. Disable automatic start per connection. Each browser must explicitly enable keys. |
| Panel Config | Read and verify virtual zone assignments in [560], send zone states and configure PGM types, command output partitions and attributes. On and Off operate every slot mapped to that partition and command output. Acknowledgement alone does not establish physical state. |
| Devices | Read PowerG and Corbus enrollment during installer configuration. [Device health](docs/Device-health.md) shows current trouble reports, restores and memory. Health checks run hourly by default. Inventory runs at startup and on demand. Set the intervals independently in Connections. |
| Panel and user services | Handle reconnects during initialization, bound user batches, refresh virtual assignments and distinguish active alarms from alarm memory. Installer access is needed for configuration and inventory. User management uses the master code. |
| TLink | Reassemble fragmented 0x0622 replies used by large reads, handle short transport reads, decode zone and alarm updates, and keep keypad notifications flowing when the panel omits a separate acknowledgement on an access-code transition. |
| Event Buffer and CLI | Retrieve history on demand with per-panel DLS settings, decode event ranges and display live ITv2 events separately. See [DLSProNet](docs/DLSProNet.md). |
| Home Assistant API | Publish virtual slot mappings and reported output states. Correlate bypass, banner, buzzer, virtual contact and PGM commands with results. Reject stale mappings before issuing a control command. |

## Live opening and closing events

Under **Event Buffer > Event Reporting Configuration**, select **Read configuration**. Check **Panel event buffer** separately from **Arming and disarming**. A working partition state feed can coexist with an empty live event list.

Reporting edits default to off. Set `EventReporting__AllowWrite=true` on the server to allow editing. Review the current bitmap and save only while disarmed. [Reporting controls and event correlation](docs/EventBuffer.md#reporting-configuration) explains the readback checks, per-user label lookup and Home Assistant events.

## Protocol guides

Each guide includes message layouts and sequence diagrams for the HS3128 implementation.

- [Virtual keypad](docs/VirtualKeypad.md) covers the shared display, keypresses, banners, buzzer and Home Assistant card.
- [Virtual zones](docs/VirtualZones.md) explains slot assignments, status flags and readback.
- [Devices](docs/Devices.md) covers PowerG and Corbus enrollment, device identity, trouble reports and open protocol questions.
- [Programmable outputs](docs/PGM.md) maps physical slots to partition commands and state reports.
- [Event buffer](docs/EventBuffer.md) covers live events and historical reads across a ring buffer wrap.

## Optional startup cache

Enable **Settings → Application Settings → Cache panel configuration** and save. The switch defaults to off in every environment and applies to all connections. With installer access, the next full read stores zone and partition labels and zone assignments under `panel-cache` in the persistence directory. Each panel and capability combination has a separate snapshot. Reconnecting within 12 hours can reuse it without extending its lifetime.

**Panel Config → Read Panel** bypasses the cache and replaces it. Use this after external programming changes. Entering installer write mode invalidates the snapshot. Status, virtual mappings, PGMs and inventory are still read live. **Panel Users → Read Users** loads users on demand while caching is enabled. User records and access codes are never included in the snapshot. Protect the persistence directory because labels may identify rooms.

## Home Assistant

Install the matching [NeoHubPro integration](https://github.com/mj-sakellaropoulos/NeoHubPro-Home-Assistant-Integration), retaining the `neohub` domain. Connect to the server on port 8080 using a host reachable from Home Assistant. For the virtual keypad, embed `/keypad/card/INTEGRATION_ID?matrix=true` using a browser-reachable URL. Set `Keypad__FrameOrigins` to a space-separated list of allowed Home Assistant origins including scheme and port. The defaults cover localhost and IPv4 loopback on port 8123. Use HTTPS for the card when the dashboard uses HTTPS.

## Source and verification

The solution includes the protocol source under `NeoHub/TLink` as a project reference. Existing assembly names, environment keys and persistence paths are retained for upgrades. Offline tests live in `NeoHub/TLink.Tests` and `NeoHub/NeoHub.Tests`. Run `dotnet test NeoHub.sln` to execute the suites. See [remaining work](TODO.md) for coverage gaps.

The manual publishing workflow uses this repository’s GitHub Container Registry namespace. The Home Assistant app image reference is updated on a release from the default branch. Until then use the local build. See [license](LICENSE.txt) and the [upstream project](https://github.com/BrianHumlicek/NeoHub) for attribution.
