# Raw HID protocol: command 0xAF

The firmware adds one raw HID command, `0xAF`. It uses the standard QMK/VIA raw HID interface (usage page `0xFF60`, usage `0x61`), with 32-byte reports. On Windows each report has a leading report-ID byte of `0`, so the HID buffer is 33 bytes.

It works over the USB cable and over the 2.4 GHz receiver. Over 2.4 GHz the receiver shows up as its own USB device (Keychron VID `0x3434`, PID `0xD030`) with the same raw HID interface, and packets are passed through to the keyboard.

`0xAF` isn't used by Keychron or VIA. Requests with any other first byte go to Keychron's normal handlers unchanged, so Keychron Launcher keeps working.

## Requests

| Bytes | Meaning |
|---|---|
| `AF 01` | Get status |
| `AF 02 <index>` | Select HE profile `<index>` (0-based), then reply with status |
| `AF 03 <mask>` | Set the Windows-key lock mask, then reply with status |

**Lock mask:** when bit *n* is set, the GUI (Windows) keys and the Win+Tab / Win+E / Win+C keys do nothing while HE profile *n* is active. A key that was already held when the lock turned on still gets its release sent. The mask is kept only in RAM and resets to 0 when the keyboard powers up, so the host sends it again whenever the keyboard's value differs.

The rest of a request packet is ignored. Pad it to 32 bytes with zeros.

## Reply / status packet

| Byte | Meaning |
|---|---|
| 0 | `0xAF` |
| 1 | Request sub-command with the high bit set (`0x81`, `0x82`, `0x83`), so a reply can't be mistaken for a request |
| 2 | Result: `0` = ok, `1` = failed (e.g. profile index out of range, unknown sub-command) |
| 3 | Protocol version, currently `2` (what custom firmware v5 reports; this is not the firmware build number) |
| 4 | Battery % (`0xFF` on builds without wireless). Not measured in cable mode (transport `1`), so K10Tray keeps the last wireless reading |
| 5 | Flags: bit 0 = USB power present |
| 6 | Active HE profile (0-based) |
| 7 | Number of HE profiles |
| 8 | Transport (Keychron's `transport_t` value) |
| 9 | Charge state: `0` = not on USB power, `1` = charging, `2` = charge complete |
| 10–11 | Battery voltage in mV, little-endian |
| 12 | Current Windows-key lock mask |
| 13–31 | Zero |

## Status sent without a request (2.4 GHz only)

When connected over 2.4 GHz, the keyboard also sends the status packet (`AF 81`) on its own:

- about 2 seconds after the link comes up;
- when the active profile or charge state changes (at most once a second);
- every 5 minutes otherwise. This is how battery changes reach the host.

So the host never needs to poll. A reply to a request also counts as a status update and restarts the 5-minute wait.

Over the cable nothing is sent unprompted; the host asks with `AF 01`.

## Telling stock firmware apart

Stock firmware never sends an `AF 8x` reply. Over USB, K10Tray sends the standard VIA protocol-version request (`01`) along with it. If the VIA request gets an answer and `AF 01` doesn't, the keyboard is on stock firmware.
