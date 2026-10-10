using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Mvc;
using System.Web.Script.Serialization;
using WsdWeb.DAL;
using WsdWeb.Utilities;

namespace WsdWeb.Controllers
{
    /// <summary>
    /// 传感器数据上报接口
    /// POST /BoxData
    /// 请求体: [{"BN":"1","DT":"3","V":28.7},{"BN":"1","DT":"4","V":43.3}]
    /// 只收温湿度: DT=3 温度, DT=4 湿度, 其余指标忽略
    /// 成功返回 "0x00"，失败返回 "0xFF" (与旧协议保持一致，传感器端依赖该约定)
    /// </summary>
    public class BoxDataController : Controller
    {
        private static readonly WsdDAL Dal = new WsdDAL();

        /// <summary>单包报文长度上限，防止异常客户端用超大 body 占满内存</summary>
        private const int MaxPayloadChars = 1024 * 1024;

        [HttpPost]
        public ActionResult Index()
        {
            var payload = string.Empty;

            try
            {
                using (var reader = new StreamReader(Request.InputStream, Encoding.UTF8))
                {
                    payload = reader.ReadToEnd();
                }

                if (string.IsNullOrWhiteSpace(payload))
                    return Content("0x00");

                if (payload.Length > MaxPayloadChars)
                {
                    FileLogger.Warn("上报报文超过长度上限被拒绝，长度=" + payload.Length);
                    return Content("0xFF");
                }

                var items = new JavaScriptSerializer().Deserialize<List<SensorItem>>(payload);
                if (items != null && items.Count > 0)
                {
                    Dal.SaveSensorData(items, DateTime.Now);

                    // 每次上报顺带检查一次"历史数据是否超期需要清理"。
                    // 传感器 7×24 上报，所以这个检查必然会被执行到 —— 这正是自动清理
                    // 不依赖定时器（会被应用池回收干掉）的原因。
                    // 单独兜一层异常：清理出任何问题都不能让传感器收到失败码 0xFF。
                    try
                    {
                        AutoPurge.TryRun();
                    }
                    catch (Exception purgeEx)
                    {
                        FileLogger.Error("自动清理触发失败（不影响本次上报）", purgeEx);
                    }
                }
            }
            catch (Exception ex)
            {
                // 任何异常都按协议返回失败码, 避免传感器端因解析响应出错而卡死。
                // 同时写日志：否则现场"数据偶尔丢失"这类问题完全无法定位。
                FileLogger.Error("传感器上报处理失败，报文片段=" + Truncate(payload, 200), ex);
                return Content("0xFF");
            }

            return Content("0x00");
        }

        private static string Truncate(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Length <= maxLength ? text : text.Substring(0, maxLength) + "...";
        }
    }
}
