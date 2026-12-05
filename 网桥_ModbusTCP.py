#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""
温湿度网桥 —— Modbus TCP 轮询  →  WsdWeb 上报接口

  数据流：
      STC12 温湿度板         网口转接板              本程序                WsdWeb
      (Modbus TCP 从站)  ←串口→  (TCP Server 透传)  ←TCP→  轮询读寄存器  →  POST /BoxData
                                                          寄存器0=温度              返回 "0x00"
                                                          寄存器1=湿度

  与旧版 网桥_bridge.py 的区别：旧版是"MCU 主动吐 JSON 文本流"，本版是
  "MCU 当 Modbus 从站、由本程序主动去问"。同一块板子两种模式都支持，
  但 ModbusTCP.c 走的是本版这条路（被动应答）。

  用法：
    python 网桥_ModbusTCP.py                正常运行
    python 网桥_ModbusTCP.py --dry-run      只读寄存器并打印，不 POST
    python 网桥_ModbusTCP.py --selftest     离线自测（自动起假从站+假服务器，无硬件）

  依赖：无 —— 只用标准库。
"""

import json
import logging
import logging.handlers
import os
import socket
import struct
import sys
import threading
import time
import urllib.error
import urllib.request

# ============================== 配置区（只改这里） ==============================

# 现场设备清单
#   bn   = WsdWeb「设备管理」里的设备编号（对应数据库 Device.DeviceNo）
#   host = 网口转接板的 IP；port = 转接板的 TCP 端口；unit = MCU 的 Modbus 从站地址
DEVICES = [
    {'bn': '1', 'host': '192.168.1.101', 'port': 502, 'unit': 1},
    # {'bn': '2', 'host': '192.168.1.102', 'port': 502, 'unit': 1},
]

# WsdWeb 站点地址（改成现场服务器的 IP 和端口）
TARGET_URL = 'http://192.168.1.50:86/BoxData'

# --- 运行参数 ---
POLL_INTERVAL = 2.0        # 轮询周期（秒）。须明显小于 WsdWeb 的离线判定阈值（默认 120 秒）
SOCK_TIMEOUT = 3.0         # Modbus 读写超时（秒）
HTTP_TIMEOUT = 5           # 单次上报超时（秒）
RETRY_TIMES = 2            # 上报失败后立即重试次数
STATS_INTERVAL = 300       # 多久打印一次统计（秒）

# --- 寄存器定义（与 ModbusTCP.h / main.c 一致，一般不用改）---
REG_TEMP = 0               # 温度，单位 0.1℃，int16 有符号
REG_HUMI = 1               # 湿度，单位 0.1%RH

DB_TEMP = '3'              # WsdWeb 协议里 DT=3 表示温度
DB_HUMI = '4'              # DT=4 表示湿度

LOG_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), '网桥_modbus.log')

# ===============================================================================


logging.basicConfig(level=logging.INFO,
                    format='%(asctime)s [%(levelname)s] %(message)s',
                    datefmt='%Y-%m-%d %H:%M:%S')
log = logging.getLogger('bridge')
try:
    _fh = logging.handlers.RotatingFileHandler(
        LOG_FILE, maxBytes=1024 * 1024, backupCount=3, encoding='utf-8')
    _fh.setFormatter(logging.Formatter('%(asctime)s [%(levelname)s] %(message)s'))
    log.addHandler(_fh)
except Exception as exc:                       # 日志写不了不影响转发
    log.warning('日志文件不可用（%s），只输出到控制台', exc)

# 内网环境，显式绕开系统代理（否则 Windows 上的 http_proxy 会把内网请求也劫走）
_OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))


# --------------------------------------------------------------------------- #
# 1. Modbus TCP 客户端（一个设备一条长连接）
# --------------------------------------------------------------------------- #
class ModbusLink(object):
    """只管"连上、按帧收发、断了重连"。请求严格串行，不并发。"""

    def __init__(self, host, port, unit):
        self.host = host
        self.port = port
        self.unit = unit
        self.sock = None
        self.tid = 0

    # ---- 连接管理 ----
    def connect(self):
        self.close()
        self.sock = socket.create_connection((self.host, self.port), timeout=SOCK_TIMEOUT)
        self.sock.settimeout(SOCK_TIMEOUT)
        log.info('已连接 %s:%d（从站 %d）', self.host, self.port, self.unit)

    def close(self):
        if self.sock is not None:
            try:
                self.sock.close()
            except Exception:
                pass
            self.sock = None

    def _recv_exact(self, n):
        """TCP 是字节流，必须循环收够 n 个字节；只按帧长请求，不会多吃下一帧。"""
        buf = b''
        while len(buf) < n:
            chunk = self.sock.recv(n - len(buf))
            if not chunk:
                raise IOError('连接被对端关闭')
            buf += chunk
        return buf

    # ---- 读保持寄存器 ----
    def read_holding(self, addr, qty):
        if self.sock is None:
            self.connect()

        self.tid = (self.tid + 1) & 0xFFFF
        req = struct.pack('>HHHBBHH', self.tid, 0, 6, self.unit, 0x03, addr, qty)
        self.sock.sendall(req)

        head = self._recv_exact(9)               # TID(2)+PID(2)+LEN(2)+UID(1)+FC(1)+BC(1)
        if head[0:2] != struct.pack('>H', self.tid):
            raise IOError('事务号不匹配（收到 %s），帧可能错位' % head[0:2].hex())
        if head[7] & 0x80:                       # 异常应答：FC 最高位置 1
            raise IOError('Modbus 异常码 0x%02X' % head[8])
        n = head[8]                              # 数据字节数
        data = self._recv_exact(n) if n else b''
        return list(struct.unpack('>%dh' % (n // 2), data))


# --------------------------------------------------------------------------- #
# 2. 上报
# --------------------------------------------------------------------------- #
def post(payload, dry_run=False, url=None):
    """成功返回 True。判据是响应文本里含 '0x00'，不是 HTTP 状态码。"""
    if dry_run:
        log.info('[dry-run] 将上报：%s', payload)
        return True

    body = payload.encode('utf-8')
    req = urllib.request.Request(
        url or TARGET_URL, data=body, method='POST',
        headers={'Content-Type': 'application/json', 'Content-Length': str(len(body))})

    for attempt in range(1, RETRY_TIMES + 2):
        try:
            with _OPENER.open(req, timeout=HTTP_TIMEOUT) as resp:
                text = resp.read().decode('ascii', 'ignore')
            if '0x00' in text:
                return True
            # 0xFF 是服务器明确拒绝，立刻重试没意义
            log.error('服务器返回失败码：%r（报文 %s）', text.strip()[:40], payload)
            return False
        except urllib.error.HTTPError as exc:
            log.error('HTTP %s：%s', exc.code, exc.reason)
        except Exception as exc:
            log.warning('第 %d 次上报异常：%s', attempt, exc)
        if attempt <= RETRY_TIMES:
            time.sleep(1)

    # 不缓存补发：服务器按【收到时刻】记时间，补发旧数据会把实时值和时间搞错
    log.error('上报失败已丢弃：%s', payload)
    return False


# --------------------------------------------------------------------------- #
# 3. 取一轮数据
# --------------------------------------------------------------------------- #
def poll_once(links, devices=None, dry_run=False, url=None):
    """遍历所有设备读寄存器，拼成一份 JSON 一次性上报。返回 (是否成功, 报文)"""
    devices = DEVICES if devices is None else devices
    items = []

    for cfg in devices:
        key = cfg['bn']
        link = links.get(key)
        if link is None:
            link = ModbusLink(cfg['host'], cfg['port'], cfg['unit'])
            links[key] = link
        try:
            t_raw, h_raw = link.read_holding(REG_TEMP, 2)      # 一次读回温湿度
            temp = round(t_raw / 10.0, 1)
            humi = round(h_raw / 10.0, 1)
            log.debug('设备 %s：温度 %.1f℃  湿度 %.1f%%RH', key, temp, humi)
            items.append({'BN': key, 'DT': DB_TEMP, 'V': temp})
            items.append({'BN': key, 'DT': DB_HUMI, 'V': humi})
        except Exception as exc:
            log.error('设备 %s（%s:%d）读取失败：%s —— 断开重连',
                      key, cfg['host'], cfg['port'], exc)
            link.close()

    if not items:
        return False, ''

    payload = json.dumps(items, ensure_ascii=False, separators=(',', ':'))
    return post(payload, dry_run=dry_run, url=url), payload


# --------------------------------------------------------------------------- #
# 4. 离线自测：本机起假从站 + 假 WsdWeb，端到端验证
# --------------------------------------------------------------------------- #
class FakeSlave(threading.Thread):
    """模拟 MCU：收到标准 Modbus TCP 读请求就回两个寄存器。"""

    def __init__(self, port, values):
        threading.Thread.__init__(self)
        self.daemon = True
        self.port = port
        self.values = values
        self.ready = threading.Event()

    def run(self):
        srv = socket.socket()
        srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        srv.bind(('127.0.0.1', self.port))
        srv.listen(1)
        self.ready.set()
        conn, _ = srv.accept()
        try:
            while True:
                head = b''
                while len(head) < 12:
                    ch = conn.recv(12 - len(head))
                    if not ch:
                        return
                    head += ch
                tid, addr, qty = head[0:2], (head[8] << 8) | head[9], head[11]
                fc = head[7]
                body = b''.join(struct.pack('>h', self.values[addr + i]) for i in range(qty))
                resp = (tid + b'\x00\x00' + struct.pack('>H', 3 + len(body)) +
                        bytes([1, fc, len(body)]) + body)
                conn.sendall(resp)
        finally:
            conn.close()
            srv.close()


class FakeWsdWeb(threading.Thread):
    """模拟 WsdWeb 的 /BoxData：记下收到的报文，回 '0x00'。"""

    def __init__(self, port):
        threading.Thread.__init__(self)
        self.daemon = True
        self.port = port
        self.received = []
        self.ready = threading.Event()

    def run(self):
        from http.server import BaseHTTPRequestHandler, HTTPServer

        outer = self

        class H(BaseHTTPRequestHandler):
            def do_POST(self):
                n = int(self.headers.get('Content-Length', 0))
                outer.received.append((self.path, self.rfile.read(n).decode('utf-8')))
                self.send_response(200)
                self.send_header('Content-Type', 'text/plain')
                self.end_headers()
                self.wfile.write(b'0x00')

            def log_message(self, *a):
                pass

        httpd = HTTPServer(('127.0.0.1', self.port), H)
        self.ready.set()
        httpd.handle_request()
        httpd.server_close()


def selftest():
    SLAVE_PORT, WEB_PORT = 15020, 15021
    slave = FakeSlave(SLAVE_PORT, values=[253, 586])       # 25.3℃ / 58.6%RH
    web = FakeWsdWeb(WEB_PORT)
    slave.start()
    web.start()
    slave.ready.wait(3)
    web.ready.wait(3)

    devices = [{'bn': '1', 'host': '127.0.0.1', 'port': SLAVE_PORT, 'unit': 1}]
    ok, payload = poll_once({}, devices=devices,
                            url='http://127.0.0.1:%d/BoxData' % WEB_PORT)

    print()
    print('=' * 70)
    print('离线自测结果')
    print('=' * 70)
    print('  上报是否成功：', ok)
    print('  发出的报文  ：', payload)

    expect = '[{"BN":"1","DT":"3","V":25.3},{"BN":"1","DT":"4","V":58.6}]'
    passed = True

    if payload != expect:
        print('  X 报文与预期不符')
        print('    预期：', expect)
        passed = False
    else:
        print('  OK 报文格式正确')

    if not web.received:
        print('  X 假 WsdWeb 没收到任何请求')
        passed = False
    else:
        path, body = web.received[0]
        print('  OK 服务端收到：%s  %s' % (path, body))
        if path != '/BoxData':
            print('  X 路径不对')
            passed = False
        if json.loads(body) != json.loads(expect):
            print('  X 服务端收到的内容与预期不符')
            passed = False

    print()
    print('  结论：', '全部通过' if passed else '存在失败项')
    return passed


# --------------------------------------------------------------------------- #
# 5. 主循环
# --------------------------------------------------------------------------- #
def run(dry_run=False):
    log.info('网桥启动：%d 台设备 → %s%s', len(DEVICES), TARGET_URL,
             '（dry-run，不实际上报）' if dry_run else '')

    links = {}
    ok = fail = 0
    last_stats = time.time()

    while True:
        started = time.time()
        try:
            good, payload = poll_once(links, dry_run=dry_run)
            if good:
                ok += 1
            elif payload:
                fail += 1
        except KeyboardInterrupt:
            log.info('收到退出信号，已停止。成功 %d 轮、失败 %d 轮', ok, fail)
            break
        except Exception as exc:
            log.error('轮询异常：%s', exc)
            fail += 1

        if time.time() - last_stats >= STATS_INTERVAL:
            log.info('运行统计：成功 %d 轮、失败 %d 轮', ok, fail)
            last_stats = time.time()

        # 扣掉本轮耗时，保持稳定节奏
        time.sleep(max(0.05, POLL_INTERVAL - (time.time() - started)))


if __name__ == '__main__':
    if '--selftest' in sys.argv:
        sys.exit(0 if selftest() else 1)
    run(dry_run='--dry-run' in sys.argv)
