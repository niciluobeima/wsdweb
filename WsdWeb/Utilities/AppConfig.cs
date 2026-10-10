using System;
using System.Collections.Generic;
using System.Configuration;
using WsdWeb.DAL;

namespace WsdWeb.Utilities
{
    /// <summary>
    /// 运行参数的统一读写（带进程内缓存）。
    ///
    /// 取值优先级：数据库 dbo.SysConfig → Web.config 的 appSettings → 代码里的默认值。
    /// 这样「界面上能改的参数」都存库，改完调 Set() 立即生效（缓存失效）；
    /// 库里没有该项时又能退回配置文件，不会因为少配一项就出问题。
    ///
    /// 目前管理的参数：
    ///   SaveIntervalSeconds  历史数据保存间隔（秒），0 = 每包都存
    ///   AutoPurgeKeepDays    自动清理保留天数，0 = 关闭
    ///   OfflineSeconds       设备在线/离线判定阈值（秒）
    /// </summary>
    public static class AppConfig
    {
        private static readonly object Gate = new object();

        /// <summary>缓存：key → 数据库里的值（null 表示库里没有，需走回退）</summary>
        private static readonly Dictionary<string, string> Cache = new Dictionary<string, string>();

        /// <summary>
        /// 读一个运行参数。优先数据库 SysConfig，读不到回退 appSettings，最后用 defaultValue。
        /// </summary>
        public static string Get(string key, string appSettingsKey = null, string defaultValue = null)
        {
            lock (Gate)
            {
                string hit;
                if (Cache.TryGetValue(key, out hit))
                    return hit ?? defaultValue;
            }

            string raw = null;
            try
            {
                raw = new WsdDAL().GetConfig(key);
            }
            catch
            {
                // 读库失败（库没建好 / 连不上）就退回配置文件，
                // 绝不能因为读配置失败把上报等业务搞挂
            }

            if (string.IsNullOrWhiteSpace(raw) && !string.IsNullOrEmpty(appSettingsKey))
                raw = ConfigurationManager.AppSettings[appSettingsKey];
            if (string.IsNullOrWhiteSpace(raw)) raw = null;

            lock (Gate) { Cache[key] = raw; }
            return raw ?? defaultValue;
        }

        /// <summary>读整数参数；缺失或非法时返回 defaultValue</summary>
        public static int GetInt(string key, string appSettingsKey, int defaultValue)
        {
            var raw = Get(key, appSettingsKey, null);
            int v;
            return (raw != null && int.TryParse(raw, out v)) ? v : defaultValue;
        }

        /// <summary>
        /// 写一个运行参数（UPSERT 到 SysConfig）并使缓存失效。
        /// 界面上改完立即生效 —— 不用改配置文件，也不用重启应用程序池。
        /// </summary>
        public static void Set(string key, string value)
        {
            new WsdDAL().SetConfig(key, value);
            Invalidate(key);
        }

        /// <summary>让某个参数的缓存失效（下次读取会重新查库）</summary>
        public static void Invalidate(string key)
        {
            lock (Gate) { Cache.Remove(key); }
        }
    }
}
