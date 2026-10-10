-- =====================================================
--  温湿度监测系统 数据库补齐脚本（幂等 / 不删数据）
--  库名: WsdDb
--
--  用途:
--    已经部署过的数据库做结构补建，或者首次建库但不想清空已有数据。
--  特点:
--    只创建缺失的表、索引和种子行，不会 DROP 任何对象、不会删除任何数据。
--  可以反复执行，结果始终一致。
--
--  注意: 如果你需要的是"全新空库"，请用 wsd.sql（那个会删库重建）。
--  兼容: SQL Server 2012 及以上
-- =====================================================

IF DB_ID('WsdDb') IS NULL
    CREATE DATABASE WsdDb;
GO

-- 恢复模式设为 SIMPLE（幂等，可反复执行）。
-- 本系统不做"按时间点恢复"，而 FULL 模式下事务日志只有做过日志备份才能截断重用，
-- 从不备份的话 .ldf 会一路增长（上限可能上 TB）把磁盘吃满 —— 最隐蔽的爆盘原因。
-- SIMPLE 下日志在检查点后自动截断重用，不会再无限增长。
ALTER DATABASE WsdDb SET RECOVERY SIMPLE;
GO

USE WsdDb;
GO

-- -----------------------------------------------------
-- 1. 角色表
-- -----------------------------------------------------
IF OBJECT_ID('dbo.Roles', 'U') IS NULL
CREATE TABLE dbo.Roles (
    Id        INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Roles PRIMARY KEY,
    RoleName  NVARCHAR(50) NOT NULL
);
GO

-- -----------------------------------------------------
-- 2. 用户表
--    PasswordHash 兼容两种格式：
--      PBKDF2$迭代次数$盐(Base64)$哈希(Base64)   ← 程序新建/改密后的格式
--      SHA256(密码 + 固定盐) 的 64 位十六进制      ← 早期种子数据格式
--    NVARCHAR(128) 足够容纳两种格式
-- -----------------------------------------------------
IF OBJECT_ID('dbo.Users', 'U') IS NULL
CREATE TABLE dbo.Users (
    Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Users PRIMARY KEY,
    UserName     NVARCHAR(50) NOT NULL CONSTRAINT UQ_Users_Name UNIQUE,
    PasswordHash NVARCHAR(128) NOT NULL,
    RealName     NVARCHAR(50) NULL,
    RoleId       INT NOT NULL CONSTRAINT DF_Users_Role DEFAULT (1),
    IsEnabled    BIT NOT NULL CONSTRAINT DF_Users_IsEnabled DEFAULT (1),
    CreateTime   DATETIME NOT NULL CONSTRAINT DF_Users_CreateTime DEFAULT (GETDATE()),
    -- 新库一次到位；老库由下面第 7 节的 ALTER 补齐
    Phone        NVARCHAR(20) NULL,
    Email        NVARCHAR(100) NULL,
    LastLoginTime DATETIME NULL
);
GO

-- -----------------------------------------------------
-- 3. 设备表: 传感器首次上报数据时自动注册
-- -----------------------------------------------------
IF OBJECT_ID('dbo.Device', 'U') IS NULL
CREATE TABLE dbo.Device (
    Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Device PRIMARY KEY,
    DeviceNumber INT NOT NULL CONSTRAINT UQ_Device_Number UNIQUE,
    DeviceName   NVARCHAR(50) NOT NULL,
    Location     NVARCHAR(100) NULL,
    TempUpper    DECIMAL(6,2) NULL,
    TempLower    DECIMAL(6,2) NULL,
    HumiUpper    DECIMAL(6,2) NULL,
    HumiLower    DECIMAL(6,2) NULL,
    IsEnabled    BIT NOT NULL CONSTRAINT DF_Device_IsEnabled DEFAULT (1),
    AddedDate    DATETIME NOT NULL CONSTRAINT DF_Device_AddedDate DEFAULT (GETDATE())
);
GO

