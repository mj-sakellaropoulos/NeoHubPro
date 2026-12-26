# NeoHubPro remaining work

## Features

- Identify enrolled module models and serial formats from additional PowerG and Corbus configurations. Distinguish enrolled devices from currently supervised devices.
- Investigate the partition-only banner LCD update that can leave only the final character visible on the emulator. Verify indicator and buzzer behavior across keypad firmware.
- Confirm initial PGM state retrieval, expander ranges and timed output feedback. Keep unknown states explicit until the panel reports them.
- Validate the alternate DLS mode and support additional buffer layouts only with confirmed data. Investigate which panels support ITv2 historical reads.
- Add authenticated access controls for web, WebSocket and embedded keypad clients. Restrict deployments to trusted networks meanwhile.

## Tests

- Add offline fixtures for inventory range failures, PGM assignment changes, attribute preservation, rejected writes and grouped command output notifications.
- Cover automatic emulator startup, omitted acknowledgements, unrelated feedback and disconnects during queued keypresses.
- Exercise DLS wraparound and partial reads on additional hardware. Check reconnection after a download.
- Run the offline suites on the publication snapshot. Validate a clean installation, upgrade with saved settings, container build and Home Assistant app packaging.
- Expand the compatibility matrix beyond the HS3128 using redacted fixtures from other PowerSeries Pro and upstream-supported panels.
