using System;
using System.Collections.Generic;

namespace WsdWeb.Utilities
{
    /// <summary>
    /// 登录失败限流（进程内实现）。
    ///
    /// 同一用户名连续失败 MaxFailures 次后锁定 LockDuration，
    /// 用于挡住脚本化的密码爆破。数据只存在内存里，
    /// 应用池回收后计数清零 —— 对单机部署足够，
    /// 若将来部署到多台服务器需要换成 Redis/数据库存储。
    /// </summary>
    public static class LoginThrottle
    {
        private const int MaxFailures = 5;
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(10);

        private sealed class Entry
        {
            public int Failures;
            public DateTime FirstFailureUtc;
            public DateTime LockedUntilUtc;
        }

        private static readonly Dictionary<string, Entry> Map =
            new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        private static readonly object Sync = new object();

        /// <summary>
        /// 是否处于锁定状态；是则返回剩余等待秒数
        /// </summary>
        public static bool IsLocked(string key, out int remainingSeconds)
        {
            remainingSeconds = 0;
            if (string.IsNullOrEmpty(key)) return false;

            lock (Sync)
            {
                Entry e;
                if (!Map.TryGetValue(key, out e)) return false;

                var now = DateTime.UtcNow;
                if (e.LockedUntilUtc > now)
                {
                    remainingSeconds = (int)Math.Ceiling((e.LockedUntilUtc - now).TotalSeconds);
                    return true;
                }

                // 锁已过期，顺带清掉过期条目，避免字典无限增长
                if ((now - e.FirstFailureUtc) > Window && e.LockedUntilUtc <= now)
                    Map.Remove(key);

                return false;
            }
        }

        /// <summary>记录一次失败，达到阈值即锁定</summary>
        public static void RecordFailure(string key)
        {
            if (string.IsNullOrEmpty(key)) return;

            lock (Sync)
            {
                var now = DateTime.UtcNow;

                Entry e;
                if (!Map.TryGetValue(key, out e))
                {
                    e = new Entry { FirstFailureUtc = now };
                    Map[key] = e;
                }

                // 超出统计窗口则重新计数
                if ((now - e.FirstFailureUtc) > Window)
                {
                    e.Failures = 0;
                    e.FirstFailureUtc = now;
                }

                e.Failures++;

                if (e.Failures >= MaxFailures)
                {
                    e.LockedUntilUtc = now.Add(LockDuration);
                    e.Failures = 0;
                    e.FirstFailureUtc = now;
                }
            }
        }

        /// <summary>登录成功后清除计数</summary>
        public static void Reset(string key)
        {
            if (string.IsNullOrEmpty(key)) return;

            lock (Sync)
            {
                Map.Remove(key);
            }
        }
    }
}
