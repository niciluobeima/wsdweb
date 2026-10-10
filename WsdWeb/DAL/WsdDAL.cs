using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using WsdWeb.Utilities;

namespace WsdWeb.DAL
{
    /// <summary>
    /// 传感器上报的单条数据 {"BN":"1","DT":"3","V":28.7}
    /// </summary>
    public class SensorItem
    {
        public string BN { get; set; }
        public string DT { get; set; }
        public decimal? V { get; set; }
    }

    /// <summary>
    /// 看板实时数据行
    /// </summary>
    public class RealtimeItem
    {
        public int DeviceNumber { get; set; }
        public string DeviceName { get; set; }
        public decimal? Temperature { get; set; }
        public decimal? Humidity { get; set; }
        public DateTime? LastUpdateDate { get; set; }

        // 安装位置
        public string Location { get; set; }

        // 温湿度上下限（由硬件设置，软件不做配置），来自 Device 表
        public decimal? TempUpper { get; set; }
        public decimal? TempLower { get; set; }
        public decimal? HumiUpper { get; set; }
        public decimal? HumiLower { get; set; }
    }

    /// <summary>
    /// 登录用户
    /// </summary>
    public class UserModel
    {
        public int Id { get; set; }
        public string UserName { get; set; }
        public string PasswordHash { get; set; }
        public string RealName { get; set; }
        public int RoleId { get; set; }
        public string RoleName { get; set; }
        public bool IsEnabled { get; set; }

        // 以下字段老库可能没有对应列，读取时按列名安全取值，缺列返回默认值
        public string Phone { get; set; }
        public string Email { get; set; }
        public DateTime? LastLoginTime { get; set; }
        public DateTime? CreateTime { get; set; }
    }

    /// <summary>
    /// 设备
    /// </summary>
    public class DeviceModel
    {
        public int Id { get; set; }
        public int DeviceNumber { get; set; }
        public string DeviceName { get; set; }
        public string Location { get; set; }
        public decimal? TempUpper { get; set; }
        public decimal? TempLower { get; set; }
        public decimal? HumiUpper { get; set; }
        public decimal? HumiLower { get; set; }
        public bool IsEnabled { get; set; }
    }

    /// <summary>
    /// 历史数据点
    /// </summary>
    public class HistoryItem
    {
        public DateTime AddedDate { get; set; }
        public decimal? Temperature { get; set; }
        public decimal? Humidity { get; set; }
    }

    /// <summary>
    /// 角色
    /// </summary>
    public class RoleModel
    {
        public int Id { get; set; }
        public string RoleName { get; set; }
    }

    /// <summary>
    /// 表行数统计（维护页展示）
    /// </summary>
    public class TableStat
    {
        public string TableName { get; set; }
        public long Rows { get; set; }
    }

    /// <summary>
    /// 历史数据分页行（宽表：一行同时含温度与湿度）
    /// </summary>
    public class HistoryRow
    {
        public long Id { get; set; }
        public int DeviceNumber { get; set; }
        public string DeviceName { get; set; }
        public decimal? Temperature { get; set; }
        public decimal? Humidity { get; set; }
        public DateTime AddedDate { get; set; }
    }

    /// <summary>
    /// 温湿度数据访问层（ADO.NET 直连 WsdDb）
    /// </summary>
    public class WsdDAL
    {
        private static readonly string ConnStr =
            ConfigurationManager.ConnectionStrings["WsdDb"].ConnectionString;

        // ---- 历史数据按间隔采样保存（节流） ----
        // 记录每台设备「上次写历史表」的时间。上报很频繁时不必每包都写 DeviceData，
        // 按 SaveIntervalSeconds 采样写一次即可，避免历史表被刷爆。
        // 应用池回收后此缓存会重置（无妨：回收后首次上报又会写一条历史）。
        private static readonly object HistGate = new object();
        private static readonly Dictionary<int, DateTime> LastHistoryWrite = new Dictionary<int, DateTime>();

        /// <summary>
        /// 保存一批传感器数据：
        /// 自动注册未知设备号 → 写入历史表 → 更新实时表
        /// </summary>
        public void SaveSensorData(List<SensorItem> items, DateTime now)
        {
            // 只收温湿度：DT=3 温度，DT=4 湿度
            var byDevice = new Dictionary<int, Tuple<decimal?, decimal?>>();
            foreach (var item in items)
            {
                int bn;
                if (!int.TryParse(item.BN, out bn)) continue;
                int dt;
                if (!int.TryParse(item.DT, out dt)) continue;

                Tuple<decimal?, decimal?> cur;
                if (!byDevice.TryGetValue(bn, out cur))
                    cur = Tuple.Create<decimal?, decimal?>(null, null);

                if (dt == 3) cur = Tuple.Create(item.V, cur.Item2);
                else if (dt == 4) cur = Tuple.Create(cur.Item1, item.V);
                else continue; // 其他指标类型直接忽略

                byDevice[bn] = cur;
            }

            if (byDevice.Count == 0) return;

            var saveIntervalSeconds = GetSaveIntervalSeconds();

            using (var conn = new SqlConnection(ConnStr))
            {
                conn.Open();
                using (var tx = conn.BeginTransaction())
                {
                    try
                    {
                        foreach (var kv in byDevice)
                        {
                            int bn = kv.Key;
                            decimal? temp = kv.Value.Item1;
                            decimal? humi = kv.Value.Item2;

                            // 1. 设备不存在则自动注册
                            EnsureDevice(conn, tx, bn);

                            // 2. 写入历史数据（按间隔采样，不必每包都写）
                            if (ShouldSaveHistory(bn, now, saveIntervalSeconds))
                                InsertHistory(conn, tx, bn, temp, humi, now);

                            // 3. 更新实时表
                            UpsertRealtime(conn, tx, bn, temp, humi, now);

                        }
                        tx.Commit();

                    }
                    catch
                    {
                        tx.Rollback();
                        throw;
                    }
                }
            }
        }

