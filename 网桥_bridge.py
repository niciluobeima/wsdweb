#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""
温湿度网桥 —— 串口/串口服务器 → WsdWeb 上报接口

  数据流：  MCU ──串口(JSON 行)──> 本程序 ──HTTP POST──> http://<服务器>:<端口>/BoxData
                                                         返回 "0x00" 即成功

  两种接法都支持（改下面的 SOURCE 即可）：
    SOURCE = 'serial'  MCU 串口直接接本机（USB 转 TTL / 自带串口）
    SOURCE = 'tcp'     串口服务器把串口转成 TCP，本程序当 TCP 客户端连它
                       （常见的 USR-TCP232 / CH9121 透传模式都用这种）

  用法：
    python 网桥_bridge.py                正常转发
    python 网桥_bridge.py --dry-run      只解析打印、不 POST（验证串口数据用）
    python 网桥_bridge.py --selftest     离线自测解析与转发逻辑（无硬件）

  依赖：串口模式需要 pyserial（pip install pyserial）；TCP 模式零依赖。
"""

import json
import logging
import logging.handlers
import os
import socket
import sys
import time
import urllib.error
import urllib.request

# ============================== 配置区（只改这里） ==============================

SOURCE = 'serial'                       # 'serial' 或 'tcp'

# --- 串口模式 ---
SERIAL_PORT = 'COM3'                    # 设备管理器里看到的端口号
SERIAL_BAUD = 115200                    # ⚠️ 必须与 MCU 一致，不一致会收到乱码

# --- TCP 模式（串口服务器透传）---
TCP_HOST = '192.168.1.243'
TCP_PORT = 8888

# --- 上报目标（WsdWeb 站点）---
TARGET_URL = 'http://192.168.1.50:86/BoxData'   # ← 改成现场服务器 IP 和端口

# --- 运行参数 ---
HTTP_TIMEOUT = 5                        # 单次上报超时（秒）
RETRY_TIMES = 2                         # 失败后立即重试次数
STATS_INTERVAL = 300                    # 多久打印一次统计（秒）
LOG_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), '网桥_bridge.log')

# ===============================================================================


logging.basicConfig(
    level=logging.INFO,
    format='%(asctime)s [%(levelname)s] %(message)s',
    datefmt='%Y-%m-%d %H:%M:%S',
)
log = logging.getLogger('bridge')
try:
    _fh = logging.handlers.RotatingFileHandler(
        LOG_FILE, maxBytes=1024 * 1024, backupCount=3, encoding='utf-8')
    _fh.setFormatter(logging.Formatter('%(asctime)s [%(levelname)s] %(message)s'))
    log.addHandler(_fh)
except Exception as exc:                                 # 日志文件写不了不影响转发
    log.warning('日志文件不可用（%s），只输出到控制台', exc)


# --------------------------------------------------------------------------- #
# 1. 数据源：串口 或 TCP
# --------------------------------------------------------------------------- #
def open_source():
    """返回一个带 read(n) 方法的对象；连不上就抛异常，由主循环重连。"""
    if SOURCE == 'serial':
        import serial                                    # 延迟导入：TCP 模式无需 pyserial
        ser = serial.Serial(SERIAL_PORT, SERIAL_BAUD, timeout=1)
        log.info('串口已打开：%s @ %d', SERIAL_PORT, SERIAL_BAUD)
        return ser
    if SOURCE == 'tcp':
        sock = socket.create_connection((TCP_HOST, TCP_PORT), timeout=5)
        sock.settimeout(1)
        log.info('已连接串口服务器：%s:%d', TCP_HOST, TCP_PORT)
        return sock
    raise ValueError("SOURCE 只能是 'serial' 或 'tcp'，当前值：%r" % SOURCE)


def read_chunk(src, size=512):
    """统一读取：串口和 socket 的 API 名字不同，这里抹平。"""
    if SOURCE == 'serial':
        return src.read(size)                            # 超时返回 b''
    try:
        return src.recv(size)
    except socket.timeout:
        return b''


# --------------------------------------------------------------------------- #
# 2. 从字节流里切出完整的 JSON 数组
#    为什么不能直接按 '\n' 切：串口偶发丢字节时换行会一起丢，按括号配对更稳
# --------------------------------------------------------------------------- #
def extract_arrays(buf):
    """buf 是字节串，返回 (完整报文列表, 剩余的字节串)"""
    text = buf.decode('ascii', 'ignore')
    out, i, n = [], 0, len(text)

    while i < n:
        start = text.find('[', i)
        if start < 0:
            return out, b''
        depth, in_str, esc, j = 0, False, False, start
        while j < n:
            ch = text[j]
            if in_str:
                if esc:
                    esc = False
                elif ch == '\\':
                    esc = True
                elif ch == '"':
                    in_str = False
            elif ch == '"':
                in_str = True
            elif ch == '[':
                depth += 1
            elif ch == ']':
                depth -= 1
                if depth == 0:
                    out.append(text[start:j + 1])
                    break
            j += 1
        if j >= n:                                       # 数组还没收全，等下一批
            # 注意：这里必须还回【字节串】，与入参类型保持一致，
            # 否则主循环下一轮 buf 会变成 str，再拼字节流就报 TypeError
            return out, text[start:].encode('ascii', 'ignore')
        i = j + 1
    return out, b''


def validate(payload):
    """只放行结构正确的报文：数组 + 每项含 BN/DT/V。返回 (是否合法, 说明)"""
    try:
        items = json.loads(payload)
    except Exception as exc:
        return False, 'JSON 解析失败：%s' % exc
    if not isinstance(items, list) or not items:
        return False, '不是非空数组'
    for it in items:
        if not isinstance(it, dict):
            return False, '元素不是对象'
        if not all(k in it for k in ('BN', 'DT', 'V')):
            return False, '元素缺 BN/DT/V 字段：%r' % it
    return True, '%d 个元素' % len(items)


# --------------------------------------------------------------------------- #
# 3. 上报
# --------------------------------------------------------------------------- #
def post(payload, dry_run=False):
    """成功返回 True。注意判断的是响应文本里的 '0x00'，不是 HTTP 状态码。"""
    if dry_run:
        log.info('[dry-run] 将上报：%s', payload)
        return True

    body = payload.encode('ascii')
    req = urllib.request.Request(
        TARGET_URL, data=body, method='POST',
        headers={'Content-Type': 'application/json', 'Content-Length': str(len(body))})

    for attempt in range(1, RETRY_TIMES + 2):
        try:
            with urllib.request.urlopen(req, timeout=HTTP_TIMEOUT) as resp:
                text = resp.read().decode('ascii', 'ignore')
            if '0x00' in text:
                return True
            log.error('服务器返回失败码：%r（报文 %s）', text.strip()[:40], payload)
            return False                                 # 0xFF 是服务器明确拒绝，重试没意义
        except urllib.error.HTTPError as exc:
            log.error('HTTP %s：%s', exc.code, exc.reason)
        except Exception as exc:
            log.warning('第 %d 次上报异常：%s', attempt, exc)
        if attempt <= RETRY_TIMES:
            time.sleep(1)

    # 不缓存补发：服务器按【收到时刻】记时间，补发旧数据会把实时值和时间搞错，
    # 实时性优先于完整性，丢一条记一条日志即可。
    log.error('上报失败已丢弃：%s', payload)
    return False


# --------------------------------------------------------------------------- #
# 4. 自测模式（没有硬件也能验证解析与转发链路）
# --------------------------------------------------------------------------- #
def selftest(dry_run=True):
    samples = [
        b'[{"BN":"1","DT":"3","V":25.3},{"BN":"1","DT":"4","V":53.3}]\r\n',
        b'[{"BN":"2","DT":"3","V":-5.3},{"BN":"2","DT":"4","V":45.0}]\r\n',
        b'[{"BN":"1","DT":"3","V":25.8},{"BN":"1","DT":"4","V":53.9}]' +   # 故意不带换行
        b'[{"BN":"3","DT":"7","V":1.0}]\r\n',                              # 非法 DT，应被放行但服务器忽略
        b'garbage-not-json\r\n',                                           # 应被拦下
        b'[{"BN":"1","DT":"3","V":26.',
    ]
    buf = b''
    ok = bad = 0
    for chunk in samples:
        buf += chunk
        arrays, buf = extract_arrays(buf)
        for payload in arrays:
            valid, why = validate(payload)
            if valid:
                ok += 1
                log.info('解析成功（%s）：%s', why, payload)
                post(payload, dry_run=dry_run)
            else:
                bad += 1
                log.warning('拦下非法报文：%s ← %s', payload, why)
    log.info('自测结束：合法 %d 条、拦下 %d 条；结尾残留半包 = %r（应留待续传）', ok, bad, buf)
    return bad == 0


# --------------------------------------------------------------------------- #
# 5. 主循环
# --------------------------------------------------------------------------- #
def run(dry_run=False):
    log.info('网桥启动：source=%s → %s%s', SOURCE, TARGET_URL,
             '（dry-run，不实际上报）' if dry_run else '')

    buf = b''
    ok = fail = 0
    last_stats = time.time()
    backoff = 1
    src = None

    while True:
        try:
            if src is None:
                src = open_source()
                buf = b''
                backoff = 1

            data = read_chunk(src)
            if not data:
                continue

            buf += data
            arrays, buf = extract_arrays(buf)
            for payload in arrays:
                valid, why = validate(payload)
                if not valid:
                    log.warning('非法报文被拦下：%s ← %s', payload, why)
                    continue
                if post(payload, dry_run=dry_run):
                    ok += 1
                else:
                    fail += 1

            buf = buf[-4096:]                            # 半包过长说明数据源异常，防内存膨胀

            if time.time() - last_stats >= STATS_INTERVAL:
                log.info('运行统计：成功 %d 条、失败 %d 条', ok, fail)
                last_stats = time.time()

        except KeyboardInterrupt:
            log.info('收到退出信号，已停止。成功 %d 条、失败 %d 条', ok, fail)
            break
        except Exception as exc:
            log.error('数据源异常：%s；%d 秒后重连', exc, backoff)
            try:
                if src is not None:
                    src.close()
            except Exception:
                pass
            src = None
            time.sleep(backoff)
            backoff = min(backoff * 2, 30)               # 指数退避，最多 30 秒


if __name__ == '__main__':
    if '--selftest' in sys.argv:
        sys.exit(0 if selftest() else 1)
    run(dry_run='--dry-run' in sys.argv)
