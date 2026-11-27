using System;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;

namespace KzVpn
{
    // RFC 7748 X25519. Deliberately header-free and independent of the Android
    // identity: the Windows device gets its own key pair, kept only locally.
    internal static class X25519
    {
        private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
        private static readonly BigInteger A24 = 121665;
        // Decode() and Scalar() both require the full 32-byte little-endian form;
        // a one-byte { 9 } literal used to trip "Длина входного массива неверна".
        private static readonly byte[] Base = CreateBase();

        private static byte[] CreateBase()
        {
            var point = new byte[32];
            point[0] = 9;
            return point;
        }

        internal static byte[] PublicKey(byte[] privateKey)
        {
            return Scalar(privateKey, Base);
        }

        internal static byte[] SharedSecret(byte[] privateKey, byte[] peerPublic)
        {
            if (peerPublic == null || peerPublic.Length != 32) throw new InvalidDataException();
            return Scalar(privateKey, peerPublic);
        }

        private static byte[] Scalar(byte[] privateKey, byte[] point)
        {
            if (privateKey == null || privateKey.Length != 32) throw new InvalidDataException();
            var scalar = new byte[32]; Array.Copy(privateKey, scalar, 32);
            scalar[0] &= 248; scalar[31] &= 127; scalar[31] |= 64;
            BigInteger x1 = Decode(point);
            BigInteger x2 = 1, z2 = 0, x3 = x1, z3 = 1;
            int swap = 0;
            for (int bit = 254; bit >= 0; bit--)
            {
                int current = (scalar[bit >> 3] >> (bit & 7)) & 1;
                swap ^= current;
                if (swap != 0) { Swap(ref x2, ref x3); Swap(ref z2, ref z3); }
                swap = current;
                BigInteger a = Mod(x2 + z2), aa = Mod(a * a), b = Mod(x2 - z2), bb = Mod(b * b);
                BigInteger e = Mod(aa - bb), c = Mod(x3 + z3), d = Mod(x3 - z3);
                BigInteger da = Mod(d * a), cb = Mod(c * b);
                x3 = Mod(Mod(da + cb) * Mod(da + cb));
                z3 = Mod(x1 * Mod(Mod(da - cb) * Mod(da - cb)));
                x2 = Mod(aa * bb);
                z2 = Mod(e * Mod(aa + Mod(A24 * e)));
            }
            if (swap != 0) { Swap(ref x2, ref x3); Swap(ref z2, ref z3); }
            return Encode(Mod(x2 * Inverse(z2)));
        }

        private static void Swap(ref BigInteger left, ref BigInteger right) { BigInteger value = left; left = right; right = value; }
        private static BigInteger Mod(BigInteger value) { BigInteger result = value % P; return result.Sign < 0 ? result + P : result; }
        private static BigInteger Decode(byte[] value)
        {
            var copy = new byte[32]; Array.Copy(value, copy, 32); copy[31] &= 0x7F;
            var extended = new byte[33]; Array.Copy(copy, extended, 32);
            return new BigInteger(extended);
        }
        private static byte[] Encode(BigInteger value)
        {
            byte[] raw = value.ToByteArray(), result = new byte[32];
            Array.Copy(raw, result, Math.Min(raw.Length, 32));
            result[31] &= 0x7F; return result;
        }
        private static BigInteger Inverse(BigInteger value)
        {
            // P is prime; exponentiation is short enough for a one-off key exchange.
            BigInteger result = 1, power = Mod(value), exponent = P - 2;
            while (exponent > 0)
            {
                if (!exponent.IsEven) result = Mod(result * power);
                power = Mod(power * power); exponent >>= 1;
            }
            return result;
        }
        internal static bool SelfTest()
        {
            byte[] alice = Hex("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
            byte[] bob = Hex("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
            byte[] alicePublic = PublicKey(alice), bobPublic = PublicKey(bob);
            if (ToHex(alicePublic) != "8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a") return false;
            if (ToHex(bobPublic) != "de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f") return false;
            return ToHex(SharedSecret(alice, bobPublic)) == "4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742"
                && ToHex(SharedSecret(bob, alicePublic)) == "4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742";
        }
        private static byte[] Hex(string value)
        {
            var bytes = new byte[value.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(value.Substring(i * 2, 2), 16);
            return bytes;
        }
        private static string ToHex(byte[] value) { return BitConverter.ToString(value).Replace("-", "").ToLowerInvariant(); }
    }

    // The private half never leaves this machine in clear text: DPAPI ties it to
    // the current Windows profile, and nothing about it is logged or reported.
    internal static class DeviceIdentity
    {
        private static readonly object gate = new object();
        private static string publicKey;
        private static byte[] entropy = { 0x4B, 0x5A, 0x56, 0x50, 0x4E, 0x44, 0x45, 0x56, 0x49, 0x43, 0x45 };
#if KZVPN_CHECKS
        private static string testFolderOverride;
        internal static string TestFolderOverride
        {
            set { lock (gate) { testFolderOverride = PathRules.Normalize(value); publicKey = null; } }
        }
#endif

        internal static string Folder
        {
            get
            {
#if KZVPN_CHECKS
                if (testFolderOverride != null) return testFolderOverride;
#endif
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (String.IsNullOrWhiteSpace(local)) local = Path.GetDirectoryName(Settings.StorePath);
                return Path.Combine(PathRules.Normalize(local), "KzVpnControl");
            }
        }
        internal static string KeyPath { get { return Path.Combine(Folder, "device.key"); } }

        internal static string PublicKey
        {
            get
            {
                lock (gate)
                {
                    if (publicKey != null) return publicKey;
                    byte[] bytes = Load();
                    publicKey = Convert.ToBase64String(X25519.PublicKey(bytes));
                    return publicKey;
                }
            }
        }

        // The WireGuard private key of this device. It is handed only to the profile
        // builder, which writes it into the protected folder; it is never logged,
        // reported or sent anywhere.
        internal static string PrivateKeyBase64
        {
            get { lock (gate) { return Convert.ToBase64String(Load()); } }
        }

        private static byte[] Load()
        {
            Directory.CreateDirectory(Folder);
            if (File.Exists(KeyPath))
            {
                FilePathSafety.RequireRegular(KeyPath);
                byte[] protectedBytes = File.ReadAllBytes(KeyPath);
                if (protectedBytes.Length == 0 || protectedBytes.Length > 512) throw new InvalidDataException("Файл ключа устройства повреждён.");
                byte[] clear = ProtectedData.Unprotect(protectedBytes, entropy, DataProtectionScope.CurrentUser);
                if (clear.Length != 32) throw new InvalidDataException("Файл ключа устройства повреждён.");
                return clear;
            }
            var fresh = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(fresh);
            byte[] sealedBytes = ProtectedData.Protect(fresh, entropy, DataProtectionScope.CurrentUser);
            string temporary = Path.Combine(Folder, "device-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temporary, sealedBytes);
                File.Move(temporary, KeyPath);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return fresh;
        }
    }
}
