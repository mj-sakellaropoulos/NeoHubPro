# Virtual keypad

The **Virtual Keypad** page and the Home Assistant card share one keypad selection and LCD image per NeoHubPro panel session. Stopping the keypad affects both views. Each browser tab controls its own key lock.

## Session lifecycle

Under **Connections**, automatic keypad startup defaults to enabled. After panel initialization NeoHubPro selects partition 1, keypad 1 in Emulator mode. Select Monitor for passive viewing. To change the target, stop the current selection first.

```mermaid
sequenceDiagram
    participant B as Browser
    participant N as NeoHubPro
    participant P as Panel
    N->>P: 0F00 select partition, keypad, mode
    P-->>N: 0502 command result or 0501 error
    opt Selection succeeds
        P-->>N: 0F02 first LCD patch
        N-->>B: Render shared display
        opt Emulator with keys enabled in this tab
            B->>N: Key press
            N->>P: 0F01 key notification
        end
        loop As the panel changes
            P-->>N: 0F02 text, 0F03 cursor or 0F04 indicator
            N-->>B: Updated display
        end
        N->>P: 0F00 mode 0 on Stop
    end
```

The server filters updates by both address fields. Input requires a selected emulator, a valid LCD update, no pending selection and no selection error. A key notification has no command sequence or individual acknowledgement. If delivery is uncertain, check the LCD before unlocking keys again. Repeating a digit can change the entry.

### Key delivery on the HS3128

NeoHubPro serializes keypresses in each tab. A queued key has four seconds to reach the front, then a separate four-second response window. A queue timeout means the waiting key was never sent. A response timeout leaves delivery uncertain. Both lock the tab to prevent subsequent digits from being entered out of context. No key is retried automatically.

The normal response is a transport `SimpleAck`. During rapid navigation the panel sometimes omitted it and returned a key click. For short left and right presses only, NeoHubPro also accepts a standalone `0246` with the matching receiver sequence, partition, type 9 and duration 0. This is indirect evidence because the buzzer report has no keypad ID. The notification still reaches the audio handler. A click alone cannot confirm digits, held keys or emergency actions.

## ITv2 payloads

Hexadecimal command IDs below omit the [session envelope](TLink-ITv2-Protocol.md) and command sequence where applicable. `C` means a byte count followed by significant big-endian bytes. `L` means a one-byte length followed by that many bytes. Other fields occupy one byte each.

Each `0Fxx` payload starts with `C(partition) C(keypad)`. Both addresses are one-based.

| ID | Remaining fields | Meaning |
| --- | --- | --- |
| `0F00` | `mode` | 0 stop, 1 monitor, 2 emulator |
| `0F01` | `key` | Codes 0–21 or 23 decimal, with bit 7 set for a hold |
| `0F02` | `L(blink) row column byteCount format text` | Replace cells starting at zero-based offset `16 × row + column` |
| `0F03` | `style row column` | 0 hidden, 1 visible, 2 block |
| `0F04` | `indicator state` | Indicator 1–11, state 0–17 decimal. Only that indicator changes. |

For example, `01 01 01 01 02` selects P1/K1 in Emulator mode with `0F00`. An `0F02` suffix of `00 00 00 02 02 4F 4B` writes “OK” at the top left. The other 30 cells retain their previous contents. The blink map covers the entire display, with the first cell in bit 0 of the first byte and up to four bytes total. Formats 0/1 use ASCII, 2 UTF-8, 3 big-endian UTF-16 and 4 Windows-1252. Invalid patches leave the previous display intact.

## Banners and sound

These are separate commands. Each starts with `L(partitionMask) L(keypadMask)`. Target 1 is bit 0 of the first byte. A banner can omit either selector with `00`.

| ID | Fields after masks | Purpose |
| --- | --- | --- |
| `0913` | `01 04 00 00 C(duration) 02 L(text)` | Control `04`, row and column zero, UTF-8 text |
| `0914` | `C(type) C(duration)` | Buzzer type 0–36 decimal |

NeoHubPro pads line one to 16 characters, appends line two and trims trailing spaces before encoding. Partition buzzer notification `0246` carries `C(partition) type C(duration)`. Browser audio may require a user gesture.

### Displaying the same banner on both keypads

Choose **Partition + keypad**, enter up to 16 printable ASCII characters on line 1, leave line 2 empty and select **Also display on emulator (HS3128)**. The option resets after sending. Use the regular physical keypad route for two lines or when the message must stay on one keypad.

1. NeoHubPro sends a partition-wide `0913` with format 2 and UTF-16LE bytes without a byte order mark. The emulator receives the text through a real `0F02` LCD update. Physical keypads may show only the first character.
2. After acknowledgement and a 900 ms pause, NeoHubPro sends the same text in UTF-8 with both selectors. This updates the selected physical keypad. Other physical keypads on the partition may retain the first character until expiry. If the second command fails, the first has already taken effect.

The bench accepted 32 bytes of little-endian text. A 42-byte example returned `06`, and format 3 returned `05`. With ordinary ASCII in the partition broadcast, even-length strings produced a blank frame and odd lengths left the last character at zero-based position `length / 2` rounded down. This was visible in the incoming LCD data before rendering.

With the same two-line ASCII payload, controls `04`, `0C`, `14`, `24`, `44` and `84` all produced the same incomplete emulator frame. Control `00` was acknowledged without a banner update. The upper bits have no confirmed beep or persistence meaning. The default remains `04`.

## Home Assistant

Set `Keypad__FrameOrigins` on NeoHubPro to the exact Home Assistant origin, including scheme and port. Use HTTPS for both sites on an HTTPS dashboard. The browser must reach NeoHubPro directly. Replace the placeholder with the connection’s integration number and keep the resulting URL private.

```yaml
type: iframe
url: "https://panel.example.invalid/keypad/card/INTEGRATION_ID?matrix=true"
aspect_ratio: "125%"
grid_options:
  columns: 12
  rows: 11
```

Omit `?matrix=true` for the plain font. The iframe uses NeoHubPro’s keypad page directly. Home Assistant does not create another panel session or relay keypresses through entities.

[Keypad screenshots](../SCREENSHOTS.md#virtual-keypad) · [Wire messages](../NeoHub/TLink/ITv2/Messages/VirtualKeypad.cs) · [Display state](../NeoHub/NeoHub/Services/Models/KeypadDisplay.cs)
