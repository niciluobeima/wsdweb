/*============================================================================
  WsdWeb 温湿度上报 —— MCU 侧示例（路线 B：串口 + 网桥）
  芯片：STC12C5A60S2（Keil C51）     网桥：见同目录 `网桥_bridge.py`

  ---------------------------------------------------------------------------
  这条路要做的只有一件事：
      MCU 把一行 JSON 从串口发出去（末尾 \r\n），网桥负责把它 POST 到
      http://<现场服务器IP>:<端口>/BoxData

      发出去的样子（一行，不能有换行）：
      [{"BN":"1","DT":"3","V":25.3},{"BN":"1","DT":"4","V":53.3}]
                                 ↑ 温度(℃)     ↑ 湿度(%RH)

      MCU 不需要懂 HTTP、不需要算 Content-Length、不需要解析响应 —— 这些
      全部由网桥程序做。这是这条路子最大的好处：固件只维护一行字符串。

  ---------------------------------------------------------------------------
  三个约束（照着做，别自己改）：
    1) 一个 BN 对应一台设备，必须与网页「设备管理」里的编号一致（现在 1、2）
    2) 温湿度各发一个元素：DT=3 温度、DT=4 湿度；只发一个也行（另一个不更新）
    3) 上报周期 10~30 秒。服务器「离线判定」默认 120 秒，周期太长界面会显示离线
============================================================================*/

#include <reg51.h>

#define REPORT_BN   1               /* ← 设备编号，跟网页保持一致 */

/*============================================================================
  一、STC12C5A60S2 串口1 初始化（用独立波特率发生器，不占用定时器1）

  波特率公式：BRT = 256 - Fosc / (32 × 波特率)
    晶振 11.0592MHz：9600→0xDC   19200→0xEE   38400→0xF7   115200→0xFD
    晶振 12MHz     ：9600→0xD9(误差0.16%)  115200 不建议（误差 8%）

  ⚠️ 网桥的波特率必须和这里一致，两边不一致的表现是"收到乱码/一堆问号"。
  ⚠️ 用 11.0592MHz 晶振，它就是为串口波特率整因而生的。
============================================================================*/
#define FOSC        11059200UL      /* ← 按你的实际晶振改 */
#define BAUD        115200UL        /* ← 建议 115200；长线或干扰大就降到 9600 */

#define BRT_VALUE   (256 - (FOSC / 32 / BAUD))

void uart_init(void)
{
    PCON &= 0x7F;                   /* 波特率不倍速（SMOD=0）            */
    SCON  = 0x50;                   /* 8 位数据、可变波特率、允许接收    */
    AUXR |= 0x04;                   /* 独立波特率发生器用 Fosc（即 1T）  */
    BRT   = (unsigned char)BRT_VALUE;
    AUXR |= 0x01;                   /* 串口1 的波特率源 = 独立波特率发生器 */
    AUXR |= 0x10;                   /* 启动独立波特率发生器              */
    /* ES = 1; */                  /* 本程序只发不收，不需要串口中断     */
}

/* 阻塞式发送一个字节：发完全程约 0.09ms @115200，不必用中断 */
void uart_send_byte(unsigned char c)
{
    SBUF = c;
    while (!TI);
    TI = 0;
}

void uart_send_str(const char *s)
{
    while (*s) uart_send_byte((unsigned char)*s++);
}

/*============================================================================
  二、组 JSON

  C51 里别用 sprintf("%f") —— 会把浮点库整个拖进来（几 KB ROM 和大量运算）。
  温湿度统一用「放大 10 倍的整数」传递：25.3℃ → 253，网桥原样转发，
  服务器端本来也只保留 1 位小数。
============================================================================*/
static unsigned char json[80];      /* 一台设备温+湿约 59 字节，余量充足 */

static unsigned char *put_str(unsigned char *p, const char *s)
{
    while (*s) *p++ = (unsigned char)*s++;
    return p;
}

static unsigned char *put_u16(unsigned char *p, unsigned int v)
{
    unsigned char tmp[5];
    signed char i = 0;

    if (v == 0) { *p++ = '0'; return p; }
    while (v) { tmp[i++] = (unsigned char)('0' + (v % 10)); v /= 10; }
    while (i--) *p++ = tmp[i];
    return p;
}

