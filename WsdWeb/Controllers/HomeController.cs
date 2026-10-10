using System;
using System.Linq;
using System.Web.Mvc;
using WsdWeb.DAL;
using WsdWeb.Utilities;

namespace WsdWeb.Controllers
{
    /// <summary>
    /// 实时看板：GET / 显示看板页面，
    /// GET /Home/GetRealtime 返回实时温湿度 JSON。
    /// </summary>
    [Authorize]
    public class HomeController : BaseController
    {
        /// <summary>在线判定默认值（秒），可由 Web.config 的 OfflineSeconds 覆盖</summary>
        private const int DefaultOfflineSeconds = 120;

        public ActionResult Index()
        {
            return View();
        }

        /// <summary>
        /// 看板轮询接口
        /// 返回: [{deviceNumber, deviceName, temperature, humidity, lastUpdate, isOnline, location}]
        /// 在线判定: 距最后一次上报超过 OfflineSeconds(默认120秒) 判离线
        /// </summary>
        [HttpGet]
        public ActionResult GetRealtime()
        {
            // 离线判定阈值（秒）：可在「系统维护」页直接改，改完立即生效。
            // 取值优先级：数据库 SysConfig.OfflineSeconds → Web.config → 默认 120 秒。
            // 兜底：配置成 0/负数会导致"永远离线"，这里退回默认值。
            var offlineSeconds = AppConfig.GetInt("OfflineSeconds", "OfflineSeconds", DefaultOfflineSeconds);
            if (offlineSeconds <= 0) offlineSeconds = DefaultOfflineSeconds;

            try
            {
                var now = DateTime.Now;
                var result = Dal.GetRealtime().Select(i => new
                {
                    deviceNumber = i.DeviceNumber,
                    deviceName = i.DeviceName,
                    // 数据库列是 decimal(10,2)，直接序列化会输出 "25.20"；
                    // 统一四舍五入到 1 位，保证接口与页面处处都是 "25.2" 这种一位小数。
                    temperature = i.Temperature.HasValue ? Math.Round(i.Temperature.Value, 1) : (decimal?)null,
                    humidity = i.Humidity.HasValue ? Math.Round(i.Humidity.Value, 1) : (decimal?)null,
                    lastUpdate = i.LastUpdateDate.HasValue ? i.LastUpdateDate.Value.ToString("yyyy-MM-dd HH:mm:ss") : "",
                    isOnline = i.LastUpdateDate.HasValue && (now - i.LastUpdateDate.Value).TotalSeconds <= offlineSeconds,
                    location = i.Location
                }).ToList();

                return Json(result, JsonRequestBehavior.AllowGet);
            }
            catch (Exception ex)
            {
                // 返回 500 而不是空数组：前端才能明确显示"数据获取失败"，
                // 否则数据库故障会被误显示成"暂无设备数据"，把排查方向带偏。
                FileLogger.Error("读取实时数据失败", ex);
                Response.TrySkipIisCustomErrors = true;
                Response.StatusCode = 500;
                return Json(new { error = "读取实时数据失败" }, JsonRequestBehavior.AllowGet);
            }
        }
    }
}
