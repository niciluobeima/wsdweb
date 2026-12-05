# -*- coding: utf-8 -*-
"""
针对 WsdWeb（localhost:8080）的 5 分钟传感器数据模拟脚本。

只对现有设备编号 1、2 注入数据，绝不新增设备：
  - POST /BoxData（该接口匿名可访问，无需登录）
  - 每秒一轮，每台设备上报 温度(DT=3) + 湿度(DT=4) 各一条
  - 数值保持在正常区间（温度 25~26℃，湿度 53~57%），不触发报警
  - 每 30 秒用 sqlcmd 直查库确认 DeviceRealtime 在刷新、DeviceData 在累积
  - 运行结束时输出统计结论
"""
import json
import os
import random
import subprocess
import time
import urllib.request

BASE_URL = "http://localhost:8080/BoxData"
DEVICE_BNS = ["1", "2"]          # 仅现有两台设备
DURATION_SECONDS = 300           # 5 分钟
SEND_INTERVAL = 1.0              # 每秒一轮
CHECK_INTERVAL = 30              # 每 30 秒查一次库

SQLCMD = r"C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\sqlcmd.exe"
# sa 密码从环境变量取，避免明文密码进仓库
# Windows CMD:  set WSD_DB_PASSWORD=你的密码
# PowerShell :  $env:WSD_DB_PASSWORD="你的密码"
DB_PASSWORD = os.environ.get("WSD_DB_PASSWORD", "")
if not DB_PASSWORD:
    raise SystemExit("未设置环境变量 WSD_DB_PASSWORD（数据库 sa 密码），设置后再运行。")
SQL_ARGS = ["-S", ".", "-d", "WsdDb", "-U", "sa", "-P", DB_PASSWORD, "-W", "-s", "|"]


def run_sql(query):
    """执行查询, 返回行列表(每行是字符串列表)。sqlcmd 输出为 GBK。"""
    p = subprocess.run(
        [SQLCMD] + SQL_ARGS + ["-Q", "SET NOCOUNT ON; " + query],
        capture_output=True, timeout=30)
    out = p.stdout.decode("gbk", "replace") if p.stdout else ""
    err = p.stderr.decode("gbk", "replace") if p.stderr else ""
    if p.returncode != 0:
        print("[SQL ERROR]", err.strip())
        return []
    lines = [ln for ln in out.splitlines() if ln.strip()]
    rows = []
    for ln in lines:
        rows.append(ln.split("|"))
    return rows


def send_packet():
    """POST /BoxData, 返回 (成功条数, 响应文本)。"""
    items = []
    for bn in DEVICE_BNS:
        temp = round(random.uniform(25.0, 26.0), 1)     # 阈值 10~30
        humi = round(random.uniform(53.0, 57.0), 1)     # 阈值 30~70
        items.append({"BN": bn, "DT": "3", "V": temp})
        items.append({"BN": bn, "DT": "4", "V": humi})
    body = json.dumps(items).encode("utf-8")
    req = urllib.request.Request(BASE_URL, data=body, method="POST")
    req.add_header("Content-Type", "application/json; charset=utf-8")
    try:
        with urllib.request.urlopen(req, timeout=5) as resp:
            text = resp.read().decode("utf-8", "replace").strip()
            return len(items), text
    except Exception as ex:
        return 0, "ERROR: " + str(ex)


def check_db():
    """查实时表与历史表的最新时间, 确认数据在流动。"""
    print("  [库检查] ---")
    rows = run_sql(
        "SELECT TOP 5 d.DeviceNumber, r.Temperature, r.Humidity, "
        "r.LastUpdateDate FROM dbo.DeviceRealtime r "
        "JOIN dbo.Device d ON d.DeviceNumber = r.DeviceNumber "
        "ORDER BY r.LastUpdateDate DESC;")
    for r in rows:
        print("  [实时]", r)
    rows = run_sql(
        "SELECT DeviceNumber, COUNT(*) AS Cnt, MAX(AddedDate) AS Latest "
        "FROM dbo.DeviceData "
        "WHERE AddedDate > DATEADD(MINUTE,-1,GETDATE()) "
        "GROUP BY DeviceNumber ORDER BY DeviceNumber;")
    for r in rows:
        print("  [历史]", r)


def main():
    print("开始 5 分钟模拟：设备 %s，目标 %s，每 %ss 一轮"
          % (DEVICE_BNS, BASE_URL, SEND_INTERVAL))
    start = time.time()
    total_sent = 0
    total_ok = 0
    bad = 0
    loop = 0
    next_check = start + CHECK_INTERVAL
    while time.time() - start < DURATION_SECONDS:
        sent, resp = send_packet()
        loop += 1
        total_sent += sent
        if sent and resp == "0x00":
            total_ok += sent
        else:
            bad += 1
            print("[失败] 第%d轮 响应=%s" % (loop, resp))
        now = time.time()
        if now >= next_check:
            print("[%ds] 已发 %d 条, 成功 %d 条, 失败轮次 %d"
                  % (int(now - start), total_sent, total_ok, bad))
            check_db()
            next_check = now + CHECK_INTERVAL
        time.sleep(SEND_INTERVAL)
    print("模拟结束：耗时 %.1fs，共发 %d 条，成功 %d 条，失败轮次 %d"
          % (time.time() - start, total_sent, total_ok, bad))
    check_db()


if __name__ == "__main__":
    main()
