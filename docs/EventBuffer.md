# Event buffer

Use **Event Buffer** to watch live notifications or retrieve older records. The HS3128 bench supports live ITv2 notifications and on-demand DLS history. A missing notification during a disconnect may still appear in history. The two views use different clocks.

## Live ITv2 stream

```mermaid
sequenceDiagram
    participant P as Panel
    participant N as NeoHubPro
    participant U as Event Buffer page
    P->>N: 0110 partition and event code
    N->>N: Record receipt time and request alarm check
    N-->>U: Append event or undecoded payload
```

After the [ITv2 header](TLink-ITv2-Protocol.md), `0110` contains `C(partition) C(eventCode)`. Each compact integer begins with a byte count followed by significant big-endian bytes. The decoder requires exactly two fields. NeoHubPro keeps raw bytes on a decoding failure. The timestamp is when NeoHubPro received the message. There is no ring index in this payload.

The HS3128 rejected ITv2 probes `0100` (metadata), `0101` (number range), `0102` (single index) and `0106` (time range). Use the separate history reader on this model.

## Reporting configuration

The reporting page reads the current bitmap on demand. The application sequence is supplied by the session.

| Message | Payload in wire order |
| --- | --- |
| `0761` read | Sequence, reporting type `01`, event type `02` |
| `4761` response | Reporting type, event type, one-byte length, bitmap |
| `0762` write | Sequence, reporting type, event type, one-byte length, bitmap |

Setting numbers start at 1. For setting N, use byte `(N - 1) / 8` with integer division and mask `1 << ((N - 1) % 8)`. The page shows 43 positions. Settings 2, 3, 39 and 40 are reserved. Short responses leave absent settings unavailable. The writer preserves unrecognized bits and bytes.

Set `EventReporting:AllowWrite` to true in server configuration or use `EventReporting__AllowWrite=true` in the environment. The default is read-only. Checkbox changes stay local until **Save**. **Discard changes** restores the last read. Saving requires a disarmed panel and a fresh bitmap that matches the original. The server verifies the complete bitmap after a successful write. If confirmation fails, read again before retrying.

```mermaid
sequenceDiagram
    participant U as Event Buffer page
    participant N as NeoHubPro
    participant P as Panel
    U->>N: Read configuration
    N->>P: 0761
    P-->>N: 4761 current bitmap
    N-->>U: Supported flags and current values
    opt Explicit Save while disarmed
        U->>N: Edited flags
        N->>P: 0761
        P-->>N: 4761 fresh bitmap
        alt Original bitmap still matches
            N->>P: 0762 updated bitmap
            P-->>N: Success
            N->>P: 0761
            P-->>N: 4761 readback
            N-->>U: Compare all bytes and report result
        else Configuration changed
            N-->>U: Request a fresh read
        end
    end
```

## Live automation events

Check **Event Reporting Configuration** with **Read configuration**. The HS3128 returns the reporting bitmap in `4761` for `0761` selectors `01 02`. Bit 0 of the first byte enables `0110`. Arming notifications (`0232`) use bit 0 of the second byte and can work independently.

NeoHubPro sends one WebSocket `panel_activity` with an `event_buffer` record for every live notification. Home Assistant publishes it as `neohub_event_buffer`. Unknown codes and undecodable payloads are retained. Stored history is never replayed into automations.

A second `panel_activity` carries an `arm_disarm` summary for related records received within two seconds on the same session and partition. Opposite directions and conflicting details start a new group. When a user label is missing, NeoHubPro requests just that slot without entering programming mode or downloading access codes. Blank labels, busy panels and late replies can leave the summary with a user number only. Label-only responses are cached for the session without creating editable user slots.

| Observed closing code | Detail |
| --- | --- |
| `225209` | Interactive |
| `0411B9` | User 1 |
| `22520F` | Away |

These produce three raw events and one `neohub_arm_disarm` event with action `arm`, source `interactive`, user number 1 and mode `away`. Correlation is heuristic. No wireless key number is inferred from a user number.

## HS3128 history download

Configure the panel profile under **Connections** using the [DLSProNet setup and CLI guide](DLSProNet.md). NeoHubPro initiates TCP to the panel, normally on port 3062. Close other programming clients first. A download can briefly interrupt ITv2 and generate its own connection events.

```mermaid
sequenceDiagram
    participant U as Event Buffer page
    participant N as NeoHubPro
    participant P as Panel
    U->>N: Metadata or requested history window
    N->>P: Open DLS connection
    P-->>N: Greeting and panel identity
    N->>P: 22 access
    P-->>N: 50 acknowledgement
    N->>P: E1 buffer number
    P-->>N: E2 oldest, newest and saved positions
    opt History requested
        loop One contiguous batch at a time
            N->>P: E3 buffer, loop, start, count
            P-->>N: E4 records
        end
    end
    N->>P: 54 end
    P-->>N: 50 acknowledgement
    N-->>U: Counters and populated events
```

### Application payloads

Command bytes are hexadecimal. The table omits transport framing. Integers wider than one byte are big-endian.

| Command | Payload | Interpretation |
| --- | --- | --- |
| `22` | Three bytes | Six hexadecimal access digits packed into bytes |
| `E1` | `buffer:u8` | Buffer 1 has 1,000 slots, buffer 2 has 2,000 |
| `E2` | Three repetitions of `loop:u8 index:u16` | Nine bytes in oldest, newest, saved order |
| `E3` | `buffer:u8 loop:u8 start:u16 count:u16` | At most 29 slots without crossing the ring boundary |
| `E4` | Repeated `partition:u8 seconds:u32 code:u24` | Eight bytes per requested slot |
| `54` | Empty | Close the session |

For example, buffer 1 with newest index 2 in loop 4 needs two batches for the last five slots. Send `E3 01 03 03 E6 00 02` for indices 998–999 in loop 3, then `E3 01 04 00 00 00 03` for indices 0–2 in loop 4. This example assumes all five positions are available. Compare positions using both loop and index.

The empty marker `3F FF FF FF FF FF FF FF` consumes one slot and yields no event. Interpret seconds from 1970 as panel-local wall time. Unknown codes remain hexadecimal. Reading leaves the saved cursor unchanged and provides no erase operation.

### Experimental alternate mode

The alternate ProNet driver uses `94 buffer` for metadata and `92 buffer start:u16 count:u16` for records, both expecting `50` replies. Access timed out on the HS3128 before those requests could be verified. The eight-byte layout above applies to the HS3128 driver.

[Event Buffer screenshot](../SCREENSHOTS.md#event-buffer) · [History reader](../NeoHub/TLink/DLSProNet/DLSProNetAPI.cs) · [Record decoding](../NeoHub/TLink/DLSProNet/DlsEvents.cs) · [Live notifications](../NeoHub/TLink/ITv2/Messages/EventBufferRange.cs)

## Export

Use **Export** beside live events, downloaded history, single events or range results to save the current data as JSON or UTF-8 CSV. The DLS history search applies to every page. Range exports include decoded records only. Exporting uses data already loaded in the browser session and issues no panel commands. Panel times use the panel clock. Live timestamps record receipt by NeoHubPro.

CSV protects formula-like text with a leading apostrophe. Use JSON when exact text and data types matter. Event descriptions and raw fields may contain identifying information.
