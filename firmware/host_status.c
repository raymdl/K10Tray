/* Host status channel for a PC-side tray tool (custom addition, not from Keychron).
 *
 * Raw HID command 0xAF. Every reply is AF <sub | 0x80> <result> ..., result 0 = ok, 1 = failed.
 * The high bit on <sub> means a reply can never be mistaken for a request.
 *
 *   AF 01          get status
 *   AF 02 <index>  select HE profile <index> (0-based)
 *   AF 03 <mask>   set the Windows-key lock mask (bit n set = GUI keys are ignored while HE
 *                  profile n is active)
 *   AF 06 <layer>  use base layer 0 or 2 whatever the Win/Mac switch says; FF = follow the switch
 *                  again. Moving the switch also ends the override.
 *   AF 07 <slot> <profile mask> <mods> <keycode>
 *                  key block <slot> (0-2): ignore the basic key <keycode> while a profile in the
 *                  mask is active and all of <mods> are held (bit0 Ctrl, bit1 Shift, bit2 Alt,
 *                  bit3 GUI, either side; 0 = always). Keycode 0 clears the slot. The GUI keys
 *                  themselves are refused here; the lock mask is for those.
 *     -> all of the above answer with the status packet:
 *        AF <sub | 0x80> <result> <version> <battery %> <flags> <profile> <profile count>
 *           <transport> <charge> <mV low> <mV high> <lock mask>
 *           <typical actuation> <rapid trigger keys> <shallowest> <deepest> <build>
 *           <raw mV low> <raw mV high> <layer override> <base layer> <3 x key block>
 *        flags bit0: USB power present
 *        charge: 0 = not on USB power, 1 = charging, 2 = charge complete
 *        typical actuation .. deepest: what the keys of the active profile really use, each
 *          key's own setting where it has one and the profile-wide one otherwise: the most
 *          common actuation point, the number of keys on rapid trigger, and the shallowest
 *          and deepest actuation point (distances in 0.1 mm)
 *        raw mV: the battery voltage before the backlight correction that <mV> includes
 *          (0 until the first measurement)
 *        layer override: FF = none      key block: <profile mask> <mods> <keycode>
 *
 *   AF 04 <index>  get the name of HE profile <index>
 *     -> AF 84 <result> <index> <name, 28 bytes, zero padded>
 *        The name is passed on as stored. Keychron Launcher stores 16-bit characters, high
 *        byte first, so 14 characters at most.
 *
 *   AF 05 <fields> <on> <effect> <hue> <saturation> <brightness> <speed>
 *                  set the backlight; <fields> says which values to apply (bit0 on/off,
 *                  bit1 effect, bit2 hue, bit3 saturation, bit4 brightness, bit5 speed; 0 = only
 *                  read). Saved like a change made with the lighting keys. Everything but
 *                  "on" is ignored while the backlight is off. Fails, changing nothing, while
 *                  an indicator (profile change, pairing, battery level) has the backlight in
 *                  a temporary state. That usually clears in a few seconds, but can last (e.g.
 *                  after the low-battery blink), so the host should retry a few times at most.
 *     -> AF 85 <result> <on> <effect> <hue> <saturation> <brightness> <speed>
 *           <highest effect> <highest brightness>
 *
 * The lock mask, the layer override and the key blocks are kept in RAM only; the host sends them
 * again when the status shows they differ.
 *
 * Over 2.4 GHz the status packet (AF 81) is also sent unprompted shortly after the link comes
 * up, when the profile or charge state changes, when the battery percentage has moved by two
 * points or more, and every few minutes, so
 * the host needs no polling.
 */

#include QMK_KEYBOARD_H
#include "keychron_common.h"
#include "keychron_raw_hid.h"
#include "raw_hid.h"
#include "usb_descriptor.h"
#include "profile.h"
#include "eeprom.h"
#include "nvm_eeprom_eeconfig_internal.h"
#ifdef LK_WIRELESS_ENABLE
#    include "wireless.h"
#    include "transport.h"
#    include "battery.h"
#    include "lpm.h"
#endif

#define KC_HOST_STATUS 0xAF
#define HOST_STATUS_VERSION 4 // packet layout
#define HOST_STATUS_BUILD 7   // this custom firmware's build number

enum {
    HS_GET_STATUS       = 0x01,
    HS_SELECT_PROFILE   = 0x02,
    HS_SET_WIN_LOCK     = 0x03,
    HS_GET_PROFILE_NAME = 0x04,
    HS_LIGHTING         = 0x05,
    HS_SET_LAYER        = 0x06,
    HS_SET_KEY_BLOCK    = 0x07,
    HS_REPLY_FLAG       = 0x80,
};

