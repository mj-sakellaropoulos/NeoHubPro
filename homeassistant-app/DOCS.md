# NeoHubPro

Run [NeoHubPro](https://github.com/mj-sakellaropoulos/NeoHubPro) as a Home Assistant app: a
management and integration bridge for DSC PowerSeries Neo alarm panels over the
ITv2/TLink protocol. The app runs the NeoHubPro web UI inside Home Assistant (via
ingress) and exposes the WebSocket API that the NeoHubPro integration uses.

## Installation

Use the [local server build](https://github.com/mj-sakellaropoulos/NeoHubPro#run-locally) until a container image has been published for this fork. The following steps require an app release with a published image.

1. In Home Assistant, go to Settings, Add-ons, Add-on Store.
2. Open the menu (top right), Repositories, and add:
   `https://github.com/mj-sakellaropoulos/NeoHubPro`
3. Install the **NeoHubPro** app, then start it. Open the web UI from the sidebar.

## Point your panel at NeoHubPro

On the communicator, set the integration server to this app's host and port
**3072** (section `[851]`). See the NeoHubPro README and docs for the full panel
programming. Once the panel connects, it appears in the NeoHubPro web UI.

## Using it from Home Assistant

The app registers discovery, so the **NeoHubPro** integration (installed
separately) should offer to configure itself automatically. If it does not,
add the integration manually and point it at this app's host with port **8080**.

## Ports

- **3072** - the DSC panel connects here (the communicator's integration server).
- **8080** - the NeoHubPro web UI and WebSocket API. The web UI is also available
  through the sidebar via ingress; port 8080 is exposed so the DSC Neo
  integration (which may run outside this container) can reach the WebSocket API.

## Settings storage

NeoHubPro stores its settings (panel connections, access codes, and so on) in the
app's configuration directory, so they survive restarts and updates.

## Support

Issues and questions: https://github.com/mj-sakellaropoulos/NeoHubPro
