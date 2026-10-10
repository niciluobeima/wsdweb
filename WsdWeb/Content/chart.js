// 历史数据曲线图
// 从 canvas 的 data-* 属性读取查询参数，AJAX 取数后绘制温/湿度双线。
//
// 关于自适应：原来 canvas 固定 1180×420，容器比它宽时右侧就空一大块。
// 这里改为按容器实际宽度重算画布尺寸，并按 devicePixelRatio 放大，
// 保证高分屏下线条和文字依然清晰。
(function () {
    'use strict';

    var canvas, ctx, lastRows = null;

    var COLOR_TEMP = '#e11d48';
    var COLOR_HUMI = '#2563eb';
    var COLOR_GRID = '#eef2f7';
    var COLOR_AXIS = '#93a1b3';

    function base() { return window.WSD_BASE || '/'; }

    /** 画布可用的逻辑尺寸（CSS 像素） */
    function logicalSize() {
        var host = canvas.parentNode;
        var cs = window.getComputedStyle(host);
        var pad = (parseFloat(cs.paddingLeft) || 0) + (parseFloat(cs.paddingRight) || 0);
        var w = Math.max(320, Math.floor(host.clientWidth - pad));
        // 高度跟着宽度走：宽屏不至于拉成一条细线，窄屏也不会太高
        var h = Math.max(260, Math.min(430, Math.round(w * 0.30)));
        return { w: w, h: h };
    }

    /** 按容器尺寸重建画布后备缓冲，返回逻辑尺寸 */
    function applySize() {
        var size = logicalSize();
        var dpr = window.devicePixelRatio || 1;

        canvas.style.width = size.w + 'px';
        canvas.style.height = size.h + 'px';
        canvas.width = Math.round(size.w * dpr);
        canvas.height = Math.round(size.h * dpr);

        // 画布尺寸变化后上下文会被重置，必须重新设置缩放
        ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
        return size;
    }

    function drawChart(data) {
        if (!canvas) return;

        var size = applySize();
        var W = size.w, H = size.h;
        ctx.clearRect(0, 0, W, H);

        if (!data || data.length === 0) {
            ctx.fillStyle = COLOR_AXIS;
            ctx.font = '14px "Microsoft YaHei", sans-serif';
            ctx.textAlign = 'center';
            ctx.fillText('该时间段内无数据', W / 2, H / 2);
            ctx.textAlign = 'left';
            return;
        }

        var padL = 54, padR = 54, padT = 22, padB = 38;
        var plotW = W - padL - padR, plotH = H - padT - padB;

        var tMax = -1e9, tMin = 1e9, hMax = -1e9, hMin = 1e9;
        data.forEach(function (d) {
            if (d.temp != null) { if (d.temp > tMax) tMax = d.temp; if (d.temp < tMin) tMin = d.temp; }
            if (d.humi != null) { if (d.humi > hMax) hMax = d.humi; if (d.humi < hMin) hMin = d.humi; }
        });
        if (tMax === tMin) { tMax += 1; tMin -= 1; }
        if (hMax === hMin) { hMax += 1; hMin -= 1; }

        function xAt(i) { return padL + (data.length === 1 ? plotW / 2 : plotW * i / (data.length - 1)); }
        function yTemp(v) { return padT + plotH * (1 - (v - tMin) / (tMax - tMin)); }
        function yHumi(v) { return padT + plotH * (1 - (v - hMin) / (hMax - hMin)); }

        // 横向网格
        ctx.strokeStyle = COLOR_GRID;
        ctx.lineWidth = 1;
        ctx.beginPath();
        for (var g = 0; g <= 4; g++) {
            var y = padT + plotH * g / 4;
            ctx.moveTo(padL, y + .5);
            ctx.lineTo(W - padR, y + .5);
        }
        ctx.stroke();

        // 左轴(温度) / 右轴(湿度)
        ctx.font = '11px "Microsoft YaHei", sans-serif';
        ctx.fillStyle = COLOR_TEMP;
        ctx.fillText(tMax.toFixed(1), 6, padT + 4);
        ctx.fillText(tMin.toFixed(1), 6, padT + plotH);
        ctx.fillStyle = COLOR_HUMI;
        ctx.fillText(hMax.toFixed(1), W - padR + 8, padT + 4);
        ctx.fillText(hMin.toFixed(1), W - padR + 8, padT + plotH);

        // 温度线
        ctx.strokeStyle = COLOR_TEMP;
        ctx.lineWidth = 2;
        ctx.lineJoin = 'round';
        ctx.beginPath();
        var started = false;
        data.forEach(function (d, i) {
            if (d.temp == null) return;
            var x = xAt(i), y = yTemp(d.temp);
            if (!started) { ctx.moveTo(x, y); started = true; } else ctx.lineTo(x, y);
        });
        ctx.stroke();

        // 湿度线
        ctx.strokeStyle = COLOR_HUMI;
        ctx.lineWidth = 2;
        ctx.beginPath();
        started = false;
        data.forEach(function (d, i) {
            if (d.humi == null) return;
            var x = xAt(i), y = yHumi(d.humi);
            if (!started) { ctx.moveTo(x, y); started = true; } else ctx.lineTo(x, y);
        });
        ctx.stroke();

        // X 轴两端时间
        ctx.fillStyle = COLOR_AXIS;
        ctx.font = '11px "Microsoft YaHei", sans-serif';
        var first = (data[0].t || '').substring(5, 16);
        var last = (data[data.length - 1].t || '').substring(5, 16);
        ctx.fillText(first, padL, H - 14);
        ctx.fillText(last, W - padR - ctx.measureText(last).width, H - 14);
    }

    function fetchData() {
        var dn = canvas.getAttribute('data-dn');
        var start = canvas.getAttribute('data-start');
        var end = canvas.getAttribute('data-end');
        if (!dn) return;

        var url = base() + 'History/Data?deviceNumber=' + encodeURIComponent(dn) +
            '&start=' + encodeURIComponent(start) + '&end=' + encodeURIComponent(end);

        var xhr = new XMLHttpRequest();
        xhr.open('GET', url, true);
        xhr.onreadystatechange = function () {
            if (xhr.readyState !== 4 || xhr.status !== 200) return;
            try {
                lastRows = JSON.parse(xhr.responseText) || [];
                drawChart(lastRows);
            } catch (e) { }
        };
        xhr.send(null);
    }

    function init() {
        canvas = document.getElementById('chart');
        if (!canvas) return;
        ctx = canvas.getContext('2d');
        applySize();
        fetchData();

        // 窗口尺寸变化后重绘，避免画布被拉伸变形
        var timer = null;
        window.addEventListener('resize', function () {
            if (timer) clearTimeout(timer);
            timer = setTimeout(function () {
                if (lastRows) drawChart(lastRows); else applySize();
            }, 150);
        });
    }

    // 启动
    if (document.readyState === 'loading')
        document.addEventListener('DOMContentLoaded', init);
    else init();
})();