enum {
    HS_CHARGE_NONE = 0,
    HS_CHARGE_CHARGING,
    HS_CHARGE_COMPLETE,
};

enum {
    HS_LIGHT_ON         = 0x01,
    HS_LIGHT_EFFECT     = 0x02,
    HS_LIGHT_HUE        = 0x04,
    HS_LIGHT_SATURATION = 0x08,
    HS_LIGHT_BRIGHTNESS = 0x10,
    HS_LIGHT_SPEED      = 0x20,
};

#define HS_LINK_SETTLE_MS 2000 // wait after the link comes up before the first push
#define HS_EVENT_GAP_MS 1000   // minimum gap between pushes for profile / charge changes
#define HS_BATTERY_GAP_MS 60000 // minimum gap before a push for a battery percentage change
#define HS_HEARTBEAT_MS 300000 // repeat the status this often while awake and connected

#define HS_NAME_BYTES 28 // the longest name the profile code accepts; fills the packet exactly
#define HS_LAYER_FOLLOW 0xFF
#define HS_BLOCK_SLOTS 3

typedef struct {
    uint8_t profiles;
    uint8_t mods;
    uint8_t keycode;
} hs_key_block_t;

static uint8_t        win_lock_mask    = 0;
static bool           gui_swallowed[2] = {false, false};
static uint8_t        layer_override   = HS_LAYER_FOLLOW;
static hs_key_block_t key_block[HS_BLOCK_SLOTS];
static bool           block_swallowed[HS_BLOCK_SLOTS];
static keypos_t       block_key[HS_BLOCK_SLOTS]; // the physical key whose press was swallowed
static int8_t         switch_pos       = -1;     // Win/Mac switch as last reported, -1 = not yet
static int8_t         override_pos     = -1;     // the same, at the moment the layer override was set

// Push bookkeeping (2.4 GHz only)
static bool     hs_sent      = false;
static uint32_t hs_last_time = 0;
static uint8_t  hs_last_prof = 0;
static uint8_t  hs_last_chg  = 0;
static uint8_t  hs_last_pct  = 0;

_Static_assert(4 + HS_NAME_BYTES <= RAW_EPSIZE && HS_NAME_BYTES <= PROFILE_NAME_LEN, "profile name does not fit the reply");
_Static_assert(22 + 3 * HS_BLOCK_SLOTS <= RAW_EPSIZE, "key blocks do not fit the status packet");
_Static_assert(MATRIX_ROWS * MATRIX_COLS <= 255, "key counts do not fit a byte");

static uint8_t host_status_charge(void) {
#if defined(LK_WIRELESS_ENABLE) && defined(BAT_CHARGING_PIN)
    if (!usb_power_connected()) return HS_CHARGE_NONE;
    return gpio_read_pin(BAT_CHARGING_PIN) == BAT_CHARGING_LEVEL ? HS_CHARGE_CHARGING : HS_CHARGE_COMPLETE;
#else
    return HS_CHARGE_NONE;
#endif
}

static uint8_t host_status_battery(void) {
#ifdef LK_WIRELESS_ENABLE
    return battery_get_percentage();
#else
    return 0xFF;
#endif
}

/* Summarises the travel settings of the active profile's keys into four bytes, resolving each
 * key the way update_key_config() in analog_matrix.c does. */
static void host_status_travel(uint8_t *out) {
    extern const matrix_row_t analog_matrix_mask[];
    analog_matrix_profile_t *prof = profile_get_current();
    uint8_t                  count[64]; // act_pt is a 6-bit field
    uint8_t                  rapid = 0, lo = 0xFF, hi = 0, typical = 0;

    memset(count, 0, sizeof(count));
    for (uint8_t r = 0; r < MATRIX_ROWS; r++) {
        for (uint8_t c = 0; c < MATRIX_COLS; c++) {
            if ((analog_matrix_mask[r] & ((matrix_row_t)1 << c)) == 0) continue;

            analog_key_config_t *key  = &prof->key_config[r][c];
            if (key->adv_mode != 0) continue; // dynamic keystroke, gamepad and toggle keys do not go by these
            uint8_t              mode = key->mode == AKM_GLOBAL ? prof->global.mode : key->mode;
            uint8_t              act  = key->act_pt == 0 ? prof->global.act_pt : key->act_pt;

            if (mode == AKM_RAPID) rapid++;
            count[act]++; // at most MATRIX_ROWS * MATRIX_COLS keys, which fits a byte
            if (act < lo) lo = act;
            if (act > hi) hi = act;
        }
    }
    for (uint8_t i = 1; i < sizeof(count); i++) {
        if (count[i] > count[typical]) typical = i;
    }
    out[0] = typical;
    out[1] = rapid;
    out[2] = lo == 0xFF ? 0 : lo;
    out[3] = hi;
}

