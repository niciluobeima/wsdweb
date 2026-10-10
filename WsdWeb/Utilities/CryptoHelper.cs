using System;
using System.Security.Cryptography;
using System.Text;

namespace WsdWeb.Utilities
{
    /// <summary>
    /// 密码哈希工具。
    ///
    /// 新密码统一使用 PBKDF2（HMACSHA1、10000 次迭代、16 字节随机盐），
    /// 存储格式：PBKDF2$迭代次数$盐(Base64)$哈希(Base64)，长度 82 字符，
    /// 可直接存入现有的 NVARCHAR(128) PasswordHash 列，无需改表。
    ///
    /// 同时兼容历史遗留的 SHA256(密码 + 固定盐) 十六进制格式：
    /// 老库里的 admin 等既有账号无需重置密码即可继续登录，
    /// 一旦用户修改密码，该账号会自动升级为 PBKDF2 格式。
    /// </summary>
    public static class CryptoHelper
    {
        /// <summary>仅供兼容旧哈希格式使用，不再用于生成新密码</summary>
        private const string LegacySalt = "Wsd@2024salt";

        private const string Pbkdf2Prefix = "PBKDF2";
        private const int Iterations = 10000;
        private const int SaltSize = 16;
        private const int HashSize = 32;

        /// <summary>密码最短长度，登录/改密共用</summary>
        public const int MinPasswordLength = 6;

        public static string HashPassword(string password)
        {
            var salt = new byte[SaltSize];
            using (var rng = new RNGCryptoServiceProvider())
                rng.GetBytes(salt);

            byte[] hash;
            using (var kdf = new Rfc2898DeriveBytes(password ?? string.Empty, salt, Iterations))
                hash = kdf.GetBytes(HashSize);

            return string.Join("$", new[]
            {
                Pbkdf2Prefix,
                Iterations.ToString(),
                Convert.ToBase64String(salt),
                Convert.ToBase64String(hash)
            });
        }

        public static bool Verify(string password, string storedHash)
        {
            if (string.IsNullOrEmpty(storedHash)) return false;

            if (storedHash.StartsWith(Pbkdf2Prefix + "$", StringComparison.Ordinal))
                return VerifyPbkdf2(password, storedHash);

            // 旧的 SHA256 格式
            return FixedTimeEquals(
                Encoding.UTF8.GetBytes(LegacySha256(password)),
                Encoding.UTF8.GetBytes(storedHash.ToLowerInvariant()));
        }

        private static bool VerifyPbkdf2(string password, string storedHash)
        {
            try
            {
                var parts = storedHash.Split('$');
                if (parts.Length != 4) return false;

                int iterations;
                if (!int.TryParse(parts[1], out iterations) || iterations < 1) return false;

                var salt = Convert.FromBase64String(parts[2]);
                var expected = Convert.FromBase64String(parts[3]);

                byte[] actual;
                using (var kdf = new Rfc2898DeriveBytes(password ?? string.Empty, salt, iterations))
                    actual = kdf.GetBytes(expected.Length);

                return FixedTimeEquals(actual, expected);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 逐字节比较且不提前返回，避免通过响应时间差推测哈希内容。
        /// </summary>
        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;

            var diff = 0;
            for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static string LegacySha256(string password)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes((password ?? string.Empty) + LegacySalt));
                var sb = new StringBuilder(bytes.Length * 2);
                foreach (var b in bytes) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
