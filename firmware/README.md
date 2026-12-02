# Custom firmware

This is the source for `k10he_0ea3_custom_v7.bin`. It's Keychron's QMK fork with these changes:

- `changes.patch`: changes to Keychron's existing files.
- `host_status.c`: a new file, `keyboards/keychron/k10_he/host_status.c`.

The base is [Keychron/qmk_firmware](https://github.com/Keychron/qmk_firmware), branch `2025q3`, commit `57e682caa0a821e6de1b589e6f983f266151ab02`.

## What changed

| Change | Files |
|---|---|
| New raw HID command `0xAF`: status, select HE profile, Windows-key lock, profile names, backlight, base-layer override, key blocks. Also sends status updates over 2.4 GHz without being asked ([../docs/PROTOCOL.md](../docs/PROTOCOL.md)) | `host_status.c`, `k10_he.c`, `rules.mk` |
| The battery voltage as measured, before Keychron's backlight correction, kept for the status packet (`battery_get_raw_voltage`) | `wireless/battery.c/.h` |
| The Win/Mac switch handler tells `host_status.c` the switch position, for the base-layer override | `k10_he.c` |
| Hook so a keyboard's own code can handle raw HID commands that Keychron's common code doesn't (`kc_raw_hid_rx_kb`) | `keychron_raw_hid.c` |
| Hook so the Win+Tab / Win+E / Win+C keys can be blocked (`keychron_combo_blocked_kb`) | `keychron_common.c/.h` |
| Accept raw HID over the 2.4 GHz receiver (`WILRESS_RAW_ENABLE`, Keychron's spelling), and fix the call in `wireless.c` that kept it from building | `config.h`, `wireless.c` |
| Key sensors power down after the Launcher's *Auto-Sleep Timeout* instead of a fixed 30 minutes (`LPM_FOLLOW_CONNECTED_IDLE_TIME`) | `config.h`, `lpm.c` |
| Bounds check on the HE profile raw-read command, so an oversized request can't write past the reply buffer | `analog_matrix.c`, `profile.c` |
| ANSI USB PID changed from `0x0EA0` to `0x0EA3` to match the Special Edition board | `ansi/keyboard.json` |

The bounds fix and the wireless raw HID change were also proposed to Keychron as [Keychron/qmk_firmware#538](https://github.com/Keychron/qmk_firmware/pull/538) and [Keychron/qmk_firmware#539](https://github.com/Keychron/qmk_firmware/pull/539).

## Building

These steps use the [QMK MSYS](https://msys.qmk.fm/) environment on Windows; any working QMK setup will do.

```sh
git clone https://github.com/Keychron/qmk_firmware.git
cd qmk_firmware
git checkout 57e682caa0a821e6de1b589e6f983f266151ab02
git submodule update --init --recursive
git apply /path/to/firmware/changes.patch
cp /path/to/firmware/host_status.c keyboards/keychron/k10_he/
make keychron/k10_he/ansi:keychron
```

The output is `keychron_k10_he_ansi_keychron.bin` in the `qmk_firmware` folder (and in `.build/`).

**If your board's PID isn't `0x0EA3`**, set `"pid"` in `keyboards/keychron/k10_he/ansi/keyboard.json` back to your board's value before building. Flashing firmware with the wrong PID is a bad idea, because Keychron Launcher and other tools use the PID to identify the board. The ISO board (`0x0EA1`) gets the same changes from this patch except the PID line, but it hasn't been tested.

## Reproducibility

Building these steps should reproduce `k10he_0ea3_custom_v7.bin` byte for byte, except for two things: the build timestamp QMK embeds in the version string, and the last 4 bytes of the file, which change along with the timestamp. Check the prebuilt file against `SHA256SUMS`.
