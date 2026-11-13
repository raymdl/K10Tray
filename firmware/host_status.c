/* Host status channel for a PC-side tray tool (custom addition, not from Keychron).
 *
 * Raw HID command 0xAF:
 *   request  AF 01          -> get status
 *   request  AF 02 <index>  -> select HE profile <index> (0-based), then report status
 *   request  AF 03 <mask>   -> set the Windows-key lock mask, then report status
 *                              (bit n set = GUI keys are ignored while HE profile n is active;
 *                               kept in RAM only, the host sends it again when it differs)
 *   reply    AF <sub | 0x80> <result> <version> <battery %> <flags> <profile> <profile count>
 *               <transport> <charge> <mV low> <mV high> <lock mask>
 *            result: 0 = ok, 1 = failed    flags bit0: USB power present
 *            charge: 0 = not on USB power, 1 = charging, 2 = charge complete
 *            The high bit on <sub> means a reply can never be mistaken for a request.
 *
 * Over 2.4 GHz the same status packet (AF 81) is also sent unprompted shortly after
 * the link comes up, when the profile or charge state changes, and every few minutes
 * (which is how battery changes reach the host), so the host needs no polling.
 */

#include QMK_KEYBOARD_H
#include "keychron_common.h"
#include "keychron_raw_hid.h"
#include "raw_hid.h"
#include "usb_descriptor.h"
#include "profile.h"
#ifdef LK_WIRELESS_ENABLE
#    include "wireless.h"
#    include "transport.h"
#    include "battery.h"
#    include "lpm.h"
#endif

#define KC_HOST_STATUS 0xAF
#define HOST_STATUS_VERSION 2

enum {
    HS_GET_STATUS     = 0x01,
    HS_SELECT_PROFILE = 0x02,
    HS_SET_WIN_LOCK   = 0x03,
    HS_REPLY_FLAG     = 0x80,
};

enum {
    HS_CHARGE_NONE = 0,
    HS_CHARGE_CHARGING,
    HS_CHARGE_COMPLETE,
};

#define HS_LINK_SETTLE_MS 2000 // wait after the link comes up before the first push
#define HS_EVENT_GAP_MS 1000   // minimum gap between pushes for profile / charge changes
#define HS_HEARTBEAT_MS 300000 // repeat the status this often while awake and connected

static uint8_t win_lock_mask    = 0;
static bool    gui_swallowed[2] = {false, false};

// Push bookkeeping (2.4 GHz only)
static bool     hs_sent      = false;
static uint32_t hs_last_time = 0;
static uint8_t  hs_last_prof = 0;
static uint8_t  hs_last_chg  = 0;

static uint8_t host_status_charge(void) {
#if defined(LK_WIRELESS_ENABLE) && defined(BAT_CHARGING_PIN)
    if (!usb_power_connected()) return HS_CHARGE_NONE;
    return gpio_read_pin(BAT_CHARGING_PIN) == BAT_CHARGING_LEVEL ? HS_CHARGE_CHARGING : HS_CHARGE_COMPLETE;
#else
    return HS_CHARGE_NONE;
#endif
}

static void host_status_fill(uint8_t *data, uint8_t sub, bool ok) {
    memset(data, 0, RAW_EPSIZE);
    data[0] = KC_HOST_STATUS;
    data[1] = sub | HS_REPLY_FLAG;
    data[2] = ok ? 0 : 1;
    data[3] = HOST_STATUS_VERSION;
#ifdef LK_WIRELESS_ENABLE
    uint16_t mv = battery_get_voltage();
    data[4]     = battery_get_percentage();
    data[5]     = usb_power_connected() ? 0x01 : 0x00;
    data[10]    = mv & 0xFF;
    data[11]    = mv >> 8;
#else
    data[4] = 0xFF;
#endif
    data[6] = profile_get_current_index();
    data[7] = PROFILE_COUNT;
#ifdef LK_WIRELESS_ENABLE
    data[8] = get_transport();
#else
    data[8] = 0x01;
#endif
    data[9]  = host_status_charge();
    data[12] = win_lock_mask;
}

