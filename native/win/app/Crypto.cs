// Geçit şifreleme çekirdeği (protokol v2) — bkz. docs/PROTOKOL.md
// Yalnızca .NET Framework ve Windows CNG (bcrypt.dll) kullanılır; harici paket yoktur.
using System;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Gecit
{
    internal static class Crypto
    {
        private static readonly RandomNumberGenerator Rng = RandomNumberGenerator.Create();

        public static byte[] RandomBytes(int count)
        {
            var buf = new byte[count];
            lock (Rng) Rng.GetBytes(buf);
            return buf;
        }

        /// <summary>6 haneli, eşit dağılımlı rastgele PIN.</summary>
        public static string GeneratePin()
        {
            const uint limit = uint.MaxValue - (uint.MaxValue % 1000000u);
            uint value;
            do { value = BitConverter.ToUInt32(RandomBytes(4), 0); } while (value >= limit);
            return (value % 1000000u).ToString("D6", CultureInfo.InvariantCulture);
        }

        public static byte[] Concat(params byte[][] parts)
        {
            int total = 0;
            foreach (var p in parts) total += p.Length;
            var result = new byte[total];
            int offset = 0;
            foreach (var p in parts)
            {
                Buffer.BlockCopy(p, 0, result, offset, p.Length);
                offset += p.Length;
            }
            return result;
        }

        public static byte[] Sha256(byte[] data)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(data);
        }

        public static byte[] HmacSha256(byte[] key, params byte[][] parts)
        {
            using (var hmac = new HMACSHA256(key)) return hmac.ComputeHash(Concat(parts));
        }

        /// <summary>Sabit zamanlı karşılaştırma.</summary>
        public static bool FixedEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length || a.Length == 0) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        // ------------------------------------------------------------------ HKDF (RFC 5869)
        public static byte[] Hkdf(bool sha512, byte[] ikm, byte[] salt, byte[] info, int length)
        {
            int hashLen = sha512 ? 64 : 32;
            if (salt == null || salt.Length == 0) salt = new byte[hashLen];
            byte[] prk;
            using (HMAC extract = sha512 ? (HMAC)new HMACSHA512(salt) : new HMACSHA256(salt))
                prk = extract.ComputeHash(ikm);

            var okm = new byte[length];
            var previous = new byte[0];
            int written = 0;
            using (HMAC expand = sha512 ? (HMAC)new HMACSHA512(prk) : new HMACSHA256(prk))
            {
                for (byte counter = 1; written < length; counter++)
                {
                    previous = expand.ComputeHash(Concat(previous, info, new[] { counter }));
                    int take = Math.Min(previous.Length, length - written);
                    Buffer.BlockCopy(previous, 0, okm, written, take);
                    written += take;
                }
            }
            return okm;
        }

        // ------------------------------------------------------------------ Büyük sayı yardımcıları
        private static BigInteger FromBigEndian(byte[] bytes)
        {
            var le = new byte[bytes.Length + 1]; // sondaki 0 baytı: pozitif sayı
            for (int i = 0; i < bytes.Length; i++) le[bytes.Length - 1 - i] = bytes[i];
            return new BigInteger(le);
        }

        private static byte[] ToBigEndian(BigInteger value, int length)
        {
            byte[] le = value.ToByteArray();
            var be = new byte[length];
            for (int i = 0; i < length && i < le.Length; i++) be[length - 1 - i] = le[i];
            return be;
        }

        private static BigInteger FromLittleEndian(byte[] bytes)
        {
            var le = new byte[bytes.Length + 1];
            Buffer.BlockCopy(bytes, 0, le, 0, bytes.Length);
            return new BigInteger(le);
        }

        private static byte[] ToLittleEndian(BigInteger value, int length)
        {
            byte[] le = value.ToByteArray();
            var result = new byte[length];
            Buffer.BlockCopy(le, 0, result, 0, Math.Min(length, le.Length));
            return result;
        }

        private static BigInteger Mod(BigInteger value, BigInteger modulus)
        {
            BigInteger r = value % modulus;
            return r.Sign < 0 ? r + modulus : r;
        }

        // ------------------------------------------------------------------ SPEKE (RFC 3526 Grup 14)
        private const string Modp14Hex =
            "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD1" +
            "29024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
            "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245" +
            "E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
            "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3D" +
            "C2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F" +
            "83655D23DCA3AD961C62F356208552BB9ED529077096966D" +
            "670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B" +
            "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9" +
            "DE2BCBF6955817183995497CEA956AE515D2261898FA0510" +
            "15728E5A8AACAA68FFFFFFFFFFFFFFFF";

        private static readonly BigInteger Modp14 =
            BigInteger.Parse("00" + Modp14Hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        public sealed class SpekeKeyPair
        {
            public BigInteger Private;
            public string PublicB64;
        }

        private static BigInteger SpekeGenerator(string pin)
        {
            byte[] h = Hkdf(true, Encoding.UTF8.GetBytes(pin), null, Encoding.ASCII.GetBytes("gecit-speke-v2"), 256);
            BigInteger g = FromBigEndian(h) % Modp14;
            g = (g * g) % Modp14;
            return g <= BigInteger.One ? new BigInteger(4) : g;
        }

        public static SpekeKeyPair SpekeGenerate(string pin)
        {
            byte[] raw = RandomBytes(32);
            raw[0] |= 0x80; // en üst bit 1
            BigInteger priv = FromBigEndian(raw);
            BigInteger pub = BigInteger.ModPow(SpekeGenerator(pin), priv, Modp14);
            return new SpekeKeyPair { Private = priv, PublicB64 = Convert.ToBase64String(ToBigEndian(pub, 256)) };
        }

        /// <summary>Ortak sır (256 bayt, big-endian). Geçersiz karşı değer için istisna atar.</summary>
        public static byte[] SpekeSecret(BigInteger priv, string peerPublicB64)
        {
            byte[] raw = Convert.FromBase64String(peerPublicB64 ?? "");
            if (raw.Length == 0 || raw.Length > 256) throw new CryptographicException("Geçersiz eşleşme değeri");
            BigInteger peer = FromBigEndian(raw);
            // Küçük alt grup değerlerini reddet
            if (peer <= BigInteger.One || peer >= Modp14 - BigInteger.One)
                throw new CryptographicException("Geçersiz eşleşme değeri");
            return ToBigEndian(BigInteger.ModPow(peer, priv, Modp14), 256);
        }

        // ------------------------------------------------------------------ X25519 (RFC 7748)
        private static readonly BigInteger P25519 = BigInteger.Pow(2, 255) - 19;
        private static readonly BigInteger A24 = new BigInteger(121665);
        private static readonly byte[] SpkiPrefix =
            { 0x30, 0x2a, 0x30, 0x05, 0x06, 0x03, 0x2b, 0x65, 0x6e, 0x03, 0x21, 0x00 };

        public static byte[] X25519(byte[] scalar, byte[] u)
        {
            if (scalar.Length != 32 || u.Length != 32) throw new CryptographicException("Geçersiz X25519 girdisi");
            var k = (byte[])scalar.Clone();
            k[0] &= 248;
            k[31] &= 127;
            k[31] |= 64;
            var uBytes = (byte[])u.Clone();
            uBytes[31] &= 127;

            BigInteger scalarInt = FromLittleEndian(k);
            BigInteger x1 = FromLittleEndian(uBytes);
            BigInteger x2 = BigInteger.One, z2 = BigInteger.Zero, x3 = x1, z3 = BigInteger.One;
            bool swap = false;

            for (int t = 254; t >= 0; t--)
            {
                bool bit = !((scalarInt >> t) & BigInteger.One).IsZero;
                if (swap != bit)
                {
                    BigInteger tmp = x2; x2 = x3; x3 = tmp;
                    tmp = z2; z2 = z3; z3 = tmp;
                }
                swap = bit;

                BigInteger a = Mod(x2 + z2, P25519);
                BigInteger aa = Mod(a * a, P25519);
                BigInteger b = Mod(x2 - z2, P25519);
                BigInteger bb = Mod(b * b, P25519);
                BigInteger e = Mod(aa - bb, P25519);
                BigInteger c = Mod(x3 + z3, P25519);
                BigInteger d = Mod(x3 - z3, P25519);
                BigInteger da = Mod(d * a, P25519);
                BigInteger cb = Mod(c * b, P25519);
                BigInteger sum = Mod(da + cb, P25519);
                BigInteger diff = Mod(da - cb, P25519);
                x3 = Mod(sum * sum, P25519);
                z3 = Mod(x1 * Mod(diff * diff, P25519), P25519);
                x2 = Mod(aa * bb, P25519);
                z2 = Mod(e * Mod(aa + A24 * e, P25519), P25519);
            }
            if (swap)
            {
                BigInteger tmp = x2; x2 = x3; x3 = tmp;
                tmp = z2; z2 = z3; z3 = tmp;
            }

            BigInteger result = Mod(x2 * BigInteger.ModPow(z2, P25519 - 2, P25519), P25519);
            return ToLittleEndian(result, 32);
        }

        public sealed class EphemeralKey
        {
            public byte[] Private;
            public string PublicB64; // DER SPKI, base64
        }

        public static EphemeralKey NewEphemeral()
        {
            byte[] priv = RandomBytes(32);
            var basePoint = new byte[32];
            basePoint[0] = 9;
            byte[] pub = X25519(priv, basePoint);
            return new EphemeralKey { Private = priv, PublicB64 = Convert.ToBase64String(Concat(SpkiPrefix, pub)) };
        }

        /// <summary>Karşı tarafın DER SPKI açık anahtarıyla ortak sır (32 bayt).</summary>
        public static byte[] Ecdh(byte[] priv, string peerSpkiB64)
        {
            byte[] der = Convert.FromBase64String(peerSpkiB64 ?? "");
            if (der.Length != SpkiPrefix.Length + 32) throw new CryptographicException("Geçersiz geçici anahtar");
            for (int i = 0; i < SpkiPrefix.Length; i++)
                if (der[i] != SpkiPrefix[i]) throw new CryptographicException("Geçersiz geçici anahtar türü");
            var raw = new byte[32];
            Buffer.BlockCopy(der, SpkiPrefix.Length, raw, 0, 32);
            byte[] secret = X25519(priv, raw);
            // Tümü sıfır sonuç (düşük dereceli nokta) reddedilir
            int acc = 0;
            foreach (byte bt in secret) acc |= bt;
            if (acc == 0) throw new CryptographicException("Geçersiz geçici anahtar");
            return secret;
        }

        // ------------------------------------------------------------------ Oturum anahtarları
        public sealed class SessionKeys : IDisposable
        {
            public AesGcm ClientToHost;
            public AesGcm HostToClient;
            public byte[] Confirm;

            public void Dispose()
            {
                ClientToHost?.Dispose();
                HostToClient?.Dispose();
            }
        }

        public static SessionKeys DeriveKeys(byte[] ecdh, byte[] auth, byte[] transcript)
        {
            byte[] okm = Hkdf(false, Concat(ecdh, auth), transcript, Encoding.ASCII.GetBytes("gecit-v2-session"), 96);
            var c2h = new byte[32];
            var h2c = new byte[32];
            var confirm = new byte[32];
            Buffer.BlockCopy(okm, 0, c2h, 0, 32);
            Buffer.BlockCopy(okm, 32, h2c, 0, 32);
            Buffer.BlockCopy(okm, 64, confirm, 0, 32);
            return new SessionKeys { ClientToHost = new AesGcm(c2h), HostToClient = new AesGcm(h2c), Confirm = confirm };
        }

        public static string ConfirmMac(SessionKeys keys, string label, byte[] transcript)
        {
            return Convert.ToBase64String(HmacSha256(keys.Confirm, Encoding.ASCII.GetBytes(label), transcript));
        }

        /// <summary>Sayaç tabanlı 12 baytlık nonce: 4 sıfır bayt + 8 bayt big-endian sayaç.</summary>
        public static byte[] Nonce(ulong counter)
        {
            var nonce = new byte[12];
            for (int i = 0; i < 8; i++) nonce[11 - i] = (byte)(counter >> (8 * i));
            return nonce;
        }
    }

    /// <summary>AES-256-GCM (Windows CNG). .NET Framework'te hazır sınıf olmadığı için bcrypt.dll çağrılır.</summary>
    internal sealed class AesGcm : IDisposable
    {
        private const int TagSize = 16;
        private const uint StatusAuthTagMismatch = 0xC000A002;
        private static readonly IntPtr Algorithm = OpenAlgorithm();
        private IntPtr _key;

        [StructLayout(LayoutKind.Sequential)]
        private struct AuthInfo
        {
            public int cbSize;
            public int dwInfoVersion;
            public IntPtr pbNonce;
            public int cbNonce;
            public IntPtr pbAuthData;
            public int cbAuthData;
            public IntPtr pbTag;
            public int cbTag;
            public IntPtr pbMacContext;
            public int cbMacContext;
            public int cbAAD;
            public long cbData;
            public int dwFlags;
        }

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern uint BCryptOpenAlgorithmProvider(out IntPtr algorithm, string algId, string implementation, uint flags);

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern uint BCryptSetProperty(IntPtr obj, string property, byte[] input, int inputSize, uint flags);

        [DllImport("bcrypt.dll")]
        private static extern uint BCryptGenerateSymmetricKey(IntPtr algorithm, out IntPtr key, IntPtr keyObject, int keyObjectSize, byte[] secret, int secretSize, uint flags);

        [DllImport("bcrypt.dll")]
        private static extern uint BCryptDestroyKey(IntPtr key);

        [DllImport("bcrypt.dll")]
        private static extern uint BCryptEncrypt(IntPtr key, byte[] input, int inputSize, ref AuthInfo info, IntPtr iv, int ivSize, byte[] output, int outputSize, out int resultSize, uint flags);

        [DllImport("bcrypt.dll")]
        private static extern uint BCryptDecrypt(IntPtr key, byte[] input, int inputSize, ref AuthInfo info, IntPtr iv, int ivSize, byte[] output, int outputSize, out int resultSize, uint flags);

        private static IntPtr OpenAlgorithm()
        {
            IntPtr algorithm;
            Check(BCryptOpenAlgorithmProvider(out algorithm, "AES", null, 0));
            byte[] mode = Encoding.Unicode.GetBytes("ChainingModeGCM\0");
            Check(BCryptSetProperty(algorithm, "ChainingMode", mode, mode.Length, 0));
            return algorithm;
        }

        private static void Check(uint status)
        {
            if (status != 0) throw new CryptographicException("Şifreleme hatası: 0x" + status.ToString("X8"));
        }

        public AesGcm(byte[] key)
        {
            if (key == null || key.Length != 32) throw new CryptographicException("Geçersiz anahtar");
            Check(BCryptGenerateSymmetricKey(Algorithm, out _key, IntPtr.Zero, 0, key, key.Length, 0));
        }

        /// <summary>Şifreler; dönüş: şifreli metin || 16 bayt etiket.</summary>
        public byte[] Seal(byte[] nonce, byte[] plaintext)
        {
            var output = new byte[plaintext.Length + TagSize];
            var cipher = new byte[plaintext.Length];
            Run(true, nonce, plaintext, cipher, output, plaintext.Length);
            Buffer.BlockCopy(cipher, 0, output, 0, cipher.Length);
            return output;
        }

        /// <summary>Çözer; etiket doğrulanamazsa istisna atar. Girdi: şifreli metin || 16 bayt etiket.</summary>
        public byte[] Open(byte[] nonce, byte[] sealedData, int offset, int count)
        {
            if (count < TagSize) throw new CryptographicException("Geçersiz çerçeve");
            int size = count - TagSize;
            var cipher = new byte[size];
            Buffer.BlockCopy(sealedData, offset, cipher, 0, size);
            var tagHolder = new byte[size + TagSize];
            Buffer.BlockCopy(sealedData, offset + size, tagHolder, size, TagSize);
            var plain = new byte[size];
            Run(false, nonce, cipher, plain, tagHolder, size);
            return plain;
        }

        // tagBuffer: etiketin okunduğu/yazıldığı dizi; etiket tagOffset konumundadır
        private void Run(bool encrypt, byte[] nonce, byte[] input, byte[] output, byte[] tagBuffer, int tagOffset)
        {
            GCHandle nonceHandle = GCHandle.Alloc(nonce, GCHandleType.Pinned);
            GCHandle tagHandle = GCHandle.Alloc(tagBuffer, GCHandleType.Pinned);
            try
            {
                var info = new AuthInfo
                {
                    cbSize = Marshal.SizeOf(typeof(AuthInfo)),
                    dwInfoVersion = 1,
                    pbNonce = nonceHandle.AddrOfPinnedObject(),
                    cbNonce = nonce.Length,
                    pbTag = IntPtr.Add(tagHandle.AddrOfPinnedObject(), tagOffset),
                    cbTag = TagSize,
                };
                int resultSize;
                uint status = encrypt
                    ? BCryptEncrypt(_key, input, input.Length, ref info, IntPtr.Zero, 0, output, output.Length, out resultSize, 0)
                    : BCryptDecrypt(_key, input, input.Length, ref info, IntPtr.Zero, 0, output, output.Length, out resultSize, 0);
                if (status == StatusAuthTagMismatch) throw new CryptographicException("Çerçeve doğrulanamadı");
                Check(status);
            }
            finally
            {
                nonceHandle.Free();
                tagHandle.Free();
            }
        }

        public void Dispose()
        {
            IntPtr key = System.Threading.Interlocked.Exchange(ref _key, IntPtr.Zero);
            if (key != IntPtr.Zero) BCryptDestroyKey(key);
            GC.SuppressFinalize(this);
        }

        // Bağlantı kapanırken anahtar başka bir iş parçacığında kullanılıyor olabilir;
        // tutamaç bu yüzden çöp toplayıcıya bırakılır.
        ~AesGcm()
        {
            IntPtr key = System.Threading.Interlocked.Exchange(ref _key, IntPtr.Zero);
            if (key != IntPtr.Zero) BCryptDestroyKey(key);
        }
    }
}
