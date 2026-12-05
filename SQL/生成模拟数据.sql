-- =====================================================
--  温湿度监测系统 模拟数据脚本
--  库名: WsdDb
--
--  用途:
--    现场传感器还没接上、或只想先看界面效果时，
--    用这份脚本灌一批"看起来真实"的历史数据和实时值。
--
--  生成内容:
--    - 历史数据: 最近 7 天，每台设备每 10 分钟一条（约 1000 条/台）
--    - 实时数据: 每台设备一条最新值（时间设为"刚刚"，保证显示在线）
--
--  注意:
--    !!! 会先清空 DeviceData / DeviceRealtime 两张表的数据 !!!
--    设备表(Device)和用户表(Users)不动，只补两台演示设备（若不存在）。
--    正式上线前请执行一次清空（脚本末尾有说明）。
--
--  用法:
--    在 SSMS 里打开本文件，直接执行即可。可重复执行，每次都会重新生成。
--  兼容: SQL Server 2012 及以上
-- =====================================================

USE WsdDb;
GO

SET NOCOUNT ON;

-- -----------------------------------------------------
-- 0. 确保有两台演示设备
-- -----------------------------------------------------
IF NOT EXISTS (SELECT 1 FROM dbo.Device WHERE DeviceNumber = 1)
    INSERT INTO dbo.Device (DeviceNumber, DeviceName, Location, IsEnabled)
    VALUES (1, N'1号车间', N'生产一车间', 1);

IF NOT EXISTS (SELECT 1 FROM dbo.Device WHERE DeviceNumber = 2)
    INSERT INTO dbo.Device (DeviceNumber, DeviceName, Location, IsEnabled)
    VALUES (2, N'2号仓库', N'原料仓库', 1);
GO

-- 清空旧数据（保留设备与用户配置）
-- 注：报警模块已移除，本脚本不再涉及 AlarmRecord 表；老库里若残留该表可手工删除。
TRUNCATE TABLE dbo.DeviceData;
TRUNCATE TABLE dbo.DeviceRealtime;
GO

-- -----------------------------------------------------
-- 1. 历史数据：最近 7 天，每 10 分钟一条（7*24*6 = 1008 个时间点）
--
--    数据特征刻意做得像真实车间：
--    - 温度按"白天高、夜里低"的正弦波动，叠加小幅随机噪声
--    - 湿度与温度反向（温度升高湿度下降），也带噪声
--    - 1 号设备温度基准 24℃、湿度 55%；2 号设备温度基准 20℃、湿度 62%
-- -----------------------------------------------------
DECLARE @now DATETIME = GETDATE();

;WITH TimePoints AS (
    -- 生成 0..1007，每 10 分钟一档，往前推 7 天
    SELECT TOP (1008)
           DATEADD(MINUTE, -10 * (ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) - 1), GETDATE()) AS AddedDate
    FROM sys.all_objects a CROSS JOIN sys.all_objects b
)
INSERT INTO dbo.DeviceData (DeviceNumber, Temperature, Humidity, AddedDate)
SELECT
    dev.DeviceNumber,
    CAST(
        dev.TempBase
        + 3.2 * SIN(2 * PI() * (DATEPART(HOUR, t.AddedDate) - 6) / 24.0)   -- 日周期
        + 0.8 * SIN(2 * PI() * t.AddedDate)                                  -- 长周期漂移
        + (ABS(CHECKSUM(NEWID())) % 100) / 100.0 * 0.6 - 0.3                 -- 随机噪声 ±0.3
    AS DECIMAL(10,2)),
    CAST(
        dev.HumiBase
        - 4.0 * SIN(2 * PI() * (DATEPART(HOUR, t.AddedDate) - 6) / 24.0)     -- 与温度反向
        + (ABS(CHECKSUM(NEWID())) % 100) / 100.0 * 2.0 - 1.0                 -- 随机噪声 ±1
    AS DECIMAL(10,2)),
    t.AddedDate
FROM TimePoints t
CROSS JOIN (VALUES (1, 24.0, 55.0), (2, 20.0, 62.0)) AS dev(DeviceNumber, TempBase, HumiBase);
GO

-- -----------------------------------------------------
-- 2. 实时数据：每台设备一条最新值
--    时间给 GETDATE()，保证前端判定为"在线"（阈值 120 秒属正常波动范围）
--    两台设备数值拉开差距，便于确认多设备卡片各自渲染正常
-- -----------------------------------------------------
DELETE FROM dbo.DeviceRealtime;

INSERT INTO dbo.DeviceRealtime (DeviceNumber, Temperature, Humidity, LastUpdateDate)
VALUES (1, 24.6, 54.2, GETDATE());

INSERT INTO dbo.DeviceRealtime (DeviceNumber, Temperature, Humidity, LastUpdateDate)
VALUES (2, 27.8, 60.5, GETDATE());
GO

-- -----------------------------------------------------
-- 3. 结果确认
-- -----------------------------------------------------
SELECT N'历史数据' AS 数据项, COUNT(*) AS 行数 FROM dbo.DeviceData
UNION ALL SELECT N'实时数据', COUNT(*) FROM dbo.DeviceRealtime
UNION ALL SELECT N'设备总数', COUNT(*) FROM dbo.Device
UNION ALL SELECT N'用户总数', COUNT(*) FROM dbo.Users;
GO

-- =====================================================
--  正式上线前清空模拟数据（把下面 3 行取消注释后执行）
-- =====================================================
-- TRUNCATE TABLE dbo.DeviceData;
-- TRUNCATE TABLE dbo.DeviceRealtime;
-- GO
