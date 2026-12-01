# K10Tray

**Unofficial.** Not made by, affiliated with, or supported by Keychron.

K10Tray is a small Windows tray app for the Keychron K10 HE. It works over the 2.4 GHz receiver as well as the cable. It needs the custom firmware in this repo, because stock firmware doesn't accept commands from the PC over 2.4 GHz.

What it does:

- **Switches modes automatically** when a game you've listed starts, and switches back when it closes. A mode is a named setup, such as "Desktop" or "Gaming", that sets the keyboard's HE profile.
- **Shows the active mode and battery level** on the tray icon, plus a brief on-screen note when the mode changes.
- **Low-battery and charged notifications.**
- **Locks the Windows key** (and the Win+Tab / Win+E keys) on the profiles you choose.
- **Keeps the keyboard awake** while a listed game is running.

It can also handle two other devices, if you have them. Each is optional and found automatically:

- **Logitech mouse with onboard profiles:** shows its battery, and a mode can also select one of the mouse's onboard profile slots, so the keyboard and mouse switch together. Tested only on a PRO X3 Superstrike, where each slot carries its own click (HITS) settings, DPI and polling rate. Set the slots up in G HUB under *Settings → Onboard Mode*, then keep G HUB closed, or at least out of software mode, or it will override the slot.
- **SteelSeries Arctis Nova 7 Gen 2 headset:** shows its battery and whether it is on.

With a headset present, the icon shows the three batteries as a ring in thirds around the mode number: headset on top, keyboard lower left, mouse lower right.

The firmware changes are small. They're documented in [docs/PROTOCOL.md](docs/PROTOCOL.md) so people with other Keychron QMK keyboards can port them; see [docs/PORTING.md](docs/PORTING.md).

## Supported hardware

| Board | USB PID | Prebuilt firmware |
|---|---|---|
| K10 HE Special Edition, ANSI | `0x0EA3` | [firmware/k10he_0ea3_custom_v5.bin](firmware/k10he_0ea3_custom_v5.bin) |

The prebuilt binary is **only** for PID `0x0EA3`. Keychron's published source has only `0x0EA0`/`0x0EA1` for the K10 HE. If your board has a different PID, don't flash this file: build your own from the patch (see [firmware/README.md](firmware/README.md)).

To find your PID: plug the keyboard in with the cable, open Device Manager, find the keyboard under *Keyboards* or *Human Interface Devices*, then go to *Properties → Details → Hardware Ids*. Look for `VID_3434&PID_xxxx`.

## Warning

**You flash firmware at your own risk.** The STM32 chip's built-in DFU bootloader can't be overwritten, so a bad flash can normally be recovered: hold **Esc** while plugging in the cable, then flash your backup. Still, this is a firmware flash on hardware you paid for.

Before you flash:

- **Export your Keychron Launcher settings** (keymap, HE profiles, lighting). Flashing resets them, and you'll need to re-import them.
- **Back up the stock firmware** from your own keyboard first. [docs/FLASHING.md](docs/FLASHING.md) shows how. This repo doesn't include Keychron's stock firmware.
- **Don't accept a firmware update in Keychron Launcher afterwards.** It replaces the custom build with stock firmware, and the tray app's features stop working until you flash again.

## Quick start

1. Flash the custom firmware: [docs/FLASHING.md](docs/FLASHING.md).
2. Get the tray app. A prebuilt `app\K10Tray.exe` is included (SHA-256 in `app\SHA256SUMS`); it's unsigned, so Windows SmartScreen may warn the first time. To build it yourself instead, run `app\build.cmd`. It uses the C# compiler that ships with Windows (.NET Framework 4.x), so nothing needs installing.
3. Run `K10Tray.exe`. On first run it creates `config.ini` next to itself; [app/config.example.ini](app/config.example.ini) shows every setting.
4. Right-click the tray icon:
   - **Games → Add running program** or **Add program from disk** to link a game to a mode.
   - **Lock Windows key on** to choose keyboard profiles.
   - **Start with Windows** to run at sign-in.

Modes are listed in the `[modes]` section of `config.ini`, one per line: `Gaming = keyboard 2, mouse 2`. Leave a device out of a mode to leave it alone. Switching the keyboard's profile with its Fn keys selects the first mode that uses that profile.

Run `K10Tray.exe --log` to write `K10Tray.log` next to the exe for troubleshooting.

## Repo layout

- `app/`: tray app source (one C# file), prebuilt exe and its SHA-256, build script, icon, example settings.
- `firmware/`: the patch against Keychron's QMK source, the new `host_status.c`, the prebuilt binary and its SHA-256.
- `docs/`: flashing guide, raw HID protocol, porting notes.

## License

GPL-2.0-or-later (see [LICENSE](LICENSE)). The firmware is a modified version of [Keychron's QMK fork](https://github.com/Keychron/qmk_firmware), which is GPL-licensed. The tray app uses the same license for simplicity.

Keychron and K10 are trademarks of Keychron. They're used here only to say which hardware this works with.
