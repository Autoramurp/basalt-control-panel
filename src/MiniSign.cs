using System;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace BasaltLauncher
{
    /// <summary>Pure managed BLAKE2b-512 (RFC 7693) for Ed25519ph verification.</summary>
    internal static class Blake2b
    {
        private static readonly ulong[] Iv =
        {
            0x6a09e667f3bcc908UL, 0xbb67ae8584caa73bUL,
            0x3c6ef372fe94f82bUL, 0xa54ff53a5f1d36f1UL,
            0x510e527fade682d1UL, 0x9b05688c2b3e6c1fUL,
            0x1f83d9abfb41bd6bUL, 0x5be0cd19137e2179UL
        };

        private static readonly byte[][] Sigma =
        {
            new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 },
            new byte[] { 14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3 },
            new byte[] { 11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4 },
            new byte[] { 7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8 },
            new byte[] { 9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13 },
            new byte[] { 2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9 },
            new byte[] { 12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11 },
            new byte[] { 13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10 },
            new byte[] { 6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5 },
            new byte[] { 10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0 },
            new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 },
            new byte[] { 14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3 }
        };

        internal static byte[] Hash512(byte[] data)
        {
            if (data == null) data = new byte[0];
            var h = new ulong[8];
            Array.Copy(Iv, h, 8);
            h[0] ^= 0x01010040UL; // fanout=1, depth=1, key length=0, output 64 bytes
            ulong t0 = 0;
            ulong t1 = 0;
            int offset = 0;
            while (offset + 128 < data.Length)
            {
                t0 += 128;
                if (t0 < 128) t1++;
                Compress(h, data, offset, false, t0, t1);
                offset += 128;
            }

            int remaining = data.Length - offset;
            var block = new byte[128];
            if (remaining > 0) Buffer.BlockCopy(data, offset, block, 0, remaining);
            t0 += (ulong)remaining;
            if (t0 < (ulong)remaining) t1++;
            Compress(h, block, 0, true, t0, t1);

            var output = new byte[64];
            for (int i = 0; i < 8; i++)
            {
                byte[] word = BitConverter.GetBytes(h[i]);
                Buffer.BlockCopy(word, 0, output, i * 8, 8);
            }
            return output;
        }

        private static void Compress(ulong[] h, byte[] block, int offset,
            bool last, ulong t0, ulong t1)
        {
            var v = new ulong[16];
            var m = new ulong[16];
            for (int i = 0; i < 8; i++)
            {
                v[i] = h[i];
                v[i + 8] = Iv[i];
                m[i] = ReadUInt64(block, offset + i * 8);
                m[i + 8] = ReadUInt64(block, offset + (i + 8) * 8);
            }
            v[12] ^= t0;
            v[13] ^= t1;
            if (last) v[14] = ~v[14];

            for (int round = 0; round < 12; round++)
            {
                byte[] s = Sigma[round];
                Mix(v, 0, 4, 8, 12, m[s[0]], m[s[1]]);
                Mix(v, 1, 5, 9, 13, m[s[2]], m[s[3]]);
                Mix(v, 2, 6, 10, 14, m[s[4]], m[s[5]]);
                Mix(v, 3, 7, 11, 15, m[s[6]], m[s[7]]);
                Mix(v, 0, 5, 10, 15, m[s[8]], m[s[9]]);
                Mix(v, 1, 6, 11, 12, m[s[10]], m[s[11]]);
                Mix(v, 2, 7, 8, 13, m[s[12]], m[s[13]]);
                Mix(v, 3, 4, 9, 14, m[s[14]], m[s[15]]);
            }
            for (int i = 0; i < 8; i++)
            {
                h[i] ^= v[i] ^ v[i + 8];
            }
        }

        private static void Mix(ulong[] v, int a, int b, int c, int d, ulong x, ulong y)
        {
            unchecked
            {
                v[a] = v[a] + v[b] + x;
                v[d] = RotateRight(v[d] ^ v[a], 32);
                v[c] = v[c] + v[d];
                v[b] = RotateRight(v[b] ^ v[c], 24);
                v[a] = v[a] + v[b] + y;
                v[d] = RotateRight(v[d] ^ v[a], 16);
                v[c] = v[c] + v[d];
                v[b] = RotateRight(v[b] ^ v[c], 63);
            }
        }

        private static ulong RotateRight(ulong value, int bits)
        {
            return (value >> bits) | (value << (64 - bits));
        }

        private static ulong ReadUInt64(byte[] data, int offset)
        {
            ulong value = 0;
            for (int i = 0; i < 8; i++)
            {
                value |= ((ulong)data[offset + i]) << (8 * i);
            }
            return value;
        }
    }

    /// <summary>
    /// Pure managed Ed25519 signature verification (RFC 8032), used with
    /// BLAKE2b-512 for minisign "ED" signatures over release manifests.
    /// </summary>
    internal static class Ed25519
    {
        private static readonly BigInteger P = (BigInteger.One << 255) - 19;
        private static readonly BigInteger L =
            (BigInteger.One << 252) +
            BigInteger.Parse("27742317777372353535851937790883648493", CultureInfo.InvariantCulture);
        private static readonly BigInteger D;
        private static readonly BigInteger D2;
        private static readonly BigInteger I;
        private static readonly Point BasePoint;

        private sealed class Point
        {
            internal BigInteger X;
            internal BigInteger Y;
            internal BigInteger Z;
            internal BigInteger T;
        }

        static Ed25519()
        {
            D = Mod(-121665 * Inv(121666));
            D2 = Mod(D * 2);
            I = ModPow(2, (P - 1) / 4);
            BigInteger by = Mod(4 * Inv(5));
            BigInteger? bx = RecoverX(by, 0);
            if (!bx.HasValue) throw new InvalidOperationException("Ed25519 base point initialization failed");
            BasePoint = new Point
            {
                X = bx.Value,
                Y = by,
                Z = BigInteger.One,
                T = Mod(bx.Value * by)
            };
        }

        internal static bool Verify(byte[] signature, byte[] message, byte[] publicKey)
        {
            if (signature == null || signature.Length != 64 ||
                publicKey == null || publicKey.Length != 32)
            {
                return false;
            }
            if (message == null) message = new byte[0];
            byte[] rBytes = new byte[32];
            byte[] sBytes = new byte[32];
            Buffer.BlockCopy(signature, 0, rBytes, 0, 32);
            Buffer.BlockCopy(signature, 32, sBytes, 0, 32);
            BigInteger s = FromLittleEndian(sBytes);
            if (s >= L) return false;

            Point a = DecodePoint(publicKey);
            Point r = DecodePoint(rBytes);
            if (a == null || r == null) return false;

            var hashInput = new byte[64 + message.Length];
            Buffer.BlockCopy(rBytes, 0, hashInput, 0, 32);
            Buffer.BlockCopy(publicKey, 0, hashInput, 32, 32);
            Buffer.BlockCopy(message, 0, hashInput, 64, message.Length);
            BigInteger h;
            using (SHA512 sha = SHA512.Create())
            {
                h = FromLittleEndian(sha.ComputeHash(hashInput)) % L;
            }

            Point left = ScalarMultiply(BasePoint, s);
            Point right = Add(r, ScalarMultiply(a, h));
            return Equal(left, right);
        }

        private static Point DecodePoint(byte[] encoded)
        {
            if (encoded == null || encoded.Length != 32) return null;
            var yBytes = new byte[32];
            Buffer.BlockCopy(encoded, 0, yBytes, 0, 32);
            int sign = (yBytes[31] >> 7) & 1;
            yBytes[31] &= 0x7f;
            BigInteger y = FromLittleEndian(yBytes);
            if (y >= P) return null;
            BigInteger? x = RecoverX(y, sign);
            if (!x.HasValue) return null;
            return new Point
            {
                X = x.Value,
                Y = y,
                Z = BigInteger.One,
                T = Mod(x.Value * y)
            };
        }

        private static BigInteger? RecoverX(BigInteger y, int sign)
        {
            if (y < 0 || y >= P) return null;
            BigInteger y2 = Mod(y * y);
            BigInteger u = Mod(y2 - 1);
            BigInteger v = Mod(D * y2 + 1);
            BigInteger v3 = Mod(Mod(v * v) * v);
            BigInteger v7 = Mod(Mod(v3 * v3) * v);
            BigInteger x = Mod(Mod(u * v3) * ModPow(Mod(u * v7), (P - 5) / 8));
            BigInteger vx2 = Mod(Mod(v * x) * x);
            if (vx2 != u)
            {
                if (vx2 == Mod(-u))
                {
                    x = Mod(x * I);
                }
                else
                {
                    return null;
                }
            }
            if (x == 0 && sign == 1) return null;
            if (((int)(x & 1)) != sign) x = P - x;
            return x;
        }

        private static Point Add(Point p, Point q)
        {
            BigInteger a = Mod((p.Y - p.X) * (q.Y - q.X));
            BigInteger b = Mod((p.Y + p.X) * (q.Y + q.X));
            BigInteger c = Mod(Mod(p.T * D2) * q.T);
            BigInteger d = Mod(2 * p.Z * q.Z);
            BigInteger e = Mod(b - a);
            BigInteger f = Mod(d - c);
            BigInteger g = Mod(d + c);
            BigInteger h = Mod(b + a);
            return new Point
            {
                X = Mod(e * f),
                Y = Mod(g * h),
                T = Mod(e * h),
                Z = Mod(f * g)
            };
        }

        private static Point Double(Point p)
        {
            BigInteger a = Mod(p.X * p.X);
            BigInteger b = Mod(p.Y * p.Y);
            BigInteger c = Mod(2 * p.Z * p.Z);
            BigInteger h = Mod(a + b);
            BigInteger sum = Mod(p.X + p.Y);
            BigInteger e = Mod(h - Mod(sum * sum));
            BigInteger g = Mod(a - b);
            BigInteger f = Mod(c + g);
            return new Point
            {
                X = Mod(e * f),
                Y = Mod(g * h),
                T = Mod(e * h),
                Z = Mod(f * g)
            };
        }

        private static Point ScalarMultiply(Point point, BigInteger scalar)
        {
            var result = new Point
            {
                X = BigInteger.Zero,
                Y = BigInteger.One,
                Z = BigInteger.One,
                T = BigInteger.Zero
            };
            Point addend = point;
            BigInteger k = scalar;
            while (k > 0)
            {
                if (!k.IsEven) result = Add(result, addend);
                addend = Double(addend);
                k = k >> 1;
            }
            return result;
        }

        private static bool Equal(Point p, Point q)
        {
            BigInteger pzq = Mod(p.Z * q.Z); // only used to keep the expression shape clear
            return Mod(p.X * q.Z) == Mod(q.X * p.Z) &&
                Mod(p.Y * q.Z) == Mod(q.Y * p.Z) &&
                pzq != 0;
        }

        private static BigInteger Mod(BigInteger value)
        {
            BigInteger result = value % P;
            if (result < 0) result += P;
            return result;
        }

        private static BigInteger ModPow(BigInteger value, BigInteger exponent)
        {
            BigInteger result = BigInteger.One;
            BigInteger b = Mod(value);
            BigInteger e = exponent;
            while (e > 0)
            {
                if (!e.IsEven) result = Mod(result * b);
                b = Mod(b * b);
                e = e >> 1;
            }
            return result;
        }

        private static BigInteger Inv(BigInteger value)
        {
            return ModPow(value, P - 2);
        }

        private static BigInteger FromLittleEndian(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return BigInteger.Zero;
            var positive = new byte[bytes.Length + 1];
            Buffer.BlockCopy(bytes, 0, positive, 0, bytes.Length);
            return new BigInteger(positive);
        }
    }

    /// <summary>
    /// Verifies minisign signatures (Ed25519 / Ed25519ph) and enforces the
    /// pinned upstream public key and key ID.
    /// </summary>
    internal static class MiniSign
    {
        // Upstream Basalt release signing key (minisign "RW..." public key).
        internal const string BasaltReleasePublicKey =
            "RWRhA2IaIZdjqpYwsI09d0kn79OedZqql6BE0BIpxuM49IRvLdET+a65";

        internal static bool Verify(byte[] message, string signatureText,
            string publicKeyText, out string error)
        {
            error = "";
            if (message == null)
            {
                error = "待验证内容为空";
                return false;
            }
            byte[] publicKey;
            byte[] publicKeyId;
            if (!TryParsePublicKey(publicKeyText, out publicKey, out publicKeyId))
            {
                error = "发布公钥格式无效";
                return false;
            }

            string[] lines = (signatureText ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var nonEmpty = new System.Collections.Generic.List<string>();
            foreach (string line in lines)
            {
                if (!string.IsNullOrWhiteSpace(line)) nonEmpty.Add(line);
            }
            if (nonEmpty.Count < 4)
            {
                error = "签名文件不完整";
                return false;
            }

            byte[] mainLine;
            try
            {
                mainLine = Convert.FromBase64String(nonEmpty[1].Trim());
            }
            catch
            {
                error = "签名内容无法解码";
                return false;
            }
            if (mainLine.Length != 74)
            {
                error = "签名长度无效";
                return false;
            }
            string algorithm = Encoding.ASCII.GetString(mainLine, 0, 2);
            if (algorithm != "ED" && algorithm != "Ed")
            {
                error = "不支持的签名算法：" + algorithm;
                return false;
            }
            byte[] signatureKeyId = new byte[8];
            Buffer.BlockCopy(mainLine, 2, signatureKeyId, 0, 8);
            if (!EqualBytes(signatureKeyId, publicKeyId))
            {
                error = "签名密钥 ID 与固定公钥不一致";
                return false;
            }
            byte[] signature = new byte[64];
            Buffer.BlockCopy(mainLine, 10, signature, 0, 64);

            string trustedLine = nonEmpty[2];
            const string prefix = "trusted comment: ";
            string trustedComment;
            if (trustedLine.StartsWith(prefix, StringComparison.Ordinal))
                trustedComment = trustedLine.Substring(prefix.Length);
            else if (trustedLine.StartsWith("trusted comment:", StringComparison.Ordinal))
                trustedComment = trustedLine.Substring("trusted comment:".Length).TrimStart();
            else
            {
                error = "缺少可信注释行";
                return false;
            }

            byte[] signedData = algorithm == "ED" ? Blake2b.Hash512(message) : message;
            if (!Ed25519.Verify(signature, signedData, publicKey))
            {
                error = "主签名验证失败";
                return false;
            }

            byte[] globalSignature;
            try
            {
                globalSignature = Convert.FromBase64String(nonEmpty[3].Trim());
            }
            catch
            {
                error = "全局签名无法解码";
                return false;
            }
            if (globalSignature.Length != 64)
            {
                error = "全局签名长度无效";
                return false;
            }
            byte[] trustedBytes = Encoding.UTF8.GetBytes(trustedComment);
            var globalData = new byte[64 + trustedBytes.Length];
            Buffer.BlockCopy(signature, 0, globalData, 0, 64);
            Buffer.BlockCopy(trustedBytes, 0, globalData, 64, trustedBytes.Length);
            if (!Ed25519.Verify(globalSignature, globalData, publicKey))
            {
                error = "可信注释全局签名验证失败";
                return false;
            }
            return true;
        }

        private static bool TryParsePublicKey(string text, out byte[] publicKey, out byte[] keyId)
        {
            publicKey = null;
            keyId = null;
            try
            {
                byte[] raw = Convert.FromBase64String((text ?? "").Trim());
                if (raw.Length != 42) return false;
                if (raw[0] != 'E' || raw[1] != 'd') return false;
                keyId = new byte[8];
                Buffer.BlockCopy(raw, 2, keyId, 0, 8);
                publicKey = new byte[32];
                Buffer.BlockCopy(raw, 10, publicKey, 0, 32);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool EqualBytes(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            int diff = 0;
            for (int i = 0; i < left.Length; i++) diff |= left[i] ^ right[i];
            return diff == 0;
        }
    }
}