// WSD 实时监控看板
// 依赖接口（均为只读，不改动设备通讯协议）：
//   GET /Home/GetRealtime        实时温湿度 + 设备在线状态
// 说明：按现场要求，本页只展示每台设备的实时温湿度数值与在线状态，
//       不再展示统计卡 / 趋势图 / 概览仪表盘 / 报警信息。
(function () {
    'use strict';

    // 站点根路径（由 _Layout 注入，虚拟目录部署时形如 "/wsd/"）。
    var BASE = window.WSD_BASE || '/';

    var POLL_INTERVAL = 1000;          // 实时数据轮询间隔（每秒）——温湿度秒级刷新

    var lastDevices = [];
    var curFilter = 'all';

    // ----------------------------------------------------------- 工具
    function $(id) { return document.getElementById(id); }

    function fmt(v) {
        if (v === null || v === undefined || v === '' || isNaN(v)) return '--';
        return (Math.round(Number(v) * 10) / 10).toFixed(1);
    }
    function esc(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
            return ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c];
        });
    }
    function get(url, ok) {
        var xhr = new XMLHttpRequest();
        xhr.open('GET', BASE + url, true);
        xhr.onreadystatechange = function () {
            if (xhr.readyState !== 4) return;
            if (xhr.status === 200) {
                try { ok(JSON.parse(xhr.responseText)); } catch (e) { ok(null); }
            } else { ok(null); }
        };
        xhr.send();
    }

    // ----------------------------------------------------------- 图标式卡片
    // 温湿度用「图标本身」可视化，不再用纯数字堆叠：
    //   温度 → 温度计图标，水银柱高度 = 温度占量程比例（0~50℃）
    //   湿度 → 水滴图标，  水位高度   = 湿度占量程比例（0~100%）
    // 图标在每次轮询时按最新数值重算，天然随实时数据变化。
    var TEMP_MIN = 0, TEMP_MAX = 50;
    var HUMI_MIN = 0, HUMI_MAX = 100;
    var svgSeq = 0;

    function pct(v, min, max) {
        var n = Number(v);
        if (v === null || v === undefined || v === '' || isNaN(n)) return 0;
        return Math.max(0, Math.min(1, (n - min) / (max - min)));
    }

    // 温度计（管体 + 水银柱 + 球泡 + 刻度）
    function thermometerSvg(v) {
        var p = pct(v, TEMP_MIN, TEMP_MAX);
        var top = 6, bottom = 84, h = bottom - top;
        var fillH = h * p;
        return '<svg class="env-icon" viewBox="0 0 44 100" role="img" aria-hidden="true">' +
            '<rect x="16" y="' + top + '" width="12" height="' + h + '" rx="6" class="ico-track"/>' +
            '<rect x="18.5" y="' + (bottom - fillH).toFixed(1) + '" width="7" height="' + fillH.toFixed(1) + '" rx="3.5" class="ico-temp"/>' +
            '<circle cx="22" cy="86" r="11" class="ico-bulb"/>' +
            '<circle cx="22" cy="86" r="8" class="ico-temp"/>' +
            '<line x1="31" y1="22" x2="36" y2="22" class="ico-tick"/>' +
            '<line x1="31" y1="40" x2="36" y2="40" class="ico-tick"/>' +
            '<line x1="31" y1="58" x2="36" y2="58" class="ico-tick"/>' +
            '</svg>';
    }

    // 水滴（轮廓裁剪出水位）
    function dropletSvg(v) {
        var p = pct(v, HUMI_MIN, HUMI_MAX);
        var top = 8, bottom = 76, h = bottom - top;
        var waterTop = bottom - h * p;
        var id = 'wsdDrop' + (++svgSeq);
        var d = 'M22 8 C 30 26, 38 44, 38 60 A 16 16 0 1 1 6 60 C 6 44, 14 26, 22 8 Z';
        return '<svg class="env-icon" viewBox="0 0 44 100" role="img" aria-hidden="true">' +
            '<defs><clipPath id="' + id + '"><path d="' + d + '"/></clipPath></defs>' +
            '<path d="' + d + '" class="ico-drop-bg"/>' +
            '<rect x="0" y="' + waterTop.toFixed(1) + '" width="44" height="' + (100 - waterTop).toFixed(1) + '" class="ico-humi" clip-path="url(#' + id + ')"/>' +
            '<path d="' + d + '" fill="none" class="ico-edge"/>' +
            '</svg>';
    }

    function metricHtml(svg, v, unit, cls, label) {
        return '<div class="env-metric ' + cls + '">' + svg +
            '<b class="env-num">' + fmt(v) + '<em>' + unit + '</em></b>' +
            '<span class="env-label">' + label + '</span>' +
            '</div>';
    }

    function cardHtml(d) {
        var on = !!d.isOnline;
        var cls = 'env-card' + (on ? '' : ' offline');
        var name = d.deviceName || ('设备 ' + d.deviceNumber);
        // 离线时不再显示最后一次上报的残留值 —— 那是历史数据，不是实时数据。
        // 传 null 给格式化函数，数值位会显示 "--"，图标的水银柱/水位也归零。
        var temp = on ? d.temperature : null;
        var humi = on ? d.humidity : null;

        return '<div class="' + cls + '">' +
            '<div class="env-card-head">' +
              '<span class="device-name">' + esc(name) + '</span>' +
              '<span class="device-state"><i></i>' + (on ? '在线' : '离线') + '</span>' +
            '</div>' +
            '<div class="env-card-body">' +
              metricHtml(thermometerSvg(temp), temp, '℃', 'temp', '温度') +
              metricHtml(dropletSvg(humi), humi, '%RH', 'humi', '湿度') +
            '</div>' +
            '<div class="env-card-foot">' +
              '<span class="env-no">NO.' + d.deviceNumber + '</span>' +
              '<span class="env-loc' + (d.location ? '' : ' muted') + '">' +
                esc(d.location || '未设置位置') + '</span>' +
            '</div>' +
            '</div>';
    }

    function applyFilter(list) {
        if (curFilter === 'all') return list;
        return list.filter(function (d) {
            if (curFilter === 'online') return !!d.isOnline;
            if (curFilter === 'offline') return !d.isOnline;
            return true;
        });
    }

    // ----------------------------------------------------------- 实时数据
    function renderRealtime(list) {
        if (!list) {
            $('deviceCards').innerHTML = '<div class="dash-empty dash-error">数据获取失败</div>';
            return;
        }
        lastDevices = list;

        $('deviceCountText').textContent = '共 ' + list.length + ' 台设备';

        var shown = applyFilter(list);
        $('deviceCards').innerHTML = shown.length
            ? shown.map(cardHtml).join('')
            : '<div class="dash-empty">该筛选条件下暂无设备</div>';
    }

    // ----------------------------------------------------------- 筛选 Tab
    function bindTabs() {
        var tabs = document.querySelectorAll('.mini-tab');
        Array.prototype.forEach.call(tabs, function (tab) {
            tab.addEventListener('click', function () {
                Array.prototype.forEach.call(tabs, function (t) { t.classList.remove('active'); });
                tab.classList.add('active');
                curFilter = tab.getAttribute('data-filter') || 'all';
                renderRealtime(lastDevices);
            });
        });
    }

    // ----------------------------------------------------------- 启动
    function init() {
        bindTabs();

        function tick() {
            get('Home/GetRealtime', renderRealtime);
        }

        tick();
        setInterval(tick, POLL_INTERVAL);
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
