using System;
using System.Configuration;
using System.Threading;
using WsdWeb.DAL;

namespace WsdWeb.Utilities
{
    /// <summary>
    /// 历史数据自动清理。
    ///
    /// 目标：只保留最近 N 天数据（N 存在数据库 SysConfig.AutoPurgeKeepDays，
    ///       系统维护页可直接改、改完立即生效；默认 14），
    ///       超期数据自动删除，不用再人工上维护页点「清理历史数据」。
    ///
    /// 为什么不做成 SQL Server 作业：
    ///   客户机的 SQL Server 多半是 Express 版，而 Express 没有 SQL Server Agent，
    ///   作业根本跑不起来。做在程序里就能跟着站点走，部署到哪都生效。
    ///
    /// 为什么不用纯定时器（Timer）：
    ///   IIS 应用程序池空闲一段时间会被回收，进程内的 Timer 随之消失，清理就断了。
    ///
    /// 实际做法 —— 惰性检查：
    ///   由「传感器上报」和「应用启动」两个时机触发一次极轻量的检查。
    ///   传感器 7×24 持续上报，检查必然会被执行到；而没有上报时数据也不再增长，
    ///   不清理同样没有风险。真正的清理工作丢到后台线程，不拖慢上报响应。
    /// </summary>
    public static class AutoPurge
    {
        private static readonly object Gate = new object();

        /// <summary>上次真正查库的时间，用于节流，避免每次上报都打一次数据库</summary>
        private static DateTime _lastCheck = DateTime.MinValue;

        /// <summary>是否已有清理任务在跑，防止并发重复清理</summary>
        private static bool _running;

        /// <summary>两次真正查库之间的最小间隔（同一进程内）</summary>
        private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

        /// <summary>
        /// 保留天数：0 或负数表示关闭自动清理。
        /// 取值交给 AppConfig（数据库 SysConfig.AutoPurgeKeepDays → Web.config → 默认 14，带缓存），
        /// 所以系统维护页上改完立即生效。
        /// </summary>
        public static int KeepDays
        {
            get { return AppConfig.GetInt("AutoPurgeKeepDays", "AutoPurgeKeepDays", 14); }
        }

        /// <summary>
        /// 让保留天数缓存失效（界面改完天数要调，否则得等进程重启才生效）。
        /// MaintenanceController 保存时会调用。
        /// </summary>
        public static void InvalidateCache()
        {
            AppConfig.Invalidate("AutoPurgeKeepDays");
        }

        /// <summary>自动清理是否开启</summary>
        public static bool Enabled
        {
            get { return KeepDays > 0; }
        }

        /// <summary>
        /// 惰性触发一次检查，可在请求线程里放心调用：
        /// 正常情况下只是几次内存判断，最坏情况也只是把活儿交给后台线程。
        /// 内部吞掉所有异常，绝不向调用方抛出。
        /// </summary>
        public static void TryRun()
        {
            int keepDays = KeepDays;
            if (keepDays <= 0) return;

            lock (Gate)
            {
                if (_running) return;
                if (DateTime.Now - _lastCheck < CheckInterval) return;

                _lastCheck = DateTime.Now;
                _running = true;
            }

            ThreadPool.QueueUserWorkItem(state => RunCore(keepDays));
        }

        /// <summary>
        /// 应用启动时跑一次（不受节流限制），
        /// 这样长时间停机后重启，也能立刻把超期数据清掉。
        /// 注意这里刻意<strong>不</strong>刷新节流时间戳：让紧随其后的首次上报
        /// 仍能正常触发一次检查（多查一次 MIN 的代价可以忽略），
        /// 免得"启动时查过、之后一小时内上报都不查"造成空窗。
        /// </summary>
        public static void RunOnStartup()
        {
            int keepDays = KeepDays;
            if (keepDays <= 0) return;

            lock (Gate)
            {
                if (_running) return;
                _running = true;
            }

            ThreadPool.QueueUserWorkItem(state => RunCore(keepDays));
        }

        private static void RunCore(int keepDays)
        {
            try
            {
                var dal = new WsdDAL();

                var earliest = dal.GetEarliestHistoryDate();
                if (!earliest.HasValue) return;                 // 表为空，没什么可清

                var deadline = DateTime.Now.AddDays(-keepDays);
                if (earliest.Value >= deadline) return;          // 最早数据还没过保留期，不动

                var deleted = dal.PurgeHistoryOlderThan(keepDays);
                FileLogger.Info(string.Format(
                    "自动清理历史数据完成：保留 {0} 天，删除 {1} 行（清理前最早数据 {2:yyyy-MM-dd HH:mm}）",
                    keepDays, deleted, earliest.Value));
            }
            catch (Exception ex)
            {
                FileLogger.Error("自动清理历史数据失败，保留天数=" + keepDays, ex);
            }
            finally
            {
                lock (Gate) { _running = false; }
            }
        }
    }
}
