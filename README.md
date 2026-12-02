# Switchboard

**Unofficial.** Not made by, affiliated with, or supported by Keychron.

Switchboard (first released as K10Tray) is a small Windows tray app for the Keychron K10 HE. It works over the 2.4 GHz receiver as well as the cable. It needs the custom firmware in this repo, because stock firmware doesn't accept commands from the PC over 2.4 GHz.

What it does:

- **Switches modes automatically** when a game you've listed starts, and switches back when it closes. A mode is a named setup, such as "Desktop" or "Gaming", that sets the keyboard's HE profile and, if you want, its backlight (on at a brightness you choose, or off).
- **Shows the active mode and battery level** on the tray icon, plus a brief on-screen note when the mode changes (in the screen corner you choose).
- **A window for everything else:** double-click the tray icon for a card per device (battery, charging and connection state, roughly how long the charge will last, and what the active profile is set to), the list of games, the modes and the settings.
- **Shows what each profile does:** the keyboard reports its profile names as set in Keychron Launcher, the actuation point most of its keys use, how many keys are on rapid trigger, and its backlight.
- **A quick panel:** right-click the tray icon for each battery, the modes and an auto-switch toggle.
- **Low-battery and charged notifications.** "Charged" can be a level below full, such as 90%, for unplugging early.
- **Locks the Windows key** (and the Win+Tab / Win+E keys) on the profiles you choose.
- **Keeps the keyboard awake** while a listed game is running.

It can also handle two other devices, if you have them. Each is optional and found automatically:

- **Logitech mouse with onboard profiles:** shows its battery, active slot, polling rate and DPI, and a mode can also select one of the mouse's onboard profile slots, so the keyboard and mouse switch together. Tested only on a PRO X3 Superstrike, where each slot carries its own click (HITS) settings, DPI and polling rate; Switchboard reads those from the mouse and shows them for every slot that is switched on. Set the slots up in G HUB under *Settings → Onboard Mode*, then keep G HUB closed, or at least out of software mode, or it will override the slot.
- **SteelSeries Arctis Nova 7 Gen 2 headset:** shows its battery and whether it is on.

With a headset present, the icon shows the three batteries as a ring in thirds around the mode number: headset on top, keyboard lower left, mouse lower right. A battery that is charging has a white cap on its gauge that slowly pulses.

The keyboard works its battery level out from the battery's voltage, which reads high while it charges. Switchboard shows an estimate while the keyboard is on the cable, and says so.

The firmware changes are small. They're documented in [docs/PROTOCOL.md](docs/PROTOCOL.md) so people with other Keychron QMK keyboards can port them; see [docs/PORTING.md](docs/PORTING.md).

## Supported hardware

| Board | USB PID | Prebuilt firmware |
|---|---|---|
| K10 HE Special Edition, ANSI | `0x0EA3` | [firmware/k10he_0ea3_custom_v7.bin](firmware/k10he_0ea3_custom_v7.bin) |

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
2. Get the tray app. A prebuilt `app\Switchboard.exe` is included (SHA-256 in `app\SHA256SUMS`); it's unsigned, so Windows SmartScreen may warn the first time. To build it yourself instead, run `app\build.cmd`. It uses the C# compiler that ships with Windows (.NET Framework 4.x), so nothing needs installing.
3. Run `Switchboard.exe`. On first run it creates `config.ini` next to itself; [app/config.example.ini](app/config.example.ini) shows every setting.
4. Double-click the tray icon to open the window:
   - **Games:** *Add running program* or *Add program...* to link a game to a mode.
   - **Modes:** what each mode sets, and the keyboard profiles to lock the Windows key on.
   - **Settings:** switching, notifications, and *Start with Windows*.

A mode sets a keyboard profile and, if you want, a mouse slot and the keyboard's backlight. Leave one out of a mode to leave it alone. Switching the keyboard's profile with its Fn keys selects the first mode that uses that profile. The settings are kept in `config.ini`, which can also be edited by hand; modes are in its `[modes]` section, one per line: `Gaming = keyboard 2, mouse 2, light 60`.

Switchboard keeps a small `battery-history.csv` next to the exe, which is what the time-left estimate is worked out from.

Run `Switchboard.exe --log` to write `Switchboard.log` next to the exe for troubleshooting.

## Repo layout

- `app/`: tray app source (two C# files), prebuilt exe and its SHA-256, build script, icon and the program that draws it, example settings.
- `firmware/`: the patch against Keychron's QMK source, the new `host_status.c`, the prebuilt binary and its SHA-256.
- `docs/`: flashing guide, raw HID protocol, porting notes.

## License

GPL-2.0-or-later (see [LICENSE](LICENSE)). The firmware is a modified version of [Keychron's QMK fork](https://github.com/Keychron/qmk_firmware), which is GPL-licensed. The tray app uses the same license for simplicity.

Keychron and K10 are trademarks of Keychron. They're used here only to say which hardware this works with.