        /// <summary>
        /// 历史数据保存间隔（秒）：0 或负数表示每包上报都保存（不节流）。
        /// 取值交给 AppConfig（数据库 SysConfig.SaveIntervalSeconds → Web.config → 默认 0，带缓存），
        /// 所以系统维护页上改完立即生效，不需要重启应用池。
        /// </summary>
        public int GetSaveIntervalSeconds()
        {
            return AppConfig.GetInt("SaveIntervalSeconds", "SaveIntervalSeconds", 0);
        }

        /// <summary>读一个配置项，不存在返回 null</summary>
        public string GetConfig(string key)
        {
            const string sql = "SELECT ConfigValue FROM dbo.SysConfig WHERE ConfigKey = @k";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@k", SqlDbType.NVarChar, 50).Value = key;
                conn.Open();
                var o = cmd.ExecuteScalar();
                return (o == null || o == DBNull.Value) ? null : Convert.ToString(o);
            }
        }

        /// <summary>
        /// 写一个配置项（已存在则更新）。
        /// 注意：缓存失效由 AppConfig.Set() 负责 —— 界面改配置请走 AppConfig.Set，
        /// 直接调本方法不会刷新 AppConfig 的缓存。
        /// </summary>
        public void SetConfig(string key, string value)
        {
            const string sql = @"
MERGE dbo.SysConfig AS t
USING (SELECT @k AS ConfigKey, @v AS ConfigValue) AS s
   ON t.ConfigKey = s.ConfigKey
WHEN MATCHED THEN UPDATE SET ConfigValue = s.ConfigValue
WHEN NOT MATCHED THEN INSERT (ConfigKey, ConfigValue) VALUES (s.ConfigKey, s.ConfigValue);";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@k", SqlDbType.NVarChar, 50).Value = key;
                cmd.Parameters.Add("@v", SqlDbType.NVarChar, 200).Value =
                    string.IsNullOrEmpty(value) ? (object)DBNull.Value : value;
                conn.Open();
                cmd.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 判断这台设备本次是否该写历史表。
        /// 距该设备上次写历史超过 saveIntervalSeconds 才写；小于等于 0 时恒为 true（不节流）。
        /// </summary>
        private static bool ShouldSaveHistory(int deviceNumber, DateTime now, int saveIntervalSeconds)
        {
            if (saveIntervalSeconds <= 0) return true;

            lock (HistGate)
            {
                DateTime last;
                if (LastHistoryWrite.TryGetValue(deviceNumber, out last)
                    && (now - last).TotalSeconds < saveIntervalSeconds)
                {
                    return false;
                }
                LastHistoryWrite[deviceNumber] = now;
                return true;
            }
        }