-- -----------------------------------------------------
-- 4. 历史数据表: 传感器每包上报写入一行
-- -----------------------------------------------------
IF OBJECT_ID('dbo.DeviceData', 'U') IS NULL
CREATE TABLE dbo.DeviceData (
    Id           BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DeviceData PRIMARY KEY,
    DeviceNumber INT NOT NULL,
    Temperature  DECIMAL(10,2) NULL,
    Humidity     DECIMAL(10,2) NULL,
    AddedDate    DATETIME NOT NULL CONSTRAINT DF_DeviceData_AddedDate DEFAULT (GETDATE())
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = 'IX_DeviceData_Number_Date'
                 AND object_id = OBJECT_ID('dbo.DeviceData'))
    CREATE INDEX IX_DeviceData_Number_Date
        ON dbo.DeviceData (DeviceNumber, AddedDate);
GO

-- 报警判定与清理都按时间过滤，加一个单独的时间索引
IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = 'IX_DeviceData_AddedDate'
                 AND object_id = OBJECT_ID('dbo.DeviceData'))
    CREATE INDEX IX_DeviceData_AddedDate
        ON dbo.DeviceData (AddedDate);
GO

-- -----------------------------------------------------
-- 5. 实时表: 每个设备仅保留一行最新温湿度
-- -----------------------------------------------------
IF OBJECT_ID('dbo.DeviceRealtime', 'U') IS NULL
CREATE TABLE dbo.DeviceRealtime (
    DeviceNumber   INT NOT NULL CONSTRAINT PK_DeviceRealtime PRIMARY KEY,
    Temperature    DECIMAL(10,2) NULL,
    Humidity       DECIMAL(10,2) NULL,
    LastUpdateDate DATETIME NOT NULL
);
GO

-- -----------------------------------------------------
-- 6. 报警记录表
-- -----------------------------------------------------
IF OBJECT_ID('dbo.AlarmRecord', 'U') IS NULL
CREATE TABLE dbo.AlarmRecord (
    Id           BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AlarmRecord PRIMARY KEY,
    DeviceNumber INT NOT NULL,
    DeviceName   NVARCHAR(50) NULL,
    AlarmType    NVARCHAR(20) NOT NULL,
    Value        DECIMAL(10,2) NOT NULL,
    LimitValue   DECIMAL(10,2) NOT NULL,
    AlarmTime    DATETIME NOT NULL CONSTRAINT DF_Alarm_AlarmTime DEFAULT (GETDATE()),
    Status       INT NOT NULL CONSTRAINT DF_Alarm_Status DEFAULT (0),
    HandleTime   DATETIME NULL,
    Handler      NVARCHAR(50) NULL,
    -- 处理备注（报警详情展示）；新库一次到位，老库由下面第 7 节的 ALTER 补齐
    Remark       NVARCHAR(200) NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = 'IX_Alarm_Device_Time'
                 AND object_id = OBJECT_ID('dbo.AlarmRecord'))
    CREATE INDEX IX_Alarm_Device_Time
        ON dbo.AlarmRecord (DeviceNumber, AlarmTime);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = 'IX_Alarm_Status_Time'
                 AND object_id = OBJECT_ID('dbo.AlarmRecord'))
    CREATE INDEX IX_Alarm_Status_Time
        ON dbo.AlarmRecord (Status, AlarmTime);
GO

-- -----------------------------------------------------
-- 种子数据: 只在缺失时补齐，不覆盖已有内容
-- -----------------------------------------------------
IF NOT EXISTS (SELECT 1 FROM dbo.Roles)
BEGIN
    INSERT INTO dbo.Roles (RoleName) VALUES (N'管理员');
    INSERT INTO dbo.Roles (RoleName) VALUES (N'操作员');
END
GO

