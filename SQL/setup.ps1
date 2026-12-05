param(
    [string]$SqlFile = "wsd.sql",
    [string]$Server = ".",
    [string]$User = "sa",
    [string]$Password = $env:WSD_DB_PASSWORD
)

# 密码来源优先级：-Password 参数 > 环境变量 WSD_DB_PASSWORD > 交互输入。
# 这样仓库里不出现明文密码，双击 建库.bat / 升级.bat 也能直接用。
if ([string]::IsNullOrEmpty($Password)) {
    $sec = Read-Host "请输入数据库 $User 的密码" -AsSecureString
    $Password = [Runtime.InteropServices.Marshal]::PtrToStringAuto(
                [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))
}
if ([string]::IsNullOrEmpty($Password)) {
    Write-Host "[错误] 未提供数据库密码，已退出。"
    exit 1
}

# 注意：本文件必须保存为「UTF-8 带 BOM」，
# 否则 PowerShell 5.1 会按 GBK 读取源码，里面的中文会变成乱码。
# 另外不要设置 [Console]::OutputEncoding —— 让输出跟随 cmd 的代码页(936)，
# 中文在 cmd 窗口里才显示正常。

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$sqlPath = Join-Path $scriptDir $SqlFile

Write-Host "============================================"
Write-Host "  温湿度监测系统 - 数据库脚本执行"
Write-Host "============================================"
Write-Host "  脚本文件  : $SqlFile"
Write-Host "  目标服务器: $Server"
Write-Host "  登录账号  : $User"
Write-Host ""

if (-not (Test-Path $sqlPath)) {
    Write-Host "[错误] 找不到 SQL 文件:"
    Write-Host "       $sqlPath"
    Write-Host "       请确认本脚本与 .sql 文件在同一个目录下。"
    exit 1
}

$content = [System.IO.File]::ReadAllText($sqlPath, [System.Text.Encoding]::UTF8)
$batches = [regex]::Split($content, '(?m)^\s*GO\s*$')

# 先数出真正要执行的段数（去掉空段），用于进度显示
$totalAll = 0
for ($i = 0; $i -lt $batches.Count; $i++) {
    if ($batches[$i].Trim() -ne '') { $totalAll++ }
}

# 先按参数指定的 Server 连接；如果用的是默认值 "." 且连不上，
# 就自动探测本机的其他 SQL 实例。
# 原因：SQL Server Express 默认装成【命名实例 SQLEXPRESS】，
#       此时必须用 Data Source=.\SQLEXPRESS，用 "."（默认实例）是连不上的。
function Try-Connect([string]$srv) {
    $cs = "Data Source=$srv;Initial Catalog=master;User Id=$User;Password=$Password;Connect Timeout=8"
    try {
        $cn = New-Object System.Data.SqlClient.SqlConnection $cs
        $cn.Open()
        return $cn
    } catch {
        return $null
    }
}

$conn = Try-Connect $Server
if (($null -eq $conn) -and ($Server -eq '.')) {
    $cands = @()
    try {
        $k = Get-Item 'HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL'
        foreach ($p in $k.GetValueNames()) {
            if ($p -eq 'MSSQLSERVER') { $cands += '.' } else { $cands += '.\' + $p }
        }
    } catch { }
    foreach ($x in @('.\SQLEXPRESS', '(local)', '.\MSSQLSERVER')) {
        if ($cands -notcontains $x) { $cands += $x }
    }
    foreach ($srv in $cands) {
        if ($srv -eq '.') { continue }
        $conn = Try-Connect $srv
        if ($null -ne $conn) {
            Write-Host ("[提示] 默认实例 '.' 连不上，已自动改用实例: " + $srv)
            $Server = $srv
            break
        }
    }
}

if ($null -eq $conn) {
    Write-Host ""
    Write-Host "[失败] 无法连接数据库"
    Write-Host "       请依次检查以下几点:"
    Write-Host "         1) SQL Server 服务是否已经启动"
    Write-Host "            （服务名可能是 MSSQLSERVER 或 SQLEXPRESS 实例）"
    Write-Host "         2) sa 账号的密码是否为 $Password"
    Write-Host "         3) 是否启用了【混合验证模式】（SQL Server 和 Windows 身份验证）"
    Write-Host "         4) 如果数据库装成了命名实例（如 SQLEXPRESS），"
    Write-Host "            请用记事本打开本文件，把开头的 Server 参数改掉，例如:"
    Write-Host "              [string]`$Server = '.\SQLEXPRESS'"
    exit 1
}
Write-Host "[1/2] 数据库连接成功"

$ok = 0
$fail = 0
$idx = 0
for ($i = 0; $i -lt $batches.Count; $i++) {
    $sql = $batches[$i].Trim()
    if ($sql -eq '') { continue }
    $idx++
    $cmd = New-Object System.Data.SqlClient.SqlCommand
    $cmd.Connection = $conn
    $cmd.CommandText = $sql
    $cmd.CommandTimeout = 120
    try {
        [void]$cmd.ExecuteNonQuery()
        $ok++
        Write-Host ("      [{0}/{1}] 成功" -f $idx, $totalAll)
    } catch {
        $fail++
        Write-Host ("      [{0}/{1}] 失败: {2}" -f $idx, $totalAll, $_.Exception.Message)
        break
    }
}

$conn.Close()

Write-Host ""
Write-Host "============================================"
if ($fail -eq 0) {
    Write-Host "  执行完成：共 $ok 段，全部成功"
    Write-Host "============================================"
} else {
    Write-Host "  执行中断：成功 $ok 段，在第 $idx 段出错"
    Write-Host "  本脚本可以重复执行，修好问题后重跑即可，"
    Write-Host "  不会破坏已经存在的数据。"
    Write-Host "============================================"
}
