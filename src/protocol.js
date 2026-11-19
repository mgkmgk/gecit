// Geçit Protokol & Tuş Eşleme Modülü (Windows VK -> macOS CGKeyCode)

const DISCOVERY_PORT = 45889;
const DATA_PORT = 45890;

const OPPOSITE_EDGE = {
  right: 'left',
  left: 'right',
  top: 'bottom',
  bottom: 'top',
};

// Windows Virtual-Key (VK) -> macOS CGKeyCode (ANSI / Q klavye haritası)
const WIN_VK_TO_MAC_KEYCODE = {
  // Harfler
  0x41: 0,   // A
  0x53: 1,   // S
  0x44: 2,   // D
  0x46: 3,   // F
  0x48: 4,   // H
  0x47: 5,   // G
  0x5A: 6,   // Z
  0x58: 7,   // X
  0x43: 8,   // C
  0x56: 9,   // V
  0x42: 11,  // B
  0x51: 12,  // Q
  0x57: 13,  // W
  0x45: 14,  // E
  0x52: 15,  // R
  0x59: 16,  // Y
  0x54: 17,  // T
  0x31: 18,  // 1
  0x32: 19,  // 2
  0x33: 20,  // 3
  0x34: 21,  // 4
  0x36: 22,  // 6
  0x35: 23,  // 5
  0xBB: 24,  // = / +
  0x39: 25,  // 9
  0x37: 26,  // 7
  0xBD: 27,  // - / _
  0x38: 28,  // 8
  0x30: 29,  // 0
  0xDD: 30,  // ] / }
  0x4F: 31,  // O
  0x55: 32,  // U
  0xDB: 33,  // [ / {
  0x49: 34,  // I
  0x50: 35,  // P
  0x0D: 36,  // Enter / Return
  0x4C: 37,  // L
  0x4A: 38,  // J
  0xDE: 39,  // ' / "
  0x4B: 40,  // K
  0xBA: 41,  // ; / :
  0xDC: 42,  // \ / |
  0xBC: 43,  // , / <
  0xBF: 44,  // / / ?
  0x4E: 45,  // N
  0x4D: 46,  // M
  0xBE: 47,  // . / >
  0x09: 48,  // Tab
  0x20: 49,  // Space
  0xC0: 50,  // ` / ~
  0x08: 51,  // Backspace -> Delete
  0x1B: 53,  // Escape

  // Modifiye tuşları (varsayılan, Ctrl<->Cmd değişimi aşağıda uygulanır)
  0x5B: 55,  // Left Win -> Left Command
  0x5C: 54,  // Right Win -> Right Command
  0xA0: 56,  // Left Shift
  0x10: 56,  // Shift
  0x14: 57,  // Caps Lock
  0xA4: 58,  // Left Alt -> Left Option
  0x12: 58,  // Alt
  0xA2: 59,  // Left Ctrl -> Left Control
  0x11: 59,  // Ctrl
  0xA1: 60,  // Right Shift
  0xA5: 61,  // Right Alt -> Right Option
  0xA3: 62,  // Right Ctrl -> Right Control

  // Numpad
  0x6E: 65,  // Numpad .
  0x6A: 67,  // Numpad *
  0x6B: 69,  // Numpad +
  0x6F: 75,  // Numpad /
  0x6D: 78,  // Numpad -
  0x60: 82,  // Numpad 0
  0x61: 83,  // Numpad 1
  0x62: 84,  // Numpad 2
  0x63: 85,  // Numpad 3
  0x64: 86,  // Numpad 4
  0x65: 87,  // Numpad 5
  0x66: 88,  // Numpad 6
  0x67: 89,  // Numpad 7
  0x68: 91,  // Numpad 8
  0x69: 92,  // Numpad 9

  // Fonksiyon tuşları
  0x70: 122, // F1
  0x71: 120, // F2
  0x72: 99,  // F3
  0x73: 118, // F4
  0x74: 96,  // F5
  0x75: 97,  // F6
  0x76: 98,  // F7
  0x77: 100, // F8
  0x78: 101, // F9
  0x79: 109, // F10
  0x7A: 103, // F11
  0x7B: 111, // F12

  // Gezinme tuşları
  0x2E: 117, // Forward Delete
  0x24: 115, // Home
  0x23: 119, // End
  0x21: 116, // Page Up
  0x22: 121, // Page Down
  0x25: 123, // Left Arrow
  0x27: 124, // Right Arrow
  0x28: 125, // Down Arrow
  0x26: 126, // Up Arrow
};