/* v10 = 实际值 × 10；负温度自动带负号（-5.3℃ → v10 = -53） */
static unsigned char *put_fixed1(unsigned char *p, int v10)
{
    if (v10 < 0) { *p++ = '-'; v10 = -v10; }
    p = put_u16(p, (unsigned int)(v10 / 10));
    *p++ = '.';
    *p++ = (unsigned char)('0' + (unsigned char)(v10 % 10));
    return p;
}

/* 组包：不要留空格，字符串越短串口占用时间越短 */
static unsigned char *build_report(unsigned char bn, int t10, int h10)
{
    unsigned char *p = json;

    p = put_str(p, "[{\"BN\":\"");
    p = put_u16(p, bn);
    p = put_str(p, "\",\"DT\":\"3\",\"V\":");
    p = put_fixed1(p, t10);

    p = put_str(p, "},{\"BN\":\"");
    p = put_u16(p, bn);
    p = put_str(p, "\",\"DT\":\"4\",\"V\":");
    p = put_fixed1(p, h10);

    p = put_str(p, "}]");
    *p = '\0';
    return json;
}

/*============================================================================
  三、往网桥发一行
============================================================================*/
void report_via_uart(unsigned char bn, int t10, int h10)
{
    unsigned char *p = build_report(bn, t10, h10);

    while (*p) uart_send_byte(*p++);
    uart_send_byte('\r');           /* 网桥按行切分，结尾必须是 \r\n */
    uart_send_byte('\n');
}

/*============================================================================
  四、周期调度

  用定时器做 1 秒时基，到点就发。不要用软件延时死等 —— 一包 59 字节
  @115200 约 5ms、@9600 约 61ms，用 delay 会把 Modbus 轮询节奏打乱。
============================================================================*/
#define REPORT_INTERVAL_SEC  10     /* 建议 10~30 秒 */

static unsigned int g_tick = 0;

void timer0_init_1s(void)           /* 1ms 中断，累加到 1000 次 = 1 秒 */
{
    TMOD &= 0xF0;
    TMOD |= 0x01;                   /* 定时器0，模式1（16 位） */
    TH0 = 0xFC; TL0 = 0x18;         /* 1ms @11.0592MHz（约值，按需微调） */
    ET0 = 1;
    TR0 = 1;
    EA  = 1;
}

void timer0_isr(void) interrupt 1
{
    static unsigned int ms = 0;

    TH0 = 0xFC; TL0 = 0x18;

    if (++ms >= 1000) { ms = 0; g_tick++; }
}

/* 主循环里调用：到点就读一次传感器并发出去 */
void report_task(void)
{
    static unsigned int last_tick = 0;
    int t10, h10;                   /* 放大 10 倍的整数 */

    if (g_tick - last_tick < REPORT_INTERVAL_SEC) return;
    last_tick = g_tick;

    /* ↓↓↓ 换成你现有的取值方式：Modbus 轮询结果 / 传感器寄存器 ↓↓↓ */
    t10 = modbus_get_temperature_x10();
    h10 = modbus_get_humidity_x10();

    report_via_uart(REPORT_BN, t10, h10);
}

void main(void)
{
    uart_init();
    timer0_init_1s();

    /* modbus_init();  ← 你现有的 RS-485 轮询初始化 */

    while (1) {
        /* modbus_poll();      ← 你现有的轮询，取回温湿度存到全局变量 */
        report_task();
    }
}

/*============================================================================
  五、共用同一个串口时的注意事项（重要，先确认你的板子属于哪种）

  STC12C5A60S2 只有 **1 个硬件串口**。如果你现在的 RS-485 轮询也是走
  UART1（配 485 收发器），那么"给网桥的 JSON"和"给传感器的 Modbus 报文"
  会共用这一对 TX/RX，必须分时，否则两边互相串数据：

    · 方案 1（推荐）：另加一路软件串口（或换双串口芯片如 STC15W4K）专供网桥
    · 方案 2：共用时严格分时 —— 先拉低 485 的 DE（只收不发）再发 JSON；
      Modbus 请求期间绝不要发 JSON。即"轮询一个周期结束、485 已释放"才发
    · 方案 3：Modbus 轮询和 JSON 上报挂在同一个循环的不同时间片，
      用一个状态机保证同一时刻只有一个在占用串口

  如果 485 收发器是"发送使能=高"的常见接法，发 JSON 前务必确认 DE 处于
  接收态（否则 JSON 会被打进 485 总线，传感器可能误响应）。
============================================================================*/
