# NeoHubPro

NeoHubPro connects an alarm panel to a local web interface and Home Assistant. It is a fork of [NeoHub by Brian Humlicek](https://github.com/BrianHumlicek/NeoHub).

**Hardware coverage** — Only the HS3128 has been tested with this fork. Other PowerSeries Pro models and panels supported by upstream NeoHub are likely to work, but available commands, configuration layouts and firmware behavior can differ. Some features still need hardware verification even on the HS3128.

## Run locally

From the repository root with the .NET 8 SDK installed, run

```sh
dotnet run --project NeoHub/NeoHub/NeoHub.csproj --no-launch-profile
```

Alternatively run `docker compose up -d --build` to build the fork locally. Open [Connections](http://localhost:8080/connections). The panel initiates the ITv2 connection to the server on TCP 3072 by default. Configure the panel integration address and port, match the integration identifier and access settings, and wait for initialization. Preserve existing monitoring settings. Use an isolated bench before enabling writes.

The web interface and WebSocket endpoint can operate the panel. Restrict access to trusted clients. The WebSocket endpoint does not enforce bearer-token authentication. Keep settings, key material, event exports and diagnostics private. Back up the persistence directory before upgrades. Use `NEOHUB_PERSIST_PATH` to override its location.

## What changed

| Component | Additions and fixes |
| --- | --- |
| Web app | Virtual keypad with monitor and emulator modes, LCD, indicator lights, audio, press and hold, banners and buzzer. The emulator starts on partition 1, keypad 1 by default. Disable automatic start per connection. Each browser must explicitly enable keys. |
| Panel Config | Read and verify virtual zone assignments in [560], send zone states and configure PGM types, command output partitions and attributes. On and Off operate every slot mapped to that partition and command output. Acknowledgement alone does not establish physical state. |
| Devices | Read PowerG and Corbus enrollment during installer configuration. [Device health](docs/Device-health.md) shows current trouble reports, restores and memory. Poll every 60 minutes by default or use 0 for startup reads and live notifications only. |
| Panel and user services | Handle reconnects during initialization, bound user batches, refresh virtual assignments and distinguish active alarms from alarm memory. Installer access is needed for configuration and inventory. User management uses the master code. |
| TLink | Reassemble fragmented 0x0622 replies used by large reads, handle short transport reads, decode zone and alarm updates, and keep keypad notifications flowing when the panel omits a separate acknowledgement on an access-code transition. |
| Event Buffer and CLI | Retrieve history on demand with per-panel DLS settings, decode event ranges and display live ITv2 events separately. See [DLSProNet](docs/DLSProNet.md). |
| Home Assistant API | Publish virtual slot mappings and reported output states. Correlate bypass, banner, buzzer, virtual contact and PGM commands with results. Reject stale mappings before issuing a control command. |

## Optional startup cache

Enable **Settings → Application Settings → Cache panel configuration** and save. The switch defaults to off in every environment and applies to all connections. With installer access, the next full read stores zone and partition labels and zone assignments under `panel-cache` in the persistence directory. Each panel and capability combination has a separate snapshot. Reconnecting within 12 hours can reuse it without extending its lifetime.

**Panel Config → Read Panel** bypasses the cache and replaces it. Use this after external programming changes. Entering installer write mode invalidates the snapshot. Status, virtual mappings, PGMs and inventory are still read live. **Panel Users → Read Users** loads users on demand while caching is enabled. User records and access codes are never included in the snapshot. Protect the persistence directory because labels may identify rooms.

## Home Assistant

Install the matching NeoHubPro integration, retaining the `neohub` domain. Connect to the server on port 8080 using a host reachable from Home Assistant. For the virtual keypad, embed `/keypad/card/INTEGRATION_ID?matrix=true` using a browser-reachable URL. Set `Keypad__FrameOrigins` to a space-separated list of allowed Home Assistant origins including scheme and port. The defaults cover localhost and IPv4 loopback on port 8123. Use HTTPS for the card when the dashboard uses HTTPS.

## Source and verification

The solution includes the protocol source under `NeoHub/TLink` as a project reference. Existing assembly names, environment keys and persistence paths are retained for upgrades. Offline tests live in `NeoHub/TLink.Tests` and `NeoHub/NeoHub.Tests`. Run `dotnet test NeoHub.sln` to execute the suites. See [remaining work](TODO.md) for coverage gaps.

The manual publishing workflow uses this repository’s GitHub Container Registry namespace. The Home Assistant app image reference is updated on a release from the main branch. Until then use the local build. See [license](LICENSE.txt) and the [upstream project](https://github.com/BrianHumlicek/NeoHub) for attribution.
