# Porting to other Keychron keyboards

Only the K10 HE (PID `0x0EA3`) has been built and tested. These notes are for people who want to try the same changes on another board in Keychron's QMK fork (branch `2025q3`). Nothing here has been tested on other boards.

## Shared changes (not board-specific)

These parts of `changes.patch` are in `keyboards/keychron/common/` and apply to every Keychron board:

- `keychron_raw_hid.c`: the `kc_raw_hid_rx_kb()` hook that passes unknown raw HID commands to the board.
- `keychron_common.c/.h`: the `keychron_combo_blocked_kb()` hook (used by the Windows-key lock).
- `wireless/wireless.c`: the call fix that lets `WILRESS_RAW_ENABLE` build.
- `wireless/lpm.c`: the optional `LPM_FOLLOW_CONNECTED_IDLE_TIME` (only matters on HE / analog-matrix boards).
- `analog_matrix/*`: the profile raw-read bounds fix (HE boards).
- `wireless/battery.c/.h`: `battery_get_raw_voltage()`, which `host_status.c` reports.

## Per-board steps

1. Copy `host_status.c` into the board's folder and add `SRC += host_status.c` to its `rules.mk`.
2. Call `host_status_task()` from the board's `keychron_task_kb()`. Many boards already define that function in their `<board>.c`; add the call at the top. If a board doesn't define it, add one:
   ```c
   void host_status_task(void);
   void keychron_task_kb(void) { host_status_task(); }
   ```
3. In the board's `config.h`, inside `#ifdef LK_WIRELESS_ENABLE`, add `#define WILRESS_RAW_ENABLE`. For an HE board you can also add `LPM_FOLLOW_CONNECTED_IDLE_TIME`.
4. `host_status.c` defines `process_record_keychron_kb()` for the Windows-key lock. If the board already defines that function (for example `c100_8k`), merge the two.
5. **Non-HE boards** don't have HE profiles. `host_status.c` includes `profile.h` and uses the profile functions and the per-key travel settings, so on those boards you need to remove the profile parts: report profile `0`, a count of `0`, zero for the travel summary, and fail `AF 02` and `AF 04`. Battery, charge state and status updates don't depend on profiles.
6. The base-layer override expects the board's `dip_switch_update_kb()` to call `host_status_os_switch(active)` after it sets the layer, as the patch does in `k10_he.c`, and assumes base layers 0 and 2. Without that call the override is lost whenever the firmware reads the switch again, which it does on every wake-up. The lighting command needs RGB Matrix.
7. Leave the board's USB PID alone unless your hardware really reports a different one.
8. **Back up your stock firmware first** ([FLASHING.md](FLASHING.md)). Not every Keychron board enters DFU mode the same way; check the board's `readme.md` in the QMK tree.

## Using the tray app with another board

Switchboard opens any HID device with Keychron's VID `0x3434` and the raw HID interface, so a port that speaks [PROTOCOL.md](PROTOCOL.md) should mostly work. Some things are still written for the K10 HE:

- Some messages say "K10 HE".
- The window and `config.ini` assume three HE profiles.
- The 2.4 GHz receiver is recognised by PID `0xD030`. A different receiver would be treated as a cable connection, which matters for the battery reading.
