// Windows tuşu -> macOS CGKeyCode eşlemesi (src/protocol.js ile aynı tablolar).
using System.Collections.Generic;

namespace Gecit
{
    internal static class KeyMap
    {
        // Fiziksel tuş konumu (PC tarama kodu, set 1) -> macOS tuş kodu.
        // Harf/rakam/noktalama bloğu klavye düzeninden bağımsız olarak KONUMA göre eşlenir.
        private static readonly Dictionary<uint, int> ScanToMac = new Dictionary<uint, int>
        {
            // Rakam sırası: 1 2 3 4 5 6 7 8 9 0 - =
            { 0x02, 18 }, { 0x03, 19 }, { 0x04, 20 }, { 0x05, 21 }, { 0x06, 23 }, { 0x07, 22 },
            { 0x08, 26 }, { 0x09, 28 }, { 0x0A, 25 }, { 0x0B, 29 }, { 0x0C, 27 }, { 0x0D, 24 },
            // Üst sıra: Q W E R T Y U I O P [ ]
            { 0x10, 12 }, { 0x11, 13 }, { 0x12, 14 }, { 0x13, 15 }, { 0x14, 17 }, { 0x15, 16 },
            { 0x16, 32 }, { 0x17, 34 }, { 0x18, 31 }, { 0x19, 35 }, { 0x1A, 33 }, { 0x1B, 30 },
            // Orta sıra: A S D F G H J K L ; '
            { 0x1E, 0 }, { 0x1F, 1 }, { 0x20, 2 }, { 0x21, 3 }, { 0x22, 5 }, { 0x23, 4 },
            { 0x24, 38 }, { 0x25, 40 }, { 0x26, 37 }, { 0x27, 41 }, { 0x28, 39 },
            // \ tuşu
            { 0x2B, 42 },
            // Alt sıra: Z X C V B N M , . /
            { 0x2C, 6 }, { 0x2D, 7 }, { 0x2E, 8 }, { 0x2F, 9 }, { 0x30, 11 }, { 0x31, 45 },
            { 0x32, 46 }, { 0x33, 43 }, { 0x34, 47 }, { 0x35, 44 },
            // Boşluk
            { 0x39, 49 },
        };

        // Düzenden bağımsız tuşlar: değiştiriciler, F tuşları, gezinme, numpad
        private static readonly Dictionary<int, int> VkToMac = new Dictionary<int, int>
        {
            { 0x0D, 36 }, { 0x09, 48 }, { 0x20, 49 }, { 0x08, 51 }, { 0x1B, 53 },
            { 0x5B, 55 }, { 0x5C, 54 }, { 0xA0, 56 }, { 0x10, 56 }, { 0x14, 57 },
            { 0xA4, 58 }, { 0x12, 58 }, { 0xA2, 59 }, { 0x11, 59 }, { 0xA1, 60 }, { 0xA5, 61 }, { 0xA3, 62 },
            // Numpad
            { 0x6E, 65 }, { 0x6A, 67 }, { 0x6B, 69 }, { 0x6F, 75 }, { 0x6D, 78 },
            { 0x60, 82 }, { 0x61, 83 }, { 0x62, 84 }, { 0x63, 85 }, { 0x64, 86 },
            { 0x65, 87 }, { 0x66, 88 }, { 0x67, 89 }, { 0x68, 91 }, { 0x69, 92 },
            // Fonksiyon tuşları
            { 0x70, 122 }, { 0x71, 120 }, { 0x72, 99 }, { 0x73, 118 }, { 0x74, 96 }, { 0x75, 97 },
            { 0x76, 98 }, { 0x77, 100 }, { 0x78, 101 }, { 0x79, 109 }, { 0x7A, 103 }, { 0x7B, 111 },
            // Gezinme
            { 0x2E, 117 }, { 0x24, 115 }, { 0x23, 119 }, { 0x21, 116 }, { 0x22, 121 },
            { 0x25, 123 }, { 0x27, 124 }, { 0x28, 125 }, { 0x26, 126 },
        };

        private const uint ScanGrave = 0x29;    // 1'in solundaki tuş
        private const uint ScanIsoExtra = 0x56; // Sol Shift'in yanındaki ek tuş (ISO klavyeler)
        private const int MacGrave = 50;
        private const int MacIsoSection = 10;

        /// <summary>Eşleme yoksa -1 döner.</summary>
        public static int ToMac(int vk, uint scan, bool extended, bool swapCtrlCmd, bool macIsIso)
        {
            if (swapCtrlCmd)
            {
                // Windows Ctrl <-> macOS Command, Windows Win <-> macOS Control
                if (vk == 0xA2 || vk == 0x11) return 55;
                if (vk == 0xA3) return 54;
                if (vk == 0x5B) return 59;
                if (vk == 0x5C) return 62;
            }

            int code;
            if (!extended)
            {
                // ISO Mac klavyelerde bu iki tuşun kodları ANSI'ye göre yer değiştirir
                if (scan == ScanGrave) return macIsIso ? MacIsoSection : MacGrave;
                if (scan == ScanIsoExtra) return macIsIso ? MacGrave : MacIsoSection;
                if (ScanToMac.TryGetValue(scan, out code)) return code;
            }
            return VkToMac.TryGetValue(vk, out code) ? code : -1;
        }
    }
}
