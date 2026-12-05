# 温湿度监测系统 - 部署环境检测
#
# 本工具【只做检测】：不修改任何系统设置、不写入任何数据、不建库。
# 用途：部署前确认目标机缺什么，避免装到一半才卡住。
#
# 输出：同时显示在窗口里 + 写入同目录的「部署环境检测报告.txt」（GBK，记事本可正常打开）
#
# 注意：本文件必须保存为「UTF-8 带 BOM」，
#       否则 PowerShell 5.1 会按 GBK 读源码，里面的中文会变成乱码。

$ErrorActionPreference = 'SilentlyContinue'

# 数据库连接信息：优先取环境变量 WSD_DB_PASSWORD，没有则交互输入（不在文件里写死密码）
$DbUser = 'sa'
$DbPwd  = $env:WSD_DB_PASSWORD
if ([string]::IsNullOrEmpty($DbPwd)) {
    $sec = Read-Host "请输入数据库 sa 的密码（直接回车则跳过连接检测）" -AsSecureString
    $DbPwd = [Runtime.InteropServices.Marshal]::PtrToStringAuto(
             [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))
}

$script:logFile = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) '部署环境检测报告.txt'
$script:firstWrite = $true

function Write-Line([string]$text) {
    Write-Host $text
    try {
        if ($script:firstWrite) {
            [System.IO.File]::WriteAllText($script:logFile, $text + "`r`n", [System.Text.Encoding]::GetEncoding(936))
            $script:firstWrite = $false
        } else {
            [System.IO.File]::AppendAllText($script:logFile, $text + "`r`n", [System.Text.Encoding]::GetEncoding(936))
        }
    } catch { }
}

Write-Line "============================================"
Write-Line "  温湿度监测系统 - 部署环境检测"
Write-Line "============================================"
Write-Line "  本工具只做检测，不会修改任何设置或数据。"
Write-Line ("  检测时间: " + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
Write-Line ("  计算机名: " + $env:COMPUTERNAME)
$osName = "未知"
try { $osName = (Get-WmiObject Win32_OperatingSystem).Caption } catch { }
Write-Line ("  操作系统: " + $osName + "   (选 SQL Server 版本时要看这个)")
Write-Line ""

# ---------------------------------------------------------------- 1 权限
Write-Line "【1】运行权限"
$isAdmin = $false
try {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $pr = New-Object Security.Principal.WindowsPrincipal($id)
    $isAdmin = $pr.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
} catch { }
if ($isAdmin) {
    Write-Line "      [OK]   当前是管理员权限"
} else {
    Write-Line "      [缺失] 不是管理员权限"
    Write-Line "             -> 建库、配置 IIS 都需要管理员，请右键【以管理员身份运行】"
}

# ---------------------------------------------------------------- 2 .NET
Write-Line ""
Write-Line "【2】.NET Framework 运行库（本系统要求 4.8）"
$rel = $null
try { $rel = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -Name Release).Release } catch { }
if ($null -eq $rel) {
    Write-Line "      [缺失] 未检测到 .NET Framework 4.x"
    Write-Line "             -> 需要安装 .NET Framework 4.8 运行库"
} elseif ($rel -ge 528040) {
    Write-Line ("      [OK]   已安装 4.8 或更高（Release=" + $rel + "）")
} else {
    Write-Line ("      [不足] 版本低于 4.8（Release=" + $rel + "）")
    Write-Line "             -> 需要安装 .NET Framework 4.8 运行库"
}

# ---------------------------------------------------------------- 3 SQL
Write-Line ""
Write-Line "【3】SQL Server 连接（$DbUser / $DbPwd）"