-- 默认管理员 admin（初始密码见部署文档，首次登录后请立即修改）
-- 哈希为早期 SHA256 格式，程序仍可校验通过；用户在系统里改一次密码就会自动升级为 PBKDF2
IF NOT EXISTS (SELECT 1 FROM dbo.Users WHERE UserName = N'admin')
    INSERT INTO dbo.Users (UserName, PasswordHash, RealName, RoleId, IsEnabled)
    SELECT N'admin',
           N'78d5772729a401178fcfabbcbe2cb969f73d54419ca256beea0d975a9b6f18e5',
           N'系统管理员',
           r.Id,
           1
    FROM (SELECT TOP 1 Id FROM dbo.Roles ORDER BY Id) r;
GO

-- 两台演示设备（仅当设备表为空时插入；真实环境由传感器自动注册）
IF NOT EXISTS (SELECT 1 FROM dbo.Device)
BEGIN
    INSERT INTO dbo.Device (DeviceNumber, DeviceName, Location, TempUpper, TempLower, HumiUpper, HumiLower, IsEnabled)
    VALUES (1, N'1号车间', N'生产一车间', 30.0, 10.0, 70.0, 30.0, 1);
    INSERT INTO dbo.Device (DeviceNumber, DeviceName, Location, TempUpper, TempLower, HumiUpper, HumiLower, IsEnabled)
    VALUES (2, N'2号仓库', N'原料仓库', 28.0, 5.0, 65.0, 20.0, 1);
END
GO

-- -----------------------------------------------------
-- 7. 前后端分离版新增列（幂等补齐，老库升级用）
--    Phone / Email / LastLoginTime 供用户管理与个人中心使用；
--    Remark 供报警详情展示处理备注。
--    程序启动时也会自动执行同样的检查（WsdDAL.EnsureSchema），
--    这里显式写出来是为了让运维能在部署前手工执行一次。
-- -----------------------------------------------------
IF COL_LENGTH('dbo.Users', 'Phone') IS NULL
    ALTER TABLE dbo.Users ADD Phone NVARCHAR(20) NULL;
GO

IF COL_LENGTH('dbo.Users', 'Email') IS NULL
    ALTER TABLE dbo.Users ADD Email NVARCHAR(100) NULL;
GO

IF COL_LENGTH('dbo.Users', 'LastLoginTime') IS NULL
    ALTER TABLE dbo.Users ADD LastLoginTime DATETIME NULL;
GO

IF COL_LENGTH('dbo.AlarmRecord', 'Remark') IS NULL
    ALTER TABLE dbo.AlarmRecord ADD Remark NVARCHAR(200) NULL;
GO

-- -----------------------------------------------------
-- 8. 系统配置表（「系统维护」页可改的运行参数）
--    表不存在则补建；每一行也只在缺失时插入，**不会覆盖已经改过的值**。
--    程序启动时 WsdDAL.EnsureSchema 也会做同样的事，
--    这里写出来是方便运维在部署前手工执行一次。
-- -----------------------------------------------------
IF OBJECT_ID('dbo.SysConfig', 'U') IS NULL
CREATE TABLE dbo.SysConfig (
    ConfigKey   NVARCHAR(50) NOT NULL CONSTRAINT PK_SysConfig PRIMARY KEY,
    ConfigValue NVARCHAR(200) NULL,
    Remark      NVARCHAR(200) NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SysConfig WHERE ConfigKey = N'SaveIntervalSeconds')
    INSERT INTO dbo.SysConfig (ConfigKey, ConfigValue, Remark)
    VALUES (N'SaveIntervalSeconds', N'30', N'历史数据保存间隔（秒）：0 或负数表示每包上报都保存');
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SysConfig WHERE ConfigKey = N'OfflineSeconds')
    INSERT INTO dbo.SysConfig (ConfigKey, ConfigValue, Remark)
    VALUES (N'OfflineSeconds', N'120', N'设备在线/离线判定阈值（秒）：必须大于传感器上报周期');
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SysConfig WHERE ConfigKey = N'AutoPurgeKeepDays')
    INSERT INTO dbo.SysConfig (ConfigKey, ConfigValue, Remark)
    VALUES (N'AutoPurgeKeepDays', N'14', N'历史数据自动清理保留天数：0 表示关闭自动清理');
GO
