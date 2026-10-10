using System;
using System.Web.Mvc;
using WsdWeb.Utilities;

namespace WsdWeb.Controllers
{
    /// <summary>
    /// 系统维护（仅管理员）: 数据量统计 / 数据库连通性自检 / 历史数据清理。
    ///
    /// 传感器 7×24 上报，DeviceData 表每天新增数千到数万行，
    /// 长期运行必须有人能定期清理，否则查询会越来越慢、磁盘会被吃满。
    /// </summary>
    [Authorize]
    public class MaintenanceController : BaseController
    {
        /// <summary>允许的最短保留天数，防止误操作把数据清空</summary>
        private const int MinKeepDays = 7;

        protected override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            base.OnActionExecuting(filterContext);

            if (!IsAdmin)
            {
                FileLogger.Warn("非管理员尝试访问系统维护: " + CurrentLoginName);
                filterContext.Result = new HttpStatusCodeResult(403, "只有管理员可以访问系统维护");
            }
        }

        // GET: /Maintenance
        public ActionResult Index()
        {
            try
            {
                ViewBag.Stats = Dal.GetTableStats();
            }
            catch (Exception ex)
            {
                FileLogger.Error("读取数据量统计失败", ex);
                ViewBag.Error = "读取数据量统计失败：" + ex.Message;
            }

            string connError;
            ViewBag.DbOk = Dal.TestConnection(out connError);
            ViewBag.DbError = connError;
            ViewBag.MinKeepDays = MinKeepDays;
            ViewBag.LogDir = FileLogger.CurrentDirectory;

            // 自动清理状态：让管理员一眼看到"现在到底会不会自动清、保留多少天"，
            // 不用去翻 Web.config。
            ViewBag.AutoPurgeEnabled = AutoPurge.Enabled;
            ViewBag.AutoPurgeKeepDays = AutoPurge.KeepDays;

            // 历史数据保存间隔（秒）：界面上可直接改，改完立即生效
            ViewBag.SaveIntervalSeconds = Dal.GetSaveIntervalSeconds();

            // 设备在线/离线判定阈值（秒）：同样可在界面上改
            ViewBag.OfflineSeconds = AppConfig.GetInt("OfflineSeconds", "OfflineSeconds", 120);

            return View();
        }

        // POST: /Maintenance/Purge
        /// <summary>
        /// 一次性清理：立刻删除 N 天前的历史数据（区别于自动清理的"定期保留设置"）。
        /// 注意：自动清理开着时，历史表里只有最近 AutoPurgeKeepDays 天的数据，
        /// 所以这里填一个比它更大的天数必然删 0 行 —— 这种情况要在结果里把原因讲清楚，
        /// 否则用户会以为操作失败。
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult Purge(int keepDays)
        {
            if (keepDays < MinKeepDays)
            {
                TempData["Message"] = string.Format("为了安全，本次删除的天数不能小于 {0} 天", MinKeepDays);
                return RedirectToAction("Index");
            }

            try
            {
                var deleted = Dal.PurgeHistoryOlderThan(keepDays);
                FileLogger.Info(string.Format("手动清理历史数据：删除 {0} 天前的记录，实际删除 {1} 行，by {2}",
                    keepDays, deleted, CurrentLoginName));

                if (deleted > 0)
                {
                    TempData["Message"] = string.Format("已删除 {0} 天前的历史数据，共 {1} 行", keepDays, deleted);
                }
                else
                {
                    // 删 0 行多半不是出错，而是这些数据早被自动清理删了 —— 说明白原因
                    var keepDaysNow = AutoPurge.KeepDays;
                    TempData["Message"] = keepDaysNow > 0
                        ? string.Format(
                            "没有可删的数据：{0} 天前的记录本来就不存在。自动清理当前保留最近 {1} 天，" +
                            "更早的数据早被它删掉了。想临时提前清理，请填一个小于 {1} 的天数。",
                            keepDays, keepDaysNow)
                        : string.Format("没有可删的数据：{0} 天前的记录不存在。", keepDays);
                }
            }
            catch (Exception ex)
            {
                FileLogger.Error("清理历史数据失败，删除天数=" + keepDays, ex);
                TempData["Message"] = "清理失败：" + ex.Message;
            }

            return RedirectToAction("Index");
        }

