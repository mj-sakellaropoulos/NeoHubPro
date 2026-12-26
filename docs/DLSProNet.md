# DLSProNet event history

NeoHubPro can open a separate, short-lived TCP session to the panel to read historical events. The normal ITv2 session runs in the opposite direction. A working ITv2 connection does not establish that the panel's DLS port is reachable.

## Read from the web app

1. Close other programming clients. A history download may interrupt ITv2 temporarily and add connection events to the panel log.
2. In **Connections**, edit the panel's DLS profile. Supply its IP address and port (default 3062), a four-digit hexadecimal account and a six-digit hexadecimal DLS access code. The panel ID defaults to the integration number. Override it if the twelve-digit hexadecimal IDs differ.
3. Select **HS3128**, save and open **Event Buffer**. Start with metadata and then read a small number of recent events from buffer 1. Select the second buffer or the entire history only when needed.
4. Check the panel clock when interpreting results. Labels reflect the configuration available at download time. Unknown event codes remain visible in hexadecimal.

The account and access code are protected per integration using ASP.NET Core Data Protection. Keep the persistence directory and its key ring private. On Windows the keys use DPAPI. On other systems protect the directory with filesystem permissions and encrypted storage. After moving hosts you may need to re-enter both values.

## Read from the command line

From the repository root, replace the documentation IP with the panel IP.

```sh
dotnet run --project NeoHub/ProNet.Cli -- info --host 192.0.2.10 --trace
dotnet run --project NeoHub/ProNet.Cli -- read --host 192.0.2.10 --count 10
dotnet run --project NeoHub/ProNet.Cli -- read --host 192.0.2.10 --buffer 1 --all --json > events.json
```

Use the interactive prompts for credentials. Automation can supply DLS_HOST, DLS_PANEL_ID, DLS_ACCOUNT and DLS_ACCESS_CODE via the process environment. Keep exports outside source control. Trace output goes to standard error. Ctrl+C requests cancellation.

The default read selects the newest 50 slots. Use `--start` with `--count` for an explicit position. A full read excludes both options. An empty slot consumes a position and yields no event. An info request reads counters only.

## Wire behavior and coverage

See the [event buffer protocol guide](EventBuffer.md) for sequence diagrams, byte layouts and a worked example of a read across the ring boundary.

| Mode | Metadata | Records | Status |
| --- | --- | --- | --- |
| hs3128 | E1 → E2 | E3 → E4 | Successful reads on the HS3128 |
| pronet | 94 → 50 | 92 → 50 | Experimental alternate framing. Access timed out on the HS3128. |

The client verifies the greeting and panel identity before sending access command 22. It requests metadata, bounds the requested window and closes with 54. Reads do not advance the saved DLS cursor, clear history or write configuration. Only one download per address runs at a time within a process.

On the HS3128 the nine metadata bytes contain three loop/index pairs for oldest, newest and saved positions. Each pair uses a one-byte loop and a big-endian 16-bit index. Buffers 1 and 2 use ring sizes of 1,000 and 2,000 respectively. A read breaks at wrap boundaries and requests at most 29 records per batch.

Each eight-byte record contains a partition byte, four big-endian seconds measured from 1970 in panel-local wall time and a three-byte event code. A leading 3F followed by seven FF bytes denotes an empty slot. Keep the loop and index together when comparing successive reads.

## Troubleshooting

- If access fails, verify the panel identity, configured account, credentials, DLS window and selected mode. Avoid repeated automatic login attempts.
- The ITv2 live event feed uses 0110 and records local receipt time. It is independent of downloaded history. The HS3128 rejected the experimental ITv2 history requests 0100, 0101, 0102 and 0106. Use the DLS history controls for this panel.
- If the panel reconnects during a read, wait for initialization before attempting further controls. Record the firmware, mode, buffer and redacted error details when reporting failures.
