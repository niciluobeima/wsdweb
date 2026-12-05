# -*- coding: utf-8 -*-
"""
WsdWeb 传感器数据模拟（1 分钟）。

只往现有两台设备（编号 1、2）注入数据，不新增设备：
  - POST /BoxData 到 127.0.0.1:86（Host: localhost，即 VS 里运行的站点）
  - 每秒一轮，每台设备上报 温度(DT=3) + 湿度(DT=4)
  - 数值保持正常区间（温度 25~26℃、湿度 53~57%）
  - 用 http.client 直连，避免走本机 HTTP 代理
"""
import http.client
import json
import os
import random
import subprocess
import time

HOST, PORT, HOSTHDR = "127.0.0.1", 86, "localhost"
DEVICE_BNS = ["1", "2"]
DURATION = 60          # 秒
INTERVAL = 1.0

SQLCMD = r"C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\sqlcmd.exe"
# sa 密码从环境变量取，避免明文密码进仓库
# Windows CMD:  set WSD_DB_PASSWORD=你的密码
# PowerShell :  $env:WSD_DB_PASSWORD="你的密码"
DB_PASSWORD = os.environ.get("WSD_DB_PASSWORD", "")
if not DB_PASSWORD:
    raise SystemExit("未设置环境变量 WSD_DB_PASSWORD（数据库 sa 密码），设置后再运行。")
SQL_ARGS = ["-S", ".", "-d", "WsdDb", "-U", "sa", "-P", DB_PASSWORD, "-W", "-s", "|"]


def run_sql(query):
    p = subprocess.run([SQLCMD] + SQL_ARGS + ["-Q", "SET NOCOUNT ON; " + query],
                       capture_output=True, timeout=30)
    out = p.stdout.decode("gbk", "replace") if p.stdout else ""
    return [ln for ln in out.splitlines() if ln.strip()]


def send_packet():
    items = []
    for bn in DEVICE_BNS:
        items.append({"BN": bn, "DT": "3", "V": round(random.uniform(25.0, 26.0), 1)})
        items.append({"BN": bn, "DT": "4", "V": round(random.uniform(53.0, 57.0), 1)})
    body = json.dumps(items).encode("utf-8")
    try:
        c = http.client.HTTPConnection(HOST, PORT, timeout=5)
        c.request("POST", "/BoxData", body=body,
                  headers={"Content-Type": "application/json; charset=utf-8", "Host": HOSTHDR})
        r = c.getresponse()
        return len(items), r.status, r.read().decode("utf-8", "replace").strip()
    except Exception as e:
        return 0, None, "ERROR: %r" % e


def main():
    print("开始 1 分钟模拟：设备 %s → http://%s:%d/BoxData（Host: %s）"
          % (DEVICE_BNS, HOST, PORT, HOSTHDR))
    start = time.time()
    sent = ok = rounds = fail = 0
    while time.time() - start < DURATION:
        n, code, resp = send_packet()
        rounds += 1
        sent += n
        if code == 200 and resp == "0x00":
            ok += n
        else:
            fail += 1
        el = time.time() - start
        if rounds % 15 == 0:
            print("  [%2ds] 已发 %d 条, 成功 %d 条, 失败轮次 %d" % (el, sent, ok, fail))
        time.sleep(INTERVAL)

    print("\n模拟结束：耗时 %.1fs，共 %d 轮、%d 条，成功 %d 条，失败轮次 %d"
          % (time.time() - start, rounds, sent, ok, fail))

    print("\n--- 实时表（最新值）---")
    for ln in run_sql("SELECT DeviceNumber, Temperature, Humidity, LastUpdateDate "
                      "FROM dbo.DeviceRealtime ORDER BY DeviceNumber;"):
        print("  " + ln)
    print("--- 设备总数（应为 2）---")
    for ln in run_sql("SELECT COUNT(*) FROM dbo.Device;"):
        print("  " + ln)
    print("--- 最近 1 分钟写入的历史条数 ---")
    for ln in run_sql("SELECT DeviceNumber, COUNT(*) AS Cnt, MAX(AddedDate) AS Latest "
                      "FROM dbo.DeviceData WHERE AddedDate > DATEADD(MINUTE,-1,GETDATE()) "
                      "GROUP BY DeviceNumber ORDER BY DeviceNumber;"):
        print("  " + ln)


if __name__ == "__main__":
    main()