// Fiziksel tuş konumu (PC tarama kodu, set 1) -> macOS CGKeyCode.
// Harf/rakam/noktalama bloğu klavye düzeninden bağımsız olarak KONUMA göre eşlenir:
// Windows VK kodları düzene göre değişir (Türkçe Q'da ö, ç, nokta, virgül farklı VK alır),
// tarama kodu ise tuşun klavyedeki yerini verir. macOS tuş kodları da konum tabanlıdır.
const SCAN_TO_MAC_KEYCODE = {
  // Rakam sırası: 1 2 3 4 5 6 7 8 9 0 - =
  0x02: 18, 0x03: 19, 0x04: 20, 0x05: 21, 0x06: 23, 0x07: 22,
  0x08: 26, 0x09: 28, 0x0A: 25, 0x0B: 29, 0x0C: 27, 0x0D: 24,
  // Üst sıra: Q W E R T Y U I O P [ ]
  0x10: 12, 0x11: 13, 0x12: 14, 0x13: 15, 0x14: 17, 0x15: 16,
  0x16: 32, 0x17: 34, 0x18: 31, 0x19: 35, 0x1A: 33, 0x1B: 30,
  // Orta sıra: A S D F G H J K L ; '
  0x1E: 0, 0x1F: 1, 0x20: 2, 0x21: 3, 0x22: 5, 0x23: 4,
  0x24: 38, 0x25: 40, 0x26: 37, 0x27: 41, 0x28: 39,
  // \ tuşu
  0x2B: 42,
  // Alt sıra: Z X C V B N M , . /
  0x2C: 6, 0x2D: 7, 0x2E: 8, 0x2F: 9, 0x30: 11, 0x31: 45,
  0x32: 46, 0x33: 43, 0x34: 47, 0x35: 44,
  // Boşluk
  0x39: 49,
};

const SCAN_GRAVE = 0x29; // 1'in solundaki tuş
const SCAN_ISO_EXTRA = 0x56; // Sol Shift'in yanındaki ek tuş (ISO klavyeler)
const MAC_KEY_GRAVE = 50;
const MAC_KEY_ISO_SECTION = 10;

/**
 * Windows tuşunu macOS tuş koduna çevirir.
 * @param {number} vk Windows sanal tuş kodu
 * @param {number} scan Tarama kodu (fiziksel konum)
 * @param {boolean} extended Genişletilmiş tuş mu (ok tuşları, sağ Ctrl, numpad / ...)
 * @param {boolean} swapCtrlCmd Ctrl <-> Cmd değişimi
 * @param {string} macKeyboard Mac'in klavye tipi: 'iso' | 'ansi'
 */
function mapWinKeyToMacKeyCode(vk, scan, extended, swapCtrlCmd = true, macKeyboard = 'ansi') {
  if (swapCtrlCmd) {
    // Windows Ctrl <-> macOS Command, Windows Win <-> macOS Control
    if (vk === 0xA2 || vk === 0x11) return 55; // Left Ctrl -> Left Cmd
    if (vk === 0xA3) return 54;                // Right Ctrl -> Right Cmd
    if (vk === 0x5B) return 59;                // Left Win -> Left Control
    if (vk === 0x5C) return 62;                // Right Win -> Right Control
  }

  if (!extended) {
    // ISO Mac klavyelerde bu iki tuşun kodları ANSI'ye göre yer değiştirir
    if (scan === SCAN_GRAVE) return macKeyboard === 'iso' ? MAC_KEY_ISO_SECTION : MAC_KEY_GRAVE;
    if (scan === SCAN_ISO_EXTRA) return macKeyboard === 'iso' ? MAC_KEY_GRAVE : MAC_KEY_ISO_SECTION;
    if (SCAN_TO_MAC_KEYCODE[scan] !== undefined) return SCAN_TO_MAC_KEYCODE[scan];
  }

  // Konum tablosunda olmayanlar (değiştiriciler, F tuşları, gezinme, numpad) düzenden bağımsızdır
  return WIN_VK_TO_MAC_KEYCODE[vk] !== undefined ? WIN_VK_TO_MAC_KEYCODE[vk] : null;
}

module.exports = {
  DISCOVERY_PORT,
  DATA_PORT,
  OPPOSITE_EDGE,
  mapWinKeyToMacKeyCode,
};