        /// <summary>
        /// 传感器上报时，历史表（DeviceData）的保存间隔（秒）。
        /// 值存在数据库 SysConfig 表，改完立即生效 —— 不需要编辑 Web.config，
        /// 也不用重启应用程序池。
        ///   0 或负数 = 每包上报都保存（不节流）
        ///   30      = 每 30 秒才往历史表写一条
        /// 注意：实时表（DeviceRealtime）始终每包更新，看板显示不受这个间隔影响。
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult SetSaveInterval(int saveIntervalSeconds)
        {
            // 防手抖：负数按 0 处理，上限一天
            if (saveIntervalSeconds < 0) saveIntervalSeconds = 0;
            if (saveIntervalSeconds > 86400) saveIntervalSeconds = 86400;

            try
            {
                AppConfig.Set("SaveIntervalSeconds", saveIntervalSeconds.ToString());
                FileLogger.Info(string.Format("修改历史数据保存间隔为 {0} 秒 by {1}",
                    saveIntervalSeconds, CurrentLoginName));

                TempData["Message"] = saveIntervalSeconds <= 0
                    ? "保存间隔已改为 0 秒：此后每包上报都写历史，已立即生效"
                    : string.Format("保存间隔已改为 {0} 秒，已立即生效（传感器下一次上报即按新间隔入库）",
                        saveIntervalSeconds);
            }
            catch (Exception ex)
            {
                FileLogger.Error("修改历史数据保存间隔失败，值=" + saveIntervalSeconds, ex);
                TempData["Message"] = "保存失败：" + ex.Message;
            }

            return RedirectToAction("Index");
        }

        /// <summary>
        /// 修改自动清理的保留天数（历史数据只保留最近 N 天）。
        /// 值存在数据库 SysConfig 表，改完立即生效；设为 0 表示关闭自动清理。
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult SetAutoPurgeKeepDays(int keepDays)
        {
            if (keepDays < 0) keepDays = 0;
            if (keepDays > 3650) keepDays = 3650;      // 上限 10 年，防手抖

            try
            {
                AppConfig.Set("AutoPurgeKeepDays", keepDays.ToString());   // 写库 + 缓存失效 = 立即生效

                FileLogger.Info(string.Format("修改自动清理保留天数为 {0} 天 by {1}",
                    keepDays, CurrentLoginName));

                TempData["Message"] = keepDays <= 0
                    ? "已关闭自动清理（保留天数设为 0），立即生效"
                    : string.Format("自动清理保留天数已设为 {0} 天，已立即生效（下次检查就按新天数清）", keepDays);
            }
            catch (Exception ex)
            {
                FileLogger.Error("修改自动清理保留天数失败，值=" + keepDays, ex);
                TempData["Message"] = "保存失败：" + ex.Message;
            }

            return RedirectToAction("Index");
        }

        /// <summary>
        /// 修改设备「在线 / 离线」判定阈值（秒）：
        /// 距最后一次上报超过该秒数即判为离线。
        /// 值存数据库 SysConfig，改完立即生效；看板下次刷新就按新阈值判断。
        ///
        /// ⚠️ 阈值要大于传感器的上报周期，否则设备会被一直误判为离线
        /// （例如上报周期 300 秒，阈值却设 120 秒 —— 永远不会显示在线）。
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult SetOfflineSeconds(int offlineSeconds)
        {
            if (offlineSeconds < 1) offlineSeconds = 1;
            if (offlineSeconds > 86400) offlineSeconds = 86400;   // 上限一天，防手抖

            try
            {
                AppConfig.Set("OfflineSeconds", offlineSeconds.ToString());

                FileLogger.Info(string.Format("修改离线判定阈值为 {0} 秒 by {1}",
                    offlineSeconds, CurrentLoginName));

                TempData["Message"] = string.Format(
                    "离线判定阈值已设为 {0} 秒，已立即生效（看板下次刷新即按新阈值判断在线/离线）", offlineSeconds);
            }
            catch (Exception ex)
            {
                FileLogger.Error("修改离线判定阈值失败，值=" + offlineSeconds, ex);
                TempData["Message"] = "保存失败：" + ex.Message;
            }

            return RedirectToAction("Index");
        }
    }
}
