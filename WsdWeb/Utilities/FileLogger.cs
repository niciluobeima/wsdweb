using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web;

namespace WsdWeb.Utilities
{
    /// <summary>
    /// 轻量文件日志：按天写入 App_Data\logs\yyyy-MM-dd.log。
    ///
    /// 传感器 7×24 上报，出问题时没有日志基本无法排查；
    /// 这里刻意做得非常简单：同步追加、失败即忽略，
    /// 日志本身出问题绝不能影响业务请求。
    ///
    /// 目录选择做了三级回退，因为 App_Data 默认不一定有写权限：
    /// App_Data\logs → 站点根目录\App_Data\logs → 系统临时目录\WsdWeb\logs。
    /// 三级都不可写时直接放弃写日志，不会抛异常。
    /// </summary>
    public static class FileLogger
    {
        private static readonly object Sync = new object();
        private static DateTime _lastCleanupDate = DateTime.MinValue;
        private static string _logDirectory;

        /// <summary>日志保留天数，超过的自动删除</summary>
        private const int KeepDays = 30;

        /// <summary>当前实际使用的日志目录，供"系统维护"页展示</summary>
        public static string CurrentDirectory
        {
            get
            {
                var dir = ResolveLogDirectory();
                return string.IsNullOrEmpty(dir) ? "（所有候选目录都不可写，日志已禁用）" : dir;
            }
        }

        public static void Info(string message) { Write("INFO", message); }

        public static void Warn(string message) { Write("WARN", message); }

        public static void Error(string message) { Write("ERROR", message); }

        public static void Error(string message, Exception ex)
        {
            if (ex == null)
            {
                Write("ERROR", message);
                return;
            }

            Write("ERROR", string.Format("{0} | {1}: {2}{3}{4}",
                message, ex.GetType().Name, ex.Message, Environment.NewLine, ex.StackTrace));
        }

        private static void Write(string level, string message)
        {
            try
            {
                var dir = ResolveLogDirectory();
                if (string.IsNullOrEmpty(dir)) return;

                var file = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                var line = string.Format("{0} [{1}] {2}{3}",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"), level, message, Environment.NewLine);

                lock (Sync)
                {
                    File.AppendAllText(file, line, Encoding.UTF8);
                    CleanupIfNeeded(dir);
                }
            }
            catch
            {
                // 日志失败不影响业务流程
            }
        }

        /// <summary>
        /// 找到第一个真正可写的日志目录并缓存。
        /// 只判断目录是否存在是不够的 —— App_Data 存在但应用程序池账号没有写权限时，
        /// 必须实际写一次文件才能发现。
        /// </summary>
        private static string ResolveLogDirectory()
        {
            if (!string.IsNullOrEmpty(_logDirectory)) return _logDirectory;

            var candidates = new List<string>();

            try
            {
                if (HttpContext.Current != null)
                    candidates.Add(Path.Combine(HttpContext.Current.Server.MapPath("~/App_Data"), "logs"));
            }
            catch
            {
                // 非 Web 上下文或 MapPath 失败，走后面的候选
            }

            candidates.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data", "logs"));
            candidates.Add(Path.Combine(Path.GetTempPath(), "WsdWeb", "logs"));

            foreach (var dir in candidates)
            {
                try
                {
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                    var probe = Path.Combine(dir, ".write-test");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);

                    _logDirectory = dir;
                    return _logDirectory;
                }
                catch
                {
                    // 试下一个候选目录
                }
            }

            return null;
        }

        /// <summary>每天最多清理一次，删除超过 KeepDays 的日志文件</summary>
        private static void CleanupIfNeeded(string dir)
        {
            var today = DateTime.Today;
            if (_lastCleanupDate == today) return;
            _lastCleanupDate = today;

            try
            {
                var deadline = today.AddDays(-KeepDays);
                foreach (var f in Directory.GetFiles(dir, "*.log"))
                {
                    if (File.GetLastWriteTime(f) < deadline) File.Delete(f);
                }
            }
            catch
            {
            }
        }
    }
}
