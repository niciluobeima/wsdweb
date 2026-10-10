using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Web.Mvc;
using WsdWeb.DAL;
using WsdWeb.Utilities;

namespace WsdWeb.Controllers
{
    /// <summary>
    /// 历史数据查询: 按设备 + 时间范围查询, 返回曲线图所需数据, 并支持导出 CSV。
    /// </summary>
    [Authorize]
    public class HistoryController : BaseController
    {
        /// <summary>单次查询/导出的最大行数。传感器 7×24 上报，不设上限会把内存拖爆。</summary>
        private const int MaxRows = 10000;

        /// <summary>未指定时间范围时的默认跨度</summary>
        private const int DefaultRangeHours = 24;

        // GET: /History
        public ActionResult Index(int? deviceNumber, string start, string end)
        {
            var devices = Dal.GetDevices(null);
            ViewBag.Devices = devices;

            int dn = deviceNumber ?? (devices.Count > 0 ? devices[0].DeviceNumber : 0);
            ViewBag.DeviceNumber = dn;

            DateTime s, e;
            ParseRange(start, end, out s, out e);

            ViewBag.Start = ToInputValue(s);
            ViewBag.End = ToInputValue(e);
            ViewBag.HasQuery = deviceNumber.HasValue;
            ViewBag.MaxRows = MaxRows;

            List<HistoryItem> data;
            try
            {
                data = Dal.GetHistory(dn, s, e, MaxRows);
            }
            catch (Exception ex)
            {
                FileLogger.Error(string.Format("历史数据查询失败 设备={0} {1:yyyy-MM-dd HH:mm}~{2:yyyy-MM-dd HH:mm}", dn, s, e), ex);
                ViewBag.Error = "查询失败：" + ex.Message;
                data = new List<HistoryItem>();
            }

            // 命中上限说明结果被截断，必须明确告知，否则用户会误以为数据只有这些
            ViewBag.Truncated = data.Count >= MaxRows;

            return View(data);
        }

        // GET: /History/Data?deviceNumber=1&start=...&end=...  (曲线图 AJAX 取数)
        [HttpGet]
        public ActionResult Data(int deviceNumber, string start, string end)
        {
            DateTime s, e;
            ParseRange(start, end, out s, out e);

            var data = Dal.GetHistory(deviceNumber, s, e, MaxRows)
                .Select(x => new
                {
                    t = x.AddedDate.ToString("yyyy-MM-dd HH:mm:ss"),
                    // 与页面/接口保持一致：统一 1 位小数
                    temp = x.Temperature.HasValue ? Math.Round(x.Temperature.Value, 1) : (decimal?)null,
                    humi = x.Humidity.HasValue ? Math.Round(x.Humidity.Value, 1) : (decimal?)null
                });

            return Json(data, JsonRequestBehavior.AllowGet);
        }

        // GET: /History/Export?deviceNumber=1&start=...&end=...
        [HttpGet]
        public ActionResult Export(int deviceNumber, string start, string end)
        {
            DateTime s, e;
            ParseRange(start, end, out s, out e);

            List<HistoryItem> data;
            try
            {
                data = Dal.GetHistory(deviceNumber, s, e, MaxRows);
            }
            catch (Exception ex)
            {
                FileLogger.Error("导出历史数据失败, 设备=" + deviceNumber, ex);
                return new HttpStatusCodeResult(500, "导出失败：" + ex.Message);
            }

            var device = Dal.GetDevice(deviceNumber);
            var deviceName = device != null && !string.IsNullOrEmpty(device.DeviceName)
                ? device.DeviceName
                : "设备" + deviceNumber;

            var sb = new StringBuilder();
            sb.AppendLine("时间,温度(℃),湿度(%RH)");

            foreach (var h in data)
            {
                sb.Append(h.AddedDate.ToString("yyyy-MM-dd HH:mm:ss")).Append(',')
                  .Append(h.Temperature.HasValue ? h.Temperature.Value.ToString("0.0", CultureInfo.InvariantCulture) : string.Empty)
                  .Append(',')
                  .Append(h.Humidity.HasValue ? h.Humidity.Value.ToString("0.0", CultureInfo.InvariantCulture) : string.Empty)
                  .Append("\r\n");
            }

            // 中文 Excel/WPS 双击打开时按 ANSI(GBK) 解析，所以直接输出 GBK，
            // 表头中文与时间列双击即正常，无需导入操作（详见 CsvHelper 注释）。
            var bytes = CsvHelper.ToGbk(sb.ToString());
            var fileName = string.Format("{0}_{1:yyyyMMddHHmm}_{2:yyyyMMddHHmm}.csv",
                SanitizeFileName(deviceName), s, e);

            FileLogger.Info(string.Format("导出历史数据 设备={0} 行数={1} by {2}", deviceNumber, data.Count, CurrentLoginName));

            return File(bytes, "text/csv", fileName);
        }

        /// <summary>
        /// 解析查询时间。datetime-local 提交的是 2026-09-20T17:42，
        /// 先按当前区域解析，失败再按固定区域兜底，避免区域设置差异导致解析不到。
        /// </summary>
        private static void ParseRange(string start, string end, out DateTime s, out DateTime e)
        {
            if (!TryParseLocal(start, out s))
                s = DateTime.Now.AddHours(-DefaultRangeHours);

            if (!TryParseLocal(end, out e))
                e = DateTime.Now;

            if (s > e)
            {
                var t = s;
                s = e;
                e = t;
            }
        }

        private static bool TryParseLocal(string text, out DateTime value)
        {
            value = default(DateTime);
            if (string.IsNullOrWhiteSpace(text)) return false;

            return DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out value)
                || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        }

        private static string ToInputValue(DateTime value)
        {
            return value.ToString("yyyy-MM-ddTHH:mm");
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "device";

            var invalid = System.IO.Path.GetInvalidFileNameChars();
            var chars = name.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0) chars[i] = '_';
            }
            return new string(chars);
        }
    }
}
