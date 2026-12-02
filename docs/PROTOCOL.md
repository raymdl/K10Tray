# Raw HID protocol: command 0xAF

The firmware adds one raw HID command, `0xAF`. It uses the standard QMK/VIA raw HID interface (usage page `0xFF60`, usage `0x61`), with 32-byte reports. On Windows each report has a leading report-ID byte of `0`, so the HID buffer is 33 bytes.

It works over the USB cable and over the 2.4 GHz receiver. Over 2.4 GHz the receiver shows up as its own USB device (Keychron VID `0x3434`, PID `0xD030`) with the same raw HID interface, and packets are passed through to the keyboard.

`0xAF` isn't used by Keychron or VIA. Requests with any other first byte go to Keychron's normal handlers unchanged, so Keychron Launcher keeps working.

This page describes protocol version 4 (custom firmware v7). Version 2 (firmware v5) had only `AF 01` to `AF 03` and status bytes 0 to 12.

## Requests

| Bytes | Meaning | Reply |
|---|---|---|
| `AF 01` | Get status | Status |
| `AF 02 <index>` | Select HE profile `<index>` (0-based) | Status |
| `AF 03 <mask>` | Set the Windows-key lock mask | Status |
| `AF 04 <index>` | Get the name of HE profile `<index>` | Name |
| `AF 05 <fields> <on> <effect> <hue> <saturation> <brightness> <speed>` | Read or set the backlight | Lighting |
| `AF 06 <layer>` | Override the base layer (`0` or `2`), or `FF` to follow the Win/Mac switch again | Status |
| `AF 07 <slot> <profile mask> <mods> <keycode>` | Set a key block | Status |

The rest of a request packet is ignored. Pad it to 32 bytes with zeros. Every reply starts `AF <sub-command with the high bit set> <result>`, so a reply can't be mistaken for a request; result `0` = ok, `1` = failed.

**Lock mask (`AF 03`):** when bit *n* is set, the GUI (Windows) keys and the Win+Tab / Win+E / Win+C keys do nothing while HE profile *n* is active. A key that was already held when the lock turned on still gets its release sent.

**Profile name (`AF 04`):** the reply is `AF 84 <result> <index> <28 bytes>`. The name is passed on as stored. Keychron Launcher stores 16-bit characters, high byte first, zero padded, so 14 characters at most. A profile that was never named comes back empty.

**Lighting (`AF 05`):** `<fields>` says which values to apply: bit 0 on/off, bit 1 effect, bit 2 hue, bit 3 saturation, bit 4 brightness, bit 5 speed. `0` only reads. A change is saved the way the lighting keys save one. Everything but "on" is ignored while the backlight is off, and a brightness at or below the level the brightness keys treat as off is raised just above it. The request fails, changing nothing, while one of the keyboard's indicators (profile change, pairing, battery level) has the backlight in a temporary state. That usually clears within a few seconds but can last, for example after the low-battery blink, so retry a few times at most. The reply is `AF 85 <result> <on> <effect> <hue> <saturation> <brightness> <speed> <highest effect> <highest brightness>`.

**Layer override (`AF 06`):** the K10 HE has two base layers, 0 (Mac) and 2 (Windows), normally chosen by the Win/Mac switch. The override selects one whatever the switch says, which makes the unused pair available as a second keymap. Moving the switch ends the override.

**Key blocks (`AF 07`):** three slots (0 to 2). A slot makes the keyboard ignore the basic key `<keycode>` while a profile in `<profile mask>` is active and all of `<mods>` are held: bit 0 Ctrl, bit 1 Shift, bit 2 Alt, bit 3 GUI, either side; `0` = always. For example `AF 07 00 02 04 2B` ignores Alt+Tab on profile 2. Keycode `0` clears the slot. The GUI keys themselves are refused here; the lock mask is for those. Keys set up as dynamic keystrokes bypass both the blocks and the lock.

The lock mask, the layer override and the key blocks are kept only in RAM and are gone when the keyboard powers up, so the host sends them again when the status shows they differ.

## Status packet

| Byte | Meaning |
|---|---|
| 0 | `0xAF` |
| 1 | Request sub-command with the high bit set (`0x81`, `0x82`, `0x83`, `0x86`, `0x87`) |
| 2 | Result: `0` = ok, `1` = failed (e.g. profile index out of range, unknown sub-command) |
| 3 | Protocol version, currently `4` |
| 4 | Battery % (`0xFF` on builds without wireless). Not measured in cable mode (transport `1`), so Switchboard keeps the last wireless reading |
| 5 | Flags: bit 0 = USB power present |
| 6 | Active HE profile (0-based) |
| 7 | Number of HE profiles |
| 8 | Transport (Keychron's `transport_t` value) |
| 9 | Charge state: `0` = not on USB power, `1` = charging, `2` = charge complete |
| 10–11 | Battery voltage in mV, little-endian. Includes Keychron's correction for backlight brightness |
| 12 | Current Windows-key lock mask |
| 13 | Most common actuation point among the active profile's keys, in 0.1 mm |
| 14 | Number of keys on rapid trigger |
| 15 | Shallowest actuation point in use, in 0.1 mm |
| 16 | Deepest actuation point in use, in 0.1 mm |
| 17 | Firmware build number, currently `7` |
| 18–19 | Battery voltage in mV as measured, before the backlight correction (`0` until the first measurement) |
| 20 | Layer override: `0` or `2`, `FF` = none |
| 21 | Base layer now in effect |
| 22–30 | The three key blocks, each `<profile mask> <mods> <keycode>` |
| 31 | Zero |

Bytes 13 to 16 are worked out per key: a key's own setting where it has one and the profile-wide setting otherwise. Keychron Launcher sets every key separately, so the profile-wide values alone say little. Keys in an advanced mode (dynamic keystroke, gamepad, toggle) are left out.

## Status sent without a request (2.4 GHz only)

When connected over 2.4 GHz, the keyboard also sends the status packet (`AF 81`) on its own:

- about 2 seconds after the link comes up;
- when the active profile or charge state changes (at most once a second);
- when the battery percentage has moved by two points or more (at most once a minute);
- every 5 minutes otherwise.

So the host never needs to poll. A reply to a request also counts as a status update and restarts the 5-minute wait.

Over the cable nothing is sent unprompted; the host asks with `AF 01`.

Every packet the keyboard receives over 2.4 GHz restarts its sleep countdown, so a host should not send requests on a timer.

## Telling stock firmware apart

Stock firmware never sends an `AF 8x` reply. Over USB, Switchboard sends the standard VIA protocol-version request (`01`) along with it. If the VIA request gets an answer and `AF 01` doesn't, the keyboard is on stock firmware.