        /// <summary>
        /// 获取看板实时数据（全部启用设备 + 最新温湿度）
        /// </summary>
        public List<RealtimeItem> GetRealtime()
        {
            var list = new List<RealtimeItem>();
            const string sql = @"
SELECT d.DeviceNumber, d.DeviceName, r.Temperature, r.Humidity, r.LastUpdateDate,
       d.Location, d.TempUpper, d.TempLower, d.HumiUpper, d.HumiLower
FROM dbo.Device d
LEFT JOIN dbo.DeviceRealtime r ON r.DeviceNumber = d.DeviceNumber
WHERE d.IsEnabled = 1
ORDER BY d.DeviceNumber";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                conn.Open();
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(new RealtimeItem
                        {
                            DeviceNumber = reader.GetInt32(0),
                            DeviceName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                            Temperature = reader.IsDBNull(2) ? (decimal?)null : reader.GetDecimal(2),
                            Humidity = reader.IsDBNull(3) ? (decimal?)null : reader.GetDecimal(3),
                            LastUpdateDate = reader.IsDBNull(4) ? (DateTime?)null : reader.GetDateTime(4),
                            Location = reader.IsDBNull(5) ? "" : reader.GetString(5),
                            TempUpper = reader.IsDBNull(6) ? (decimal?)null : reader.GetDecimal(6),
                            TempLower = reader.IsDBNull(7) ? (decimal?)null : reader.GetDecimal(7),
                            HumiUpper = reader.IsDBNull(8) ? (decimal?)null : reader.GetDecimal(8),
                            HumiLower = reader.IsDBNull(9) ? (decimal?)null : reader.GetDecimal(9)
                        });
                    }
                }
            }
            return list;
        }

        /// <summary>
        /// 单设备最近 N 小时的曲线数据（时间正序）
        /// </summary>
        public List<HistoryItem> GetRealtimeTrend(int deviceNumber, int hours, int maxRows = 2000)
        {
            if (maxRows <= 0) maxRows = 2000;
            if (hours <= 0) hours = 24;

            var list = new List<HistoryItem>();
            const string sql = @"
SELECT TOP (@max) AddedDate, Temperature, Humidity
FROM dbo.DeviceData
WHERE DeviceNumber = @bn AND AddedDate >= DATEADD(HOUR, -@h, GETDATE())
ORDER BY AddedDate DESC";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@max", SqlDbType.Int).Value = maxRows;
                cmd.Parameters.Add("@bn", SqlDbType.Int).Value = deviceNumber;
                cmd.Parameters.Add("@h", SqlDbType.Int).Value = hours;
                conn.Open();
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(new HistoryItem
                        {
                            AddedDate = reader.GetDateTime(0),
                            Temperature = reader.IsDBNull(1) ? (decimal?)null : reader.GetDecimal(1),
                            Humidity = reader.IsDBNull(2) ? (decimal?)null : reader.GetDecimal(2)
                        });
                    }
                }
            }
            list.Reverse();
            return list;
        }

        /// <summary>
        /// 历史数据分页查询（前端表格用）。返回当页行，total 为符合条件的总行数。
        /// source 参数保留给"模拟数据/设备上报"区分，当前库中统一视为设备上报。
        /// </summary>
        public List<HistoryRow> GetHistoryPaged(int? deviceNumber, DateTime? start, DateTime? end,
            int pageNum, int pageSize, out int total)
        {
            if (pageNum < 1) pageNum = 1;
            if (pageSize < 1) pageSize = 20;
            if (pageSize > 200) pageSize = 200;

            var list = new List<HistoryRow>();
            total = 0;

            var where = " WHERE 1=1";
            if (deviceNumber.HasValue) where += " AND dd.DeviceNumber = @bn";
            if (start.HasValue) where += " AND dd.AddedDate >= @s";
            if (end.HasValue) where += " AND dd.AddedDate <= @e";

            var countSql = "SELECT COUNT(*) FROM dbo.DeviceData dd" + where;

            var pageSql = @"
SELECT dd.Id, dd.DeviceNumber, d.DeviceName, dd.Temperature, dd.Humidity, dd.AddedDate
FROM dbo.DeviceData dd
LEFT JOIN dbo.Device d ON d.DeviceNumber = dd.DeviceNumber"
                + where + @"
ORDER BY dd.AddedDate DESC
OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";

            using (var conn = new SqlConnection(ConnStr))
            {
                conn.Open();

                using (var cmd = new SqlCommand(countSql, conn))
                {
                    AddHistoryParams(cmd, deviceNumber, start, end);
                    total = Convert.ToInt32(cmd.ExecuteScalar());
                }

                using (var cmd = new SqlCommand(pageSql, conn))
                {
                    AddHistoryParams(cmd, deviceNumber, start, end);
                    cmd.Parameters.Add("@skip", SqlDbType.Int).Value = (pageNum - 1) * pageSize;
                    cmd.Parameters.Add("@take", SqlDbType.Int).Value = pageSize;
                    cmd.CommandTimeout = 120;
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            list.Add(new HistoryRow
                            {
                                Id = reader.GetInt64(0),
                                DeviceNumber = reader.GetInt32(1),
                                DeviceName = reader.IsDBNull(2) ? "" : reader.GetString(2),
                                Temperature = reader.IsDBNull(3) ? (decimal?)null : reader.GetDecimal(3),
                                Humidity = reader.IsDBNull(4) ? (decimal?)null : reader.GetDecimal(4),
                                AddedDate = reader.GetDateTime(5)
                            });
                        }
                    }
                }
            }
            return list;
        }

        private static void AddHistoryParams(SqlCommand cmd, int? deviceNumber, DateTime? start, DateTime? end)
        {
            if (deviceNumber.HasValue) cmd.Parameters.Add("@bn", SqlDbType.Int).Value = deviceNumber.Value;
            if (start.HasValue) cmd.Parameters.Add("@s", SqlDbType.DateTime).Value = start.Value;
            if (end.HasValue) cmd.Parameters.Add("@e", SqlDbType.DateTime).Value = end.Value;
        }

        /// <summary>
        /// 用户分页查询
        /// </summary>
        public List<UserModel> GetUsersPaged(string userName, string realName, int? enabled,
            int pageNum, int pageSize, out int total)
        {
            if (pageNum < 1) pageNum = 1;
            if (pageSize < 1) pageSize = 10;
            if (pageSize > 200) pageSize = 200;

            var list = new List<UserModel>();
            total = 0;

            var where = " WHERE 1=1";
            if (!string.IsNullOrWhiteSpace(userName)) where += " AND u.UserName LIKE @un";
            if (!string.IsNullOrWhiteSpace(realName)) where += " AND u.RealName LIKE @rn";
            if (enabled.HasValue) where += " AND u.IsEnabled = @en";

            var countSql = "SELECT COUNT(*) FROM dbo.Users u" + where;
            var pageSql = @"
SELECT u.Id, u.UserName, u.PasswordHash, u.RealName, u.RoleId, r.RoleName, u.IsEnabled,
       u.Phone, u.Email, u.LastLoginTime, u.CreateTime
FROM dbo.Users u
LEFT JOIN dbo.Roles r ON r.Id = u.RoleId"
                + where + @"
ORDER BY u.Id
OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";

            using (var conn = new SqlConnection(ConnStr))
            {
                conn.Open();

                using (var cmd = new SqlCommand(countSql, conn))
                {
                    AddUserParams(cmd, userName, realName, enabled);
                    total = Convert.ToInt32(cmd.ExecuteScalar());
                }

                using (var cmd = new SqlCommand(pageSql, conn))
                {
                    AddUserParams(cmd, userName, realName, enabled);
                    cmd.Parameters.Add("@skip", SqlDbType.Int).Value = (pageNum - 1) * pageSize;
                    cmd.Parameters.Add("@take", SqlDbType.Int).Value = pageSize;
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read()) list.Add(ReadUser(reader));
                    }
                }
            }
            return list;
        }

        private static void AddUserParams(SqlCommand cmd, string userName, string realName, int? enabled)
        {
            if (!string.IsNullOrWhiteSpace(userName))
                cmd.Parameters.Add("@un", SqlDbType.NVarChar, 50).Value = "%" + userName + "%";
            if (!string.IsNullOrWhiteSpace(realName))
                cmd.Parameters.Add("@rn", SqlDbType.NVarChar, 50).Value = "%" + realName + "%";
            if (enabled.HasValue) cmd.Parameters.Add("@en", SqlDbType.Bit).Value = enabled.Value == 1;
        }

        /// <summary>
        /// 记录最后登录时间；列为可选（老库升级前不存在时静默忽略）
        /// </summary>
        public void UpdateLastLoginTime(string userName)
        {
            try
            {
                const string sql = "UPDATE dbo.Users SET LastLoginTime = GETDATE() WHERE UserName = @name";
                using (var conn = new SqlConnection(ConnStr))
                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.Add("@name", SqlDbType.NVarChar, 50).Value = userName;
                    conn.Open();
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                // 老版本库没有 LastLoginTime 列，不应影响登录主流程
                FileLoggerSafe("记录最后登录时间失败: " + ex.Message);
            }
        }

        /// <summary>
        /// 更新个人资料（姓名 / 手机 / 邮箱）
        /// </summary>
        public void UpdateProfile(string userName, string realName, string phone, string email)
        {
            const string sql = @"
UPDATE dbo.Users SET RealName = @real, Phone = @phone, Email = @email
WHERE UserName = @name";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@name", SqlDbType.NVarChar, 50).Value = userName;
                cmd.Parameters.Add("@real", SqlDbType.NVarChar, 50).Value = (object)realName ?? DBNull.Value;
                cmd.Parameters.Add("@phone", SqlDbType.NVarChar, 20).Value = (object)phone ?? DBNull.Value;
                cmd.Parameters.Add("@email", SqlDbType.NVarChar, 100).Value = (object)email ?? DBNull.Value;
                conn.Open();
                cmd.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 按用户名取完整资料（个人中心 / getInfo 用）
        /// </summary>
        public UserModel GetProfileByUserName(string userName)
        {
            const string sql = @"
SELECT u.Id, u.UserName, u.PasswordHash, u.RealName, u.RoleId, r.RoleName, u.IsEnabled,
       u.Phone, u.Email, u.LastLoginTime, u.CreateTime
FROM dbo.Users u
LEFT JOIN dbo.Roles r ON r.Id = u.RoleId
WHERE u.UserName = @name";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@name", SqlDbType.NVarChar, 50).Value = userName;
                conn.Open();
                using (var reader = cmd.ExecuteReader())
                {
                    return reader.Read() ? ReadUser(reader) : null;
                }
            }
        }

        private static void FileLoggerSafe(string message)
        {
            try { WsdWeb.Utilities.FileLogger.Warn(message); }
            catch { /* 日志失败不能影响主流程 */ }
        }

        /// <summary>
        /// 按用户名取用户（登录用）
        /// </summary>
        public UserModel GetUserByUserName(string userName)
        {
            const string sql = @"
SELECT u.Id, u.UserName, u.PasswordHash, u.RealName, u.RoleId, r.RoleName, u.IsEnabled,
       u.Phone, u.Email, u.LastLoginTime, u.CreateTime
FROM dbo.Users u
LEFT JOIN dbo.Roles r ON r.Id = u.RoleId
WHERE u.UserName = @userName";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@userName", SqlDbType.NVarChar, 50).Value = userName;
                conn.Open();
                using (var reader = cmd.ExecuteReader())
                {
                    if (!reader.Read()) return null;
                    return ReadUser(reader);
                }
            }
        }

        /// <summary>
        /// 读取用户行。老库可能没有 Phone/Email/LastLoginTime/CreateTime 列，
        /// 这里按列名安全取值，缺列时给默认值而不是抛异常。
        /// </summary>
        private static UserModel ReadUser(SqlDataReader reader)
        {
            return new UserModel
            {
                Id = reader.GetInt32(0),
                UserName = reader.GetString(1),
                PasswordHash = reader.GetString(2),
                RealName = reader.IsDBNull(3) ? "" : reader.GetString(3),
                RoleId = reader.GetInt32(4),
                RoleName = reader.IsDBNull(5) ? "" : reader.GetString(5),
                IsEnabled = reader.GetBoolean(6),
                Phone = GetStringSafe(reader, "Phone"),
                Email = GetStringSafe(reader, "Email"),
                LastLoginTime = GetDateSafe(reader, "LastLoginTime"),
                CreateTime = GetDateSafe(reader, "CreateTime")
            };
        }

        private static string GetStringSafe(SqlDataReader reader, string column)
        {
            try
            {
                var i = reader.GetOrdinal(column);
                return reader.IsDBNull(i) ? "" : reader.GetValue(i).ToString();
            }
            catch { return ""; }
        }

        private static DateTime? GetDateSafe(SqlDataReader reader, string column)
        {
            try
            {
                var i = reader.GetOrdinal(column);
                if (reader.IsDBNull(i)) return null;
                return Convert.ToDateTime(reader.GetValue(i));
            }
            catch { return null; }
        }

        /// <summary>
        /// 设备列表（支持按名称/位置模糊搜索）
        /// </summary>
        public List<DeviceModel> GetDevices(string keyword)
        {
            var list = new List<DeviceModel>();
            var sql = @"
SELECT Id, DeviceNumber, DeviceName, Location, TempUpper, TempLower, HumiUpper, HumiLower, IsEnabled
FROM dbo.Device";
            if (!string.IsNullOrWhiteSpace(keyword))
                sql += " WHERE DeviceName LIKE @kw OR Location LIKE @kw OR CAST(DeviceNumber AS NVARCHAR(10)) LIKE @kw";
            sql += " ORDER BY DeviceNumber";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                if (!string.IsNullOrWhiteSpace(keyword))
                    cmd.Parameters.Add("@kw", SqlDbType.NVarChar, 50).Value = "%" + keyword + "%";
                conn.Open();
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(ReadDevice(reader));
                    }
                }
            }
            return list;
        }

        public DeviceModel GetDevice(int deviceNumber)
        {
            const string sql = @"
SELECT Id, DeviceNumber, DeviceName, Location, TempUpper, TempLower, HumiUpper, HumiLower, IsEnabled
FROM dbo.Device WHERE DeviceNumber = @bn";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@bn", SqlDbType.Int).Value = deviceNumber;
                conn.Open();
                using (var reader = cmd.ExecuteReader())
                {
                    return reader.Read() ? ReadDevice(reader) : null;
                }
            }
        }

        /// <summary>
        /// 新建或更新设备（按 DeviceNumber 判定）
        /// </summary>
        public void SaveDevice(DeviceModel m)
        {
            // 温湿度上下限由硬件设置，软件不再配置：
            // 更新设备时不改动 Device 表的阈值列（保留原有值），新建时阈值列留空。
            const string sql = @"
IF EXISTS (SELECT 1 FROM dbo.Device WHERE DeviceNumber = @bn)
    UPDATE dbo.Device
    SET DeviceName = @name, Location = @loc, IsEnabled = @en
    WHERE DeviceNumber = @bn
ELSE
    INSERT INTO dbo.Device (DeviceNumber, DeviceName, Location, IsEnabled)
    VALUES (@bn, @name, @loc, @en)";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@bn", SqlDbType.Int).Value = m.DeviceNumber;
                cmd.Parameters.Add("@name", SqlDbType.NVarChar, 50).Value = (object)m.DeviceName ?? DBNull.Value;
                cmd.Parameters.Add("@loc", SqlDbType.NVarChar, 100).Value = (object)m.Location ?? DBNull.Value;
                cmd.Parameters.Add("@en", SqlDbType.Bit).Value = m.IsEnabled;
                conn.Open();
                cmd.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 设备编号是否已存在
        /// </summary>
        public bool DeviceExists(int deviceNumber)
        {
            const string sql = "SELECT COUNT(*) FROM dbo.Device WHERE DeviceNumber = @bn";
            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@bn", SqlDbType.Int).Value = deviceNumber;
                conn.Open();
                return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
            }
        }

        /// <summary>
        /// 设备关联的历史数据条数（删除设备前提示用）
        /// </summary>
        public int GetDeviceHistoryCount(int deviceNumber)
        {
            const string sql = "SELECT COUNT(*) FROM dbo.DeviceData WHERE DeviceNumber = @bn";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@bn", SqlDbType.Int).Value = deviceNumber;
                conn.Open();
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }

        /// <summary>
        /// 删除设备，并在同一事务内级联清除其实时值与历史数据。
        /// 只删 Device 行会留下孤儿数据，设备编号被复用时旧数据会混进新设备。
        /// </summary>
        public void DeleteDevice(int deviceNumber)
        {
            using (var conn = new SqlConnection(ConnStr))
            {
                conn.Open();
                using (var tx = conn.BeginTransaction())
                {
                    try
                    {
                        ExecNonQuery(conn, tx, "DELETE FROM dbo.DeviceRealtime WHERE DeviceNumber = @bn", deviceNumber);
                        ExecNonQuery(conn, tx, "DELETE FROM dbo.DeviceData     WHERE DeviceNumber = @bn", deviceNumber);
                        ExecNonQuery(conn, tx, "DELETE FROM dbo.Device         WHERE DeviceNumber = @bn", deviceNumber);
                        tx.Commit();
                    }
                    catch
                    {
                        tx.Rollback();
                        throw;
                    }
                }
            }
        }

        private static void ExecNonQuery(SqlConnection conn, SqlTransaction tx, string sql, int deviceNumber)
        {
            using (var cmd = new SqlCommand(sql, conn, tx))
            {
                cmd.Parameters.Add("@bn", SqlDbType.Int).Value = deviceNumber;
                // 历史数据可能几十万行，放宽超时避免误判失败
                cmd.CommandTimeout = 300;
                cmd.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 历史数据查询（按设备 + 时间范围）。
        /// maxRows 为硬上限：传感器 7×24 上报，长时间跨度下的全量查询会把
        /// 内存和浏览器同时拖死，这里先按时间倒序取最新 maxRows 条再翻正。
        /// </summary>
        public List<HistoryItem> GetHistory(int deviceNumber, DateTime start, DateTime end, int maxRows = 10000)
        {
            if (maxRows <= 0) maxRows = 10000;

            var list = new List<HistoryItem>();
            const string sql = @"
SELECT TOP (@max) AddedDate, Temperature, Humidity
FROM dbo.DeviceData
WHERE DeviceNumber = @bn AND AddedDate BETWEEN @s AND @e
ORDER BY AddedDate DESC";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@max", SqlDbType.Int).Value = maxRows;
                cmd.Parameters.Add("@bn", SqlDbType.Int).Value = deviceNumber;
                cmd.Parameters.Add("@s", SqlDbType.DateTime).Value = start;
                cmd.Parameters.Add("@e", SqlDbType.DateTime).Value = end;
                cmd.CommandTimeout = 120;
                conn.Open();
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(new HistoryItem
                        {
                            AddedDate = reader.GetDateTime(0),
                            Temperature = reader.IsDBNull(1) ? (decimal?)null : reader.GetDecimal(1),
                            Humidity = reader.IsDBNull(2) ? (decimal?)null : reader.GetDecimal(2)
                        });
                    }
                }
            }

            // 前面是倒序取最新，这里还原成时间正序，方便直接画曲线
            list.Reverse();
            return list;
        }

        /// <summary>
        /// 历史表里最早一条数据的时间（表为空返回 null）。
        /// 自动清理靠它判断"是否已经存在超期数据"，无需额外记录上次清理时间：
        /// 只要最早数据比保留期还老，就说明该清了；清完之后最早数据自然回到保留期边界，
        /// 于是要再等一个保留期才会再次触发 —— 天然形成「每 N 天清一次」。
        /// </summary>
        public DateTime? GetEarliestHistoryDate()
        {
            // 走 IX_DeviceData_AddedDate 索引，代价极小
            const string sql = "SELECT MIN(AddedDate) FROM dbo.DeviceData";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                conn.Open();
                var result = cmd.ExecuteScalar();
                if (result == null || result == DBNull.Value) return null;
                return Convert.ToDateTime(result);
            }
        }

        /// <summary>
        /// 删除 N 天之前的历史数据（维护用），返回删除行数
        /// </summary>
        public int PurgeHistoryOlderThan(int days)
        {
            if (days < 1) days = 1;
            const string sql = "DELETE FROM dbo.DeviceData WHERE AddedDate < DATEADD(DAY, -@days, GETDATE())";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@days", SqlDbType.Int).Value = days;
                cmd.CommandTimeout = 600;
                conn.Open();
                return cmd.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 各表行数统计（维护页展示）
        /// </summary>
        public List<TableStat> GetTableStats()
        {
            const string sql = @"
SELECT N'设备总数',   COUNT(*) FROM dbo.Device
UNION ALL SELECT N'实时数据', COUNT(*) FROM dbo.DeviceRealtime
UNION ALL SELECT N'历史数据', COUNT(*) FROM dbo.DeviceData
UNION ALL SELECT N'用户数',   COUNT(*) FROM dbo.Users";

            var list = new List<TableStat>();
            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                conn.Open();
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(new TableStat
                        {
                            TableName = reader.GetString(0),
                            Rows = Convert.ToInt64(reader.GetValue(1))
                        });
                    }
                }
            }
            return list;
        }

        // ============ 用户管理 ============

        public List<UserModel> GetUsers()
        {
            const string sql = @"
SELECT u.Id, u.UserName, u.PasswordHash, u.RealName, u.RoleId, r.RoleName, u.IsEnabled
FROM dbo.Users u
LEFT JOIN dbo.Roles r ON r.Id = u.RoleId
ORDER BY u.Id";

            var list = new List<UserModel>();
            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                conn.Open();
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read()) list.Add(ReadUser(reader));
                }
            }
            return list;
        }

        public UserModel GetUserById(int id)
        {
            const string sql = @"
SELECT u.Id, u.UserName, u.PasswordHash, u.RealName, u.RoleId, r.RoleName, u.IsEnabled
FROM dbo.Users u
LEFT JOIN dbo.Roles r ON r.Id = u.RoleId
WHERE u.Id = @id";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@id", SqlDbType.Int).Value = id;
                conn.Open();
                using (var reader = cmd.ExecuteReader())
                {
                    return reader.Read() ? ReadUser(reader) : null;
                }
            }
        }

        public List<RoleModel> GetRoles()
        {
            const string sql = "SELECT Id, RoleName FROM dbo.Roles ORDER BY Id";
            var list = new List<RoleModel>();
            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                conn.Open();
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                        list.Add(new RoleModel { Id = reader.GetInt32(0), RoleName = reader.GetString(1) });
                }
            }
            return list;
        }

        public bool UserNameExists(string userName, int excludeId)
        {
            const string sql = "SELECT COUNT(*) FROM dbo.Users WHERE UserName = @name AND Id <> @id";
            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@name", SqlDbType.NVarChar, 50).Value = userName;
                cmd.Parameters.Add("@id", SqlDbType.Int).Value = excludeId;
                conn.Open();
                return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
            }
        }

        public void InsertUser(string userName, string passwordHash, string realName, int roleId, bool isEnabled)
        {
            const string sql = @"
INSERT INTO dbo.Users (UserName, PasswordHash, RealName, RoleId, IsEnabled)
VALUES (@name, @hash, @real, @role, @en)";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@name", SqlDbType.NVarChar, 50).Value = userName;
                cmd.Parameters.Add("@hash", SqlDbType.NVarChar, 128).Value = passwordHash;
                cmd.Parameters.Add("@real", SqlDbType.NVarChar, 50).Value = (object)realName ?? DBNull.Value;
                cmd.Parameters.Add("@role", SqlDbType.Int).Value = roleId;
                cmd.Parameters.Add("@en", SqlDbType.Bit).Value = isEnabled;
                conn.Open();
                cmd.ExecuteNonQuery();
            }
        }

        public void UpdateUser(int id, string realName, int roleId, bool isEnabled)
        {
            const string sql = @"
UPDATE dbo.Users
SET RealName = @real, RoleId = @role, IsEnabled = @en
WHERE Id = @id";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@id", SqlDbType.Int).Value = id;
                cmd.Parameters.Add("@real", SqlDbType.NVarChar, 50).Value = (object)realName ?? DBNull.Value;
                cmd.Parameters.Add("@role", SqlDbType.Int).Value = roleId;
                cmd.Parameters.Add("@en", SqlDbType.Bit).Value = isEnabled;
                conn.Open();
                cmd.ExecuteNonQuery();
            }
        }

        public void UpdatePassword(int id, string passwordHash)
        {
            const string sql = "UPDATE dbo.Users SET PasswordHash = @hash WHERE Id = @id";
            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@id", SqlDbType.Int).Value = id;
                cmd.Parameters.Add("@hash", SqlDbType.NVarChar, 128).Value = passwordHash;
                conn.Open();
                cmd.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 按用户名改密码（修改自己密码用，避免依赖 Id）
        /// </summary>
        public void UpdatePasswordByName(string userName, string passwordHash)
        {
            const string sql = "UPDATE dbo.Users SET PasswordHash = @hash WHERE UserName = @name";
            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@name", SqlDbType.NVarChar, 50).Value = userName;
                cmd.Parameters.Add("@hash", SqlDbType.NVarChar, 128).Value = passwordHash;
                conn.Open();
                cmd.ExecuteNonQuery();
            }
        }

        public void DeleteUser(int id)
        {
            const string sql = "DELETE FROM dbo.Users WHERE Id = @id";
            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@id", SqlDbType.Int).Value = id;
                conn.Open();
                cmd.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 除指定用户外，还有几个启用状态的管理员（防止删掉/停用最后一个管理员）
        /// </summary>
        public int CountOtherEnabledAdmins(int userId)
        {
            const string sql = @"
SELECT COUNT(*) FROM dbo.Users
WHERE RoleId = 1 AND IsEnabled = 1 AND Id <> @id";

            using (var conn = new SqlConnection(ConnStr))
            using (var cmd = new SqlCommand(sql, conn))
            {
                cmd.Parameters.Add("@id", SqlDbType.Int).Value = userId;
                conn.Open();
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }

        // ============ 内部辅助 ============

        private static DeviceModel ReadDevice(SqlDataReader reader)
        {
            return new DeviceModel
            {
                Id = reader.GetInt32(0),
                DeviceNumber = reader.GetInt32(1),
                DeviceName = reader.IsDBNull(2) ? "" : reader.GetString(2),
                Location = reader.IsDBNull(3) ? "" : reader.GetString(3),
                TempUpper = reader.IsDBNull(4) ? (decimal?)null : reader.GetDecimal(4),
                TempLower = reader.IsDBNull(5) ? (decimal?)null : reader.GetDecimal(5),
                HumiUpper = reader.IsDBNull(6) ? (decimal?)null : reader.GetDecimal(6),
                HumiLower = reader.IsDBNull(7) ? (decimal?)null : reader.GetDecimal(7),
                IsEnabled = reader.GetBoolean(8)
            };
        }

        private static void EnsureDevice(SqlConnection conn, SqlTransaction tx, int bn)
        {
            const string sql = @"
IF NOT EXISTS (SELECT 1 FROM dbo.Device WHERE DeviceNumber = @bn)
    INSERT INTO dbo.Device (DeviceNumber, DeviceName, IsEnabled)
    VALUES (@bn, N'监测点' + CAST(@bn AS NVARCHAR(10)), 1)";

            using (var cmd = new SqlCommand(sql, conn, tx))
            {
                cmd.Parameters.Add("@bn", SqlDbType.Int).Value = bn;
                cmd.ExecuteNonQuery();
            }
        }

        private static void InsertHistory(SqlConnection conn, SqlTransaction tx, int bn, decimal? temp, decimal? humi, DateTime now)
        {
            const string sql = @"
INSERT INTO dbo.DeviceData (DeviceNumber, Temperature, Humidity, AddedDate)
VALUES (@bn, @temp, @humi, @now)";

            using (var cmd = new SqlCommand(sql, conn, tx))
            {
                cmd.Parameters.Add("@bn", SqlDbType.Int).Value = bn;
                cmd.Parameters.Add("@temp", SqlDbType.Decimal).Value = (object)temp ?? DBNull.Value;
                cmd.Parameters.Add("@humi", SqlDbType.Decimal).Value = (object)humi ?? DBNull.Value;
                cmd.Parameters.Add("@now", SqlDbType.DateTime).Value = now;
                cmd.ExecuteNonQuery();
            }
        }

        private static void UpsertRealtime(SqlConnection conn, SqlTransaction tx, int bn, decimal? temp, decimal? humi, DateTime now)
        {
            const string sql = @"
IF EXISTS (SELECT 1 FROM dbo.DeviceRealtime WHERE DeviceNumber = @bn)
    UPDATE dbo.DeviceRealtime
    SET Temperature = @temp, Humidity = @humi, LastUpdateDate = @now
    WHERE DeviceNumber = @bn
ELSE
    INSERT INTO dbo.DeviceRealtime (DeviceNumber, Temperature, Humidity, LastUpdateDate)
    VALUES (@bn, @temp, @humi, @now)";

            using (var cmd = new SqlCommand(sql, conn, tx))
            {
                cmd.Parameters.Add("@bn", SqlDbType.Int).Value = bn;
                cmd.Parameters.Add("@temp", SqlDbType.Decimal).Value = (object)temp ?? DBNull.Value;
                cmd.Parameters.Add("@humi", SqlDbType.Decimal).Value = (object)humi ?? DBNull.Value;
                cmd.Parameters.Add("@now", SqlDbType.DateTime).Value = now;
                cmd.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 数据库连通性检查（页面诊断用）
        /// </summary>
        public bool TestConnection(out string error)
        {
            error = "";
            try
            {
                using (var conn = new SqlConnection(ConnStr))
                {
                    conn.Open();
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 启动时补齐新版本新增的列（幂等）。
        ///
        /// 前端用户管理/个人中心需要 Phone / Email / LastLoginTime 三列，
        /// 老库执行过 wsd.sql（旧版本）时没有这些列。这里用 COL_LENGTH 判断后
        /// 补 ALTER TABLE，避免用户必须手工跑升级脚本；
        /// 全部语句可重复执行，已存在时直接跳过。
        /// </summary>
        public void EnsureSchema()
        {
            var scripts = new[]
            {
                "IF COL_LENGTH('dbo.Users','Phone') IS NULL ALTER TABLE dbo.Users ADD Phone NVARCHAR(20) NULL",
                "IF COL_LENGTH('dbo.Users','Email') IS NULL ALTER TABLE dbo.Users ADD Email NVARCHAR(100) NULL",
                "IF COL_LENGTH('dbo.Users','LastLoginTime') IS NULL ALTER TABLE dbo.Users ADD LastLoginTime DATETIME NULL",
                // 系统配置表：界面上可改的运行参数（如历史保存间隔）存这里，
                // 改完立即生效，不必去编辑 Web.config 再重启应用程序池。
                "IF OBJECT_ID('dbo.SysConfig','U') IS NULL " +
                "CREATE TABLE dbo.SysConfig (" +
                "  ConfigKey NVARCHAR(50) NOT NULL PRIMARY KEY," +
                "  ConfigValue NVARCHAR(200) NULL," +
                "  Remark NVARCHAR(200) NULL)",

                // SysConfig 各项默认值：只在缺失时插入，不覆盖界面上已经改过的值
                "IF NOT EXISTS (SELECT 1 FROM dbo.SysConfig WHERE ConfigKey = N'SaveIntervalSeconds') " +
                "INSERT dbo.SysConfig (ConfigKey, ConfigValue, Remark) VALUES " +
                "(N'SaveIntervalSeconds', N'30', N'历史数据保存间隔（秒）：0 或负数表示每包上报都保存')",

                "IF NOT EXISTS (SELECT 1 FROM dbo.SysConfig WHERE ConfigKey = N'OfflineSeconds') " +
                "INSERT dbo.SysConfig (ConfigKey, ConfigValue, Remark) VALUES " +
                "(N'OfflineSeconds', N'120', N'设备在线/离线判定阈值（秒）：必须大于传感器上报周期')",

                "IF NOT EXISTS (SELECT 1 FROM dbo.SysConfig WHERE ConfigKey = N'AutoPurgeKeepDays') " +
                "INSERT dbo.SysConfig (ConfigKey, ConfigValue, Remark) VALUES " +
                "(N'AutoPurgeKeepDays', N'14', N'历史数据自动清理保留天数：0 表示关闭自动清理')"
            };

            using (var conn = new SqlConnection(ConnStr))
            {
                conn.Open();
                foreach (var sql in scripts)
                {
                    using (var cmd = new SqlCommand(sql, conn))
                    {
                        cmd.CommandTimeout = 60;
                        cmd.ExecuteNonQuery();
                    }
                }
            }
        }
    }
}