static void host_status_fill(uint8_t *data, uint8_t sub, bool ok) {
    memset(data, 0, RAW_EPSIZE);
    data[0] = KC_HOST_STATUS;
    data[1] = sub | HS_REPLY_FLAG;
    data[2] = ok ? 0 : 1;
    data[3] = HOST_STATUS_VERSION;
    data[4] = host_status_battery();
#ifdef LK_WIRELESS_ENABLE
    uint16_t mv  = battery_get_voltage();
    uint16_t raw = battery_get_raw_voltage();
    data[5]      = usb_power_connected() ? 0x01 : 0x00;
    data[10]     = mv & 0xFF;
    data[11]     = mv >> 8;
    data[18]     = raw & 0xFF;
    data[19]     = raw >> 8;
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

    host_status_travel(&data[13]);
    data[17] = HOST_STATUS_BUILD;

    data[20] = layer_override;
    data[21] = get_highest_layer(default_layer_state);
    for (uint8_t i = 0; i < HS_BLOCK_SLOTS; i++) {
        data[22 + i * 3] = key_block[i].profiles;
        data[23 + i * 3] = key_block[i].mods;
        data[24 + i * 3] = key_block[i].keycode;
    }
}

static void host_status_name(uint8_t *data) {
    uint8_t index = data[2];
    bool    ok    = index < PROFILE_COUNT;

    memset(data, 0, RAW_EPSIZE);
    data[0] = KC_HOST_STATUS;
    data[1] = HS_GET_PROFILE_NAME | HS_REPLY_FLAG;
    data[2] = ok ? 0 : 1;
    data[3] = index;
    if (ok) memcpy(&data[4], profile_get(index)->name, HS_NAME_BYTES);
}

static void host_status_lighting(uint8_t *data) {
    bool ok = false;
#ifdef RGB_MATRIX_ENABLE
    uint8_t fields = data[2], on = data[3], effect = data[4], hue = data[5], sat = data[6], val = data[7], speed = data[8];

    // Indicators switch the backlight on for a moment without saving that, and put the saved
    // state back when they finish. Changing anything meanwhile would save their temporary state.
    rgb_config_t saved;
    eeprom_read_block(&saved, EECONFIG_RGB_MATRIX, sizeof(saved));
    ok = fields == 0 || (saved.enable != 0) == (rgb_matrix_is_enabled() != 0);

    if (ok && (fields & HS_LIGHT_ON) && on && !rgb_matrix_is_enabled()) rgb_matrix_enable();
    if (ok && rgb_matrix_is_enabled()) {
        // Each of these saves what it sets, so nothing is written for a value that is already there
        if ((fields & HS_LIGHT_EFFECT) && effect != rgb_matrix_get_mode()) rgb_matrix_mode(effect);

        hsv_t now = rgb_matrix_get_hsv(), want = now;
        if (fields & HS_LIGHT_HUE) want.h = hue;
        if (fields & HS_LIGHT_SATURATION) want.s = sat;
        if (fields & HS_LIGHT_BRIGHTNESS) {
            want.v = val > RGB_MATRIX_MAXIMUM_BRIGHTNESS ? RGB_MATRIX_MAXIMUM_BRIGHTNESS : val;
#    ifdef RGB_MATRIX_BRIGHTNESS_TURN_OFF_VAL
            // The brightness keys treat anything at or below this as "off"; stay just above it
            if (want.v <= RGB_MATRIX_BRIGHTNESS_TURN_OFF_VAL) want.v = RGB_MATRIX_BRIGHTNESS_TURN_OFF_VAL + 1;
#    endif
        }
        if (want.h != now.h || want.s != now.s || want.v != now.v) rgb_matrix_sethsv(want.h, want.s, want.v);

        if ((fields & HS_LIGHT_SPEED) && speed != rgb_matrix_get_speed()) rgb_matrix_set_speed(speed);
    }
    if (ok && (fields & HS_LIGHT_ON) && !on && rgb_matrix_is_enabled()) rgb_matrix_disable();
#endif

    memset(data, 0, RAW_EPSIZE);
    data[0] = KC_HOST_STATUS;
    data[1] = HS_LIGHTING | HS_REPLY_FLAG;
    data[2] = ok ? 0 : 1;
#ifdef RGB_MATRIX_ENABLE
    hsv_t hsv = rgb_matrix_get_hsv();
    data[3]   = rgb_matrix_is_enabled();
    data[4]   = rgb_matrix_get_mode();
    data[5]   = hsv.h;
    data[6]   = hsv.s;
    data[7]   = hsv.v;
    data[8]   = rgb_matrix_get_speed();
    data[9]   = RGB_MATRIX_EFFECT_MAX - 1;
    data[10]  = RGB_MATRIX_MAXIMUM_BRIGHTNESS;
#endif
}

