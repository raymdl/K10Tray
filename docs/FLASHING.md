# Flashing

**At your own risk.** Read the whole page before you start.

## 1. Before you start

- **Export your Keychron Launcher settings** (keymap, HE profiles, lighting). Flashing resets them.
- **Check your PID** (see the main [README](../README.md#supported-hardware)). Flash the prebuilt binary only if it's `0x0EA3`; otherwise build your own from [../firmware/README.md](../firmware/README.md).
- **Install [QMK MSYS](https://msys.qmk.fm/)**, which includes `dfu-util` and the DFU driver, or install `dfu-util` some other way. On Windows the bootloader needs the WinUSB driver; QMK MSYS / QMK Toolbox install it for you.

## 2. Put the keyboard in bootloader (DFU) mode

1. Unplug the cable.
2. Hold **Esc** and plug the cable in, then release Esc.
3. Device Manager should now show **STM32 BOOTLOADER**. In a QMK MSYS shell, `dfu-util -l` should list a device `0483:df11`.

The keyboard won't type in this mode. Unplug and replug it to leave DFU mode without flashing.

## 3. Back up the stock firmware

Do this once, before your first flash, and keep the file somewhere safe. It's the only way back to your exact stock firmware, and this repo doesn't include it.

```sh
dfu-util -a 0 -d 0483:df11 -s 0x08000000:262144 -U k10he_stock_backup.bin
```

This reads the chip's full 256 KB flash. The file should be exactly 262144 bytes.

## 4. Flash the custom firmware

Check the download first:

```sh
sha256sum -c SHA256SUMS
```

Then flash it, with the keyboard in DFU mode again:

```sh
dfu-util -a 0 -d 0483:df11 -s 0x08000000:leave -D k10he_0ea3_custom_v7.bin
```

The keyboard restarts when it's done. Re-import your Launcher settings.

## Going back to stock

Put the keyboard in DFU mode and flash your backup:

```sh
dfu-util -a 0 -d 0483:df11 -s 0x08000000:leave -D k10he_stock_backup.bin
```

Accepting a firmware update in Keychron Launcher also gets you back to stock firmware.

## Notes

- The 2.4 GHz receiver doesn't need flashing. If the keyboard stops working over 2.4 GHz and Device Manager shows the receiver as a *Bootloader device* (PID `0xD000`) instead of *Keychron Link* (`0xD030`), the receiver is in its own update mode, which Keychron Launcher can put it in; unplug it and plug it back in.
- If the tray icon says **stock firmware**, the keyboard answered over USB but not to this firmware's command. Check that the flash finished and that Launcher hasn't updated the firmware since.
- This firmware can't make *any* key wake the keyboard from sleep. The key sensors are unpowered while it sleeps, so that's a hardware limit.
