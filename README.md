# 温湿度监控系统（WsdWeb）

面向工业现场的**温湿度实时监控 + 历史数据查询**系统。2 组温湿度传感器通过网口把数据推送到客户电脑，
客户可随时查看实时数据、查询历史数据，数据由系统自动保存。

> © 2026 苏州普中智能有限公司

---

## 一、功能

| 功能 | 说明 |
|---|---|
| 实时监控 | 每台设备一卡片，用**温度计 / 水滴图标**直观显示温湿度（水银柱高度=温度占比，水位=湿度占比），支持全部 / 在线 / 离线筛选；设备离线时不显示残留值 |
| 历史数据 | 按设备 + 时间区间查询、分页、导出 CSV（GBK 编码，Excel 直接打开不乱码） |
| 自动保存 | 传感器上报即更新实时表；按间隔节流写入历史表，并自动清理过期数据 |
| 设备管理 | 设备的增 / 删 / 改（温湿度上下限由硬件设置，软件不做配置） |
| 用户与权限 | 登录认证（Forms）、管理员 / 操作员角色、修改密码 |
| 系统维护 | 数据量统计、配置查看 |

**本系统不包含报警功能**（产品定位只有三件事：显示实时数据、查看历史数据、自动保存数据）。

---

## 二、技术栈

- ASP.NET MVC 5（.NET Framework 4.8）、Razor 视图
- SQL Server（含 Express 版，无需 SQL Agent）
- ADO.NET 直连（`DAL/WsdDAL.cs`），无 ORM
- 前端原生 JS + CSS，无前端构建步骤

---

## 三、目录结构

```
Wsd.sln                     解决方案
WsdWeb/                     站点项目
  Controllers/              控制器（Home 实时 / History 历史 / Device 设备 / User 用户 ...）
  DAL/WsdDAL.cs             数据访问（建表、读写、清理）
  Utilities/                在线判定、自动清理、加密等工具
  Views/                    Razor 视图
  Content/                  样式与脚本（site.css / dashboard.js / images）
  Config/connectionStrings.config   本地真实连接串（**不入库**，只有 .example 模板）
  Web.config                站点配置（不含密码）
SQL/                        建库与现场部署脚本
  建库.bat / setup.ps1      一键建库
  wsd.sql / wsd_ensure.sql  建表 + 种子数据
  环境检测.bat / .ps1       部署环境体检工具
simulate_1min.py            模拟传感器上报（联调用）
simulate_5min.py            同上，5 分钟
部署说明.md                  完整部署文档
```

---

## 四、快速开始

1. **建库**：在 `SQL/` 目录运行 `建库.bat`（会提示输入 sa 密码），创建 `WsdDb` 及表结构。
2. **配连接串**：把 `WsdWeb/Config/connectionStrings.config.example` 复制一份、去掉 `.example` 后缀，
   再填入实际密码；`Web.config` 里只有一行 `configSource` 引用，不用动。
   若 SQL Server 是命名实例（如 SQLEXPRESS），`Data Source` 要写成 `.\SQLEXPRESS`。
3. **换 machineKey**：`Web.config` 里的 `validationKey` / `decryptionKey` 是**开发用**密钥，
   正式部署时用 IIS 管理器 →【计算机密钥】生成一对再替换（否则多个现场共用密钥，且应用池回收后表单会报防伪令牌错误）。
4. **运行**：用 Visual Studio 打开 `Wsd.sln`，直接 F5 调试（默认 `http://localhost:86/`）；
   发布到 IIS 时用 `Web.Release.config` 转换（自动打开 `customErrors`）。详细步骤见 `部署说明.md`。

### 传感器上报协议

```
POST /BoxData
Content-Type: application/json
[{"BN":"1","DT":"3","V":25.3}]     # DT=3 温度，DT=4 湿度；BN=设备编号
响应：0x00 成功 / 0xFF 失败
```

### 其它接口

| 接口 | 说明 |
|---|---|
| `GET /Home/GetRealtime` | 实时数据（JSON，温湿度保留 1 位小数） |
| `GET /History/Data` | 历史数据分页查询 |
| `GET /History/Export` | 导出 CSV |

---

## 五、关键参数（`Web.config` → `appSettings`）

| 参数 | 默认 | 含义 |
|---|---|---|
| `SaveIntervalSeconds` | 30 | 历史数据保存间隔（秒）。0 = 每包都存 |
| `AutoPurgeKeepDays` | 14 | 历史数据保留天数。0 = 关闭自动清理 |
| `OfflineSeconds` | 120 | 距最后一次上报超过该秒数判为离线 |

---

## 六、安全说明（重要）

本仓库**不含任何数据库密码**，敏感值全部外置或改为占位符，克隆后需自行填写：

- `WsdWeb/Config/connectionStrings.config`：真实连接串放这里，已在 `.gitignore` 中排除；
  仓库里只有 `connectionStrings.config.example` 模板。
- `WsdWeb/Web.config`：只有一行 `configSource` 引用连接串；`machineKey` 是**开发用**密钥，
  正式部署请按现场重新生成。
- `SQL/setup.ps1`：`-Password` 无默认值，优先取环境变量 `WSD_DB_PASSWORD`，没有则交互输入。
- `SQL/环境检测.ps1`：同样从 `WSD_DB_PASSWORD` 取密码，没有则提示输入。
- `simulate_1min.py` / `simulate_5min.py`：sa 密码从环境变量 `WSD_DB_PASSWORD` 读取。
- `部署说明.md`、`SQL/部署说明.txt`：密码以占位符呈现。

数据库种子数据里的管理员账号密码为哈希存储，**首次登录后请立即修改密码**。