/* Base layers as k10_he.c sets them from the Win/Mac switch: 0 = Mac, 2 = Windows. */
static bool host_status_set_layer(uint8_t layer) {
#ifdef DIP_SWITCH_ENABLE
    if (layer == HS_LAYER_FOLLOW) {
        layer_override = HS_LAYER_FOLLOW;
        dip_switch_read(true); // reports the switch position again, which sets its layer
        return true;
    }
    if (layer == 0 || layer == 2) {
        layer_override = layer;
        override_pos   = switch_pos;
        default_layer_set(1UL << layer);
        return true;
    }
#endif
    return false;
}

/* Called by k10_he.c whenever it has set the base layer from the Win/Mac switch. The firmware
 * reads the switch again on every wake-up, and the first of those readings is not reliable, so
 * this only notes the position and puts the override back; host_status_task ends the override
 * once the position has settled on something other than what it was when the override was set. */
void host_status_os_switch(bool active) {
    switch_pos = active;
    if (layer_override != HS_LAYER_FOLLOW) default_layer_set(1UL << layer_override);
}

static bool host_status_set_key_block(uint8_t slot, uint8_t profiles, uint8_t mods, uint8_t keycode) {
    if (slot >= HS_BLOCK_SLOTS || keycode == KC_LGUI || keycode == KC_RGUI) return false;

    key_block[slot].profiles = profiles & ((1U << PROFILE_COUNT) - 1);
    key_block[slot].mods     = mods & 0x0F;
    key_block[slot].keycode  = keycode;
    // A key held across the change gets its release passed on; nothing is left to swallow
    block_swallowed[slot] = false;
    return true;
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
        case HS_GET_PROFILE_NAME:
            host_status_name(data);
            return true;
        case HS_LIGHTING:
            host_status_lighting(data);
            return true;
        case HS_SET_LAYER:
            ok = host_status_set_layer(data[2]);
            break;
        case HS_SET_KEY_BLOCK:
            ok = host_status_set_key_block(data[2], data[3], data[4], data[5]);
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
        hs_last_pct  = data[4];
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

/* Ignore the GUI (Windows) keys while the active profile is locked, and the keys named by the
 * key blocks while their conditions hold. */
bool process_record_keychron_kb(uint16_t keycode, keyrecord_t *record) {
    if (keycode == KC_LGUI || keycode == KC_RGUI) {
        return !win_lock_swallow(&gui_swallowed[keycode == KC_LGUI ? 0 : 1], record->event.pressed);
    }

    keypos_t key = record->event.key;

    if (!record->event.pressed) {
        // A release is swallowed only for the physical key whose press was
        for (uint8_t i = 0; i < HS_BLOCK_SLOTS; i++) {
            if (block_swallowed[i] && block_key[i].row == key.row && block_key[i].col == key.col) {
                block_swallowed[i] = false;
                return false;
            }
        }
        return true;
    }

    uint8_t mods = get_mods();
    mods         = (mods | (mods >> 4)) & 0x0F; // left and right count the same
    for (uint8_t i = 0; i < HS_BLOCK_SLOTS; i++) {
        if (key_block[i].keycode == 0 || key_block[i].keycode != keycode) continue;
        if ((key_block[i].profiles & (1U << profile_get_current_index())) && (mods & key_block[i].mods) == key_block[i].mods) {
            block_swallowed[i] = true;
            block_key[i]       = key;
            return false;
        }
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
#ifdef DIP_SWITCH_ENABLE
    if (layer_override != HS_LAYER_FOLLOW && switch_pos != override_pos) {
        // The Win/Mac switch was moved: it wins
        layer_override = HS_LAYER_FOLLOW;
        dip_switch_read(true);
    }
#endif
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
    uint8_t  pct     = host_status_battery();
    uint32_t elapsed = timer_elapsed32(hs_last_time);
    bool     due;

    if (!hs_sent) {
        due = elapsed >= HS_LINK_SETTLE_MS;
    } else if (prof != hs_last_prof || chg != hs_last_chg) {
        due = elapsed >= HS_EVENT_GAP_MS;
    } else if (pct > hs_last_pct + 1 || pct + 1 < hs_last_pct) {
        due = elapsed >= HS_BATTERY_GAP_MS;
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
    hs_last_pct  = pct;
#endif
}
