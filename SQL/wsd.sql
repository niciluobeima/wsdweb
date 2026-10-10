-- =====================================================
--  温湿度监测系统 数据库初始化脚本（重建 / 会清空数据）
--  库名: WsdDb
--  全新空库, 不依赖任何旧数据(与 zt.sql 无关)
--  兼容: SQL Server 2012 及以上
--  用途: 客户机首次建库 / 重建。
--
--  !!! 危险：本脚本开头会 DROP DATABASE WsdDb !!!
--  执行后该库里所有历史数据、设备配置、用户账号都会被删除，且不可恢复。
--  生产库请先备份（SQL Server 里对 WsdDb 做一次"备份"）。
--
--  只想补建缺失的表结构、保留已有数据 → 请改跑 wsd_ensure.sql（或双击 升级.bat）
-- =====================================================

-- 若已存在则先删除(保证 schema 始终为最新)
IF DB_ID('WsdDb') IS NOT NULL
BEGIN
    ALTER DATABASE WsdDb SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE WsdDb;
END
GO

CREATE DATABASE WsdDb;
GO

-- 恢复模式设为 SIMPLE。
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
CREATE TABLE dbo.Roles (
    Id        INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Roles PRIMARY KEY,
    RoleName  NVARCHAR(50) NOT NULL
);
GO

-- -----------------------------------------------------
-- 2. 用户表
--    PasswordHash 兼容两种格式：
--      PBKDF2$迭代次数$盐(Base64)$哈希(Base64)   ← 程序新建用户 / 改密后的格式
--      SHA256(密码 + 固定盐) 的 64 位十六进制      ← 下面种子数据用的格式
--    NVARCHAR(128) 足够容纳两种格式
-- -----------------------------------------------------
CREATE TABLE dbo.Users (
    Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Users PRIMARY KEY,
    UserName    NVARCHAR(50) NOT NULL CONSTRAINT UQ_Users_Name UNIQUE,
    PasswordHash NVARCHAR(128) NOT NULL,
    RealName    NVARCHAR(50) NULL,
    RoleId      INT NOT NULL CONSTRAINT DF_Users_Role DEFAULT (1),
    IsEnabled   BIT NOT NULL CONSTRAINT DF_Users_IsEnabled DEFAULT (1),
    CreateTime  DATETIME NOT NULL CONSTRAINT DF_Users_CreateTime DEFAULT (GETDATE()),
    -- 下面三列供「用户管理 / 个人中心」使用；
    -- 老库由程序启动时的 EnsureSchema 或手工跑 wsd_ensure.sql 自动补齐
    Phone        NVARCHAR(20) NULL,
    Email        NVARCHAR(100) NULL,
    LastLoginTime DATETIME NULL
);
GO

-- -----------------------------------------------------
-- 3. 设备表: 传感器首次上报数据时自动注册
--    DeviceNumber = 传感器上报的 BN 编号, 全局唯一
--    新增字段: 安装位置、温湿度上下限(用于报警判定)
-- -----------------------------------------------------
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
--    DT=3 温度 / DT=4 湿度 合并在一行保存
-- -----------------------------------------------------
CREATE TABLE dbo.DeviceData (
    Id           BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DeviceData PRIMARY KEY,
    DeviceNumber INT NOT NULL,
    Temperature  DECIMAL(10,2) NULL,
    Humidity     DECIMAL(10,2) NULL,
    AddedDate    DATETIME NOT NULL CONSTRAINT DF_DeviceData_AddedDate DEFAULT (GETDATE())
);

-- 按设备 + 时间查历史曲线用到
CREATE INDEX IX_DeviceData_Number_Date
    ON dbo.DeviceData (DeviceNumber, AddedDate);

-- "按时间清理旧数据"和按时间段导出会全表扫描时间列，单建一个时间索引
CREATE INDEX IX_DeviceData_AddedDate
    ON dbo.DeviceData (AddedDate);
GO

-- -----------------------------------------------------
-- 5. 实时表: 每个设备仅保留一行最新温湿度
--    看板轮询直接查此表, 速度快
-- -----------------------------------------------------
CREATE TABLE dbo.DeviceRealtime (
    DeviceNumber   INT NOT NULL CONSTRAINT PK_DeviceRealtime PRIMARY KEY,
    Temperature    DECIMAL(10,2) NULL,
    Humidity       DECIMAL(10,2) NULL,
    LastUpdateDate DATETIME NOT NULL
);
GO

-- -----------------------------------------------------
-- 6. 报警记录表: 温/湿度越限时由程序写入
--    AlarmType: 温度高/温度低/湿度高/湿度低
--    Status: 0 未处理 1 已处理
-- -----------------------------------------------------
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
    -- 处理备注（报警详情抽屉展示），老库由程序启动时自动补齐
    Remark       NVARCHAR(200) NULL
);

CREATE INDEX IX_Alarm_Device_Time
    ON dbo.AlarmRecord (DeviceNumber, AlarmTime);
CREATE INDEX IX_Alarm_Status_Time
    ON dbo.AlarmRecord (Status, AlarmTime);
GO

-- -----------------------------------------------------
-- 7. 系统配置表: 界面上可改的运行参数（「系统维护」页）
--    程序启动时也会自动建（WsdDAL.EnsureSchema）；
--    这里显式写出来，是为了"跑完脚本库就是完整的"，不必依赖程序去补。
-- -----------------------------------------------------
CREATE TABLE dbo.SysConfig (
    ConfigKey   NVARCHAR(50) NOT NULL CONSTRAINT PK_SysConfig PRIMARY KEY,
    ConfigValue NVARCHAR(200) NULL,
    Remark      NVARCHAR(200) NULL
);
GO

INSERT INTO dbo.SysConfig (ConfigKey, ConfigValue, Remark) VALUES
    (N'SaveIntervalSeconds', N'30',  N'历史数据保存间隔（秒）：0 或负数表示每包上报都保存'),
    (N'OfflineSeconds',      N'120', N'设备在线/离线判定阈值（秒）：必须大于传感器上报周期'),
    (N'AutoPurgeKeepDays',   N'14',  N'历史数据自动清理保留天数：0 表示关闭自动清理');
GO

-- -----------------------------------------------------
-- 种子数据: 角色 + 管理员账号（初始密码见部署文档，首次登录后请立即修改）
-- -----------------------------------------------------
INSERT INTO dbo.Roles (RoleName) VALUES (N'管理员');
INSERT INTO dbo.Roles (RoleName) VALUES (N'操作员');

INSERT INTO dbo.Users (UserName, PasswordHash, RealName, RoleId, IsEnabled)
VALUES (N'admin',
        N'78d5772729a401178fcfabbcbe2cb969f73d54419ca256beea0d975a9b6f18e5',
        N'系统管理员', 1, 1);

-- 两台演示设备(可选, 真实环境由传感器自动注册)
INSERT INTO dbo.Device (DeviceNumber, DeviceName, Location, TempUpper, TempLower, HumiUpper, HumiLower, IsEnabled)
VALUES (1, N'1号车间', N'生产一车间', 30.0, 10.0, 70.0, 30.0, 1);
INSERT INTO dbo.Device (DeviceNumber, DeviceName, Location, TempUpper, TempLower, HumiUpper, HumiLower, IsEnabled)
VALUES (2, N'2号仓库', N'原料仓库', 28.0, 5.0, 65.0, 20.0, 1);
GO