bool kc_raw_hid_rx_kb(uint8_t src, uint8_t *data, uint8_t length) {
    if (data[0] != KC_HOST_STATUS || length < RAW_EPSIZE) return false;

    uint8_t sub = data[1];
    bool    ok  = true;

    switch (sub) {
        case HS_GET_STATUS:
            break;
        case HS_SELECT_PROFILE:
            ok = profile_select(data[2], true);
            break;
        case HS_SET_WIN_LOCK:
            win_lock_mask = data[2] & ((1U << PROFILE_COUNT) - 1);
            break;
        default:
            ok = false;
            break;
    }

    host_status_fill(data, sub, ok);

    if (src != RAW_HID_SRC_USB) {
        // The reply carries the current state, so a push right behind it would be redundant.
        hs_sent      = true;
        hs_last_time = timer_read32();
        hs_last_prof = data[6];
        hs_last_chg  = data[9];
    }
    return true;
}

static bool win_lock_active(void) {
    return win_lock_mask & (1U << profile_get_current_index());
}

/* Returns true when this press/release should be dropped. A press that was swallowed has
 * its release swallowed too; a press that went through is always released. */
static bool win_lock_swallow(bool *swallowed, bool pressed) {
    if (pressed) {
        *swallowed = win_lock_active();
        return *swallowed;
    }
    if (*swallowed) {
        *swallowed = false;
        return true;
    }
    return false;
}

/* Ignore the GUI (Windows) keys while the active profile is locked. */
bool process_record_keychron_kb(uint16_t keycode, keyrecord_t *record) {
    if (keycode == KC_LGUI || keycode == KC_RGUI) {
        return !win_lock_swallow(&gui_swallowed[keycode == KC_LGUI ? 0 : 1], record->event.pressed);
    }
    return true;
}

/* The same for the dedicated keys that send a Windows-key combination. */
bool keychron_combo_blocked_kb(uint16_t keycode, bool pressed) {
    static bool combo_swallowed[3] = {false, false, false};
    switch (keycode) {
        case KC_TASK: // Win+Tab
            return win_lock_swallow(&combo_swallowed[0], pressed);
        case KC_FILE: // Win+E
            return win_lock_swallow(&combo_swallowed[1], pressed);
#ifdef KC_CTANA
        case KC_CTANA: // Win+C
            return win_lock_swallow(&combo_swallowed[2], pressed);
#endif
        default:
            return false;
    }
}

void host_status_task(void) {
#ifdef LK_WIRELESS_ENABLE
    static bool linked = false;

    if (get_transport() != TRANSPORT_P2P4 || wireless_get_state() != WT_CONNECTED) {
        linked = false;
        return;
    }

    if (!linked) {
        linked       = true;
        hs_sent      = false;
        hs_last_time = timer_read32();
        return;
    }

    uint8_t  prof    = profile_get_current_index();
    uint8_t  chg     = host_status_charge();
    uint32_t elapsed = timer_elapsed32(hs_last_time);
    bool     due;

    if (!hs_sent) {
        due = elapsed >= HS_LINK_SETTLE_MS;
    } else if (prof != hs_last_prof || chg != hs_last_chg) {
        due = elapsed >= HS_EVENT_GAP_MS;
    } else {
        due = elapsed >= HS_HEARTBEAT_MS;
    }
    if (!due) return;

    uint8_t buf[RAW_EPSIZE];
    host_status_fill(buf, HS_GET_STATUS, true);
    kc_raw_hid_send(RAW_HID_SRC_WIRELESS, buf, RAW_EPSIZE);

    hs_sent      = true;
    hs_last_time = timer_read32();
    hs_last_prof = prof;
    hs_last_chg  = chg;
#endif
}