# 自动探测本机 SQL Server 实例名。
# 为什么要探测：SQL Server Express 默认装成【命名实例 SQLEXPRESS】，
# 此时连接串必须写 Data Source=.\SQLEXPRESS；而本系统 Web.config 默认写的是
# Data Source=.（默认实例）—— 实例名不对就会连不上。
function Find-SqlInstance {
    $cands = New-Object System.Collections.ArrayList
    try {
        $k = Get-Item 'HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL'
        foreach ($p in $k.GetValueNames()) {
            if ($p -eq 'MSSQLSERVER') { [void]$cands.Add('.') }
            else { [void]$cands.Add('.\' + $p) }
        }
    } catch { }
    foreach ($x in @('.', '.\SQLEXPRESS', '(local)', '.\MSSQLSERVER', 'localhost\SQLEXPRESS')) {
        if (-not $cands.Contains($x)) { [void]$cands.Add($x) }
    }
    foreach ($srv in $cands) {
        try {
            $cs = "Server=$srv;Database=master;User Id=$DbUser;Password=$DbPwd;Connect Timeout=5"
            $c = New-Object System.Data.SqlClient.SqlConnection($cs)
            $c.Open()
            $c.Close()
            return $srv
        } catch { }
    }
    return $null
}

$foundSrv = Find-SqlInstance
if ($null -eq $foundSrv) {
    Write-Line "      [失败] 用 $DbUser / $DbPwd 连不上"
    Write-Line ""
    Write-Line "      -- 自动诊断中（改用 Windows 身份验证试探）--"
    $diag = $null
    foreach ($srv in @('.', '.\SQLEXPRESS', '(local)', '.\MSSQLSERVER', 'localhost\SQLEXPRESS')) {
        try {
            $cs2 = "Server=$srv;Database=master;Integrated Security=True;Connect Timeout=5"
            $c2 = New-Object System.Data.SqlClient.SqlConnection($cs2)
            $c2.Open()
            $q2 = $c2.CreateCommand()
            $q2.CommandTimeout = 30
            $q2.CommandText = "SELECT CAST(SERVERPROPERTY('IsIntegratedSecurityOnly') AS int)"
            $onlyWin = [int]$q2.ExecuteScalar()
            $q2.CommandText = "SELECT CAST(ISNULL(is_disabled,0) AS int) FROM sys.server_principals WHERE name='sa'"
            $saDis = [int]$q2.ExecuteScalar()
            $c2.Close()
            $diag = $srv
            Write-Line ("      [诊断] 用 Windows 身份验证能连上实例 " + $srv + "  => 服务是正常的")
            Write-Line ""
            if ($onlyWin -eq 1) {
                Write-Line "      [原因] 这台 SQL Server 是【仅 Windows 身份验证】模式，"
                Write-Line "             sa 账号根本不允许登录，所以站点必然连不上。"
                Write-Line "      [修复] 需要改成【混合模式】，见本报告末尾的说明。"
            } elseif ($saDis -eq 1) {
                Write-Line "      [原因] sa 账号当前是【已禁用】状态。"
                Write-Line "      [修复] 启用 sa（Windows 身份验证连上后敲:"
                Write-Line "             ALTER LOGIN sa ENABLE; ALTER LOGIN sa WITH PASSWORD='$DbPwd';）"
            } else {
                Write-Line "      [原因] sa 账号可登录、模式也没问题，那就是【密码不是上面配置的密码】。"
                Write-Line "      [修复] 把 sa 密码改成上面配置的密码，或改站点 Web.config 的连接串。"
            }
            break
        } catch { }
    }
    if ($null -eq $diag) {
        Write-Line "      [诊断] Windows 身份验证也连不上 => 服务没启动，或本机没装 SQL Server。"
        Write-Line "      [检查] 1) SQL Server 服务是否已启动"
        Write-Line "             2) SQL Server 是否已经安装"
    }
} else {
    Write-Line ("      [OK]   连接成功，实例名 = " + $foundSrv)
    $cs = "Server=$foundSrv;Database=master;User Id=$DbUser;Password=$DbPwd;Connect Timeout=8"
    try {
        $c = New-Object System.Data.SqlClient.SqlConnection($cs)
        $c.Open()
        $q = $c.CreateCommand()
        $q.CommandTimeout = 60
        $q.CommandText = "SELECT CAST(SERVERPROPERTY('ProductVersion') AS varchar(50))"
        Write-Line ("             SQL Server 版本 " + [string]$q.ExecuteScalar())

        if ($foundSrv -ne '.') {
            Write-Line ""
            Write-Line "      【重要】本机是命名实例，不是默认实例。"
            Write-Line "              站点 Web.config 里的连接串必须写成:"
            Write-Line ("                 Data Source=" + $foundSrv + ";Initial Catalog=WsdDb;User Id=$DbUser;Password=$DbPwd")
            Write-Line "              （若保持 Data Source=. 会连不上数据库）"
        }

        $q.CommandText = "SELECT COUNT(*) FROM sys.databases WHERE name='WsdDb'"
        $n = [int]$q.ExecuteScalar()
        if ($n -gt 0) {
            Write-Line "      [OK]   数据库 WsdDb 已存在"
            $c.ChangeDatabase("WsdDb")
            $q.CommandText = "SELECT name FROM sys.tables ORDER BY name"
            $r = $q.ExecuteReader()
            $t = ""
            while ($r.Read()) { $t = $t + $r.GetString(0) + "  " }
            $r.Close()
            Write-Line ("             已建的表: " + $t)
            $q.CommandText = "SELECT COUNT(*) FROM dbo.Device"
            Write-Line ("             设备数: " + [string][int]$q.ExecuteScalar())
        } else {
            Write-Line "      [缺少] 数据库 WsdDb 不存在"
            Write-Line "             -> 环境就绪后，双击【建库.bat】创建"
        }
        $c.Close()
    } catch {
        Write-Line "      [失败] 打开连接后出错"
        Write-Line ("             错误: " + $_.Exception.Message)
    }
}

# ---------------------------------------------------------------- 4 IIS
Write-Line ""
Write-Line "【4】IIS 网站服务"
$appcmd = Join-Path $env:windir "system32\inetsrv\appcmd.exe"
if (Test-Path $appcmd) {
    Write-Line "      [OK]   IIS 已安装"
    $sites = & $appcmd list sites 2>$null
    if ($sites) {
        Write-Line "             现有站点:"
        foreach ($s in $sites) { Write-Line ("               " + [string]$s) }
    } else {
        Write-Line "             （当前没有任何站点）"
    }
} else {
    Write-Line "      [缺失] 未检测到 IIS（或未安装 IIS 管理工具）"
    Write-Line "             -> 控制面板 / 服务器管理器 -> 启用或关闭 Windows 功能"
    Write-Line "                -> Internet Information Services -> 勾选【ASP.NET 4.x】"
}

# ---------------------------------------------------------------- 5 结论
Write-Line ""
Write-Line "============================================"
Write-Line "  下一步怎么做"
Write-Line "============================================"
Write-Line "  1. 上面标 [缺失] / [不足] / [失败] 的，先补齐对应环境"
Write-Line "  2. 环境都就绪后:"
Write-Line "       - 全新部署   -> 双击【建库.bat】（会清空重建 WsdDb）"
Write-Line "       - 已有数据库 -> 双击【升级.bat】（只补缺的表和列，不动数据）"
Write-Line "  3. 再把发布目录拷到目标机，用 IIS 建站点指向它"
Write-Line ""
Write-Line "============================================"
Write-Line "  附：部署时最容易混的两个概念"
Write-Line "============================================"
Write-Line ""
Write-Line "  【实例】决定连接串里 Data Source 写什么："
Write-Line "     - 默认实例 -> 写 Data Source=.               （一台机器只能有一个）"
Write-Line "     - 命名实例 -> 写 Data Source=.\SQLEXPRESS    （可以装多个）"
Write-Line "     ★ SQL Server Express 默认装成命名实例 SQLEXPRESS"
Write-Line "       装的时候在【实例配置】页选【默认实例】最省事（连接串就不用改）"
Write-Line ""
Write-Line "  【身份验证模式】决定能不能用 sa 登录："
Write-Line "     - 仅 Windows 身份验证 -> sa 用不了，站点必然连不上"
Write-Line "     - 混合模式            -> sa 可用（本系统要求这个）"
Write-Line ""
Write-Line "  == 如果装成了【仅 Windows 身份验证】怎么改 =="
Write-Line "   方法1（最省事）：重跑 SQL Server 安装程序，在【数据库引擎配置】页"
Write-Line "         选【混合模式】，并设置 sa 密码（与上面配置的密码一致）"
Write-Line "   方法2（有 SSMS 时）：SSMS 右键服务器 -> 属性 -> 安全性"
Write-Line "         -> 改【SQL Server 和 Windows 身份验证模式】-> 重启 SQL 服务"
Write-Line "         -> 安全性 -> 登录名 -> sa -> 状态 -> 启用，并重设密码（与上面配置的密码一致）"
Write-Line ""
Write-Line ("  报告已保存: " + $script:logFile)
