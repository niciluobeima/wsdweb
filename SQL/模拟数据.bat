@echo off
chcp 936 >nul
title 温湿度监测系统 - 生成模拟数据

echo ============================================
echo  温湿度监测系统 - 生成模拟数据
echo ============================================
echo.
echo  用途：现场传感器还没接上时，先灌一批"看起来真实"的
echo        模拟数据，好在网页上看界面效果
echo        （历史曲线、报警记录、统计数字）。
echo.
echo  【注意】本操作会先清空下面三张表，再重新生成：
echo            DeviceData      历史数据
echo            DeviceRealtime  实时数据
echo            AlarmRecord     报警记录
echo          设备表和用户表不动。
echo.
echo  生成内容：最近 7 天历史（每 10 分钟一条）
echo            + 每台设备一条实时值
echo            + 7 条报警记录（含已处理和未处理）
echo.
set /p GO=确认要生成模拟数据吗？输入 Y 回车继续，其他键取消：
if /i not "%GO%"=="Y" goto CANCEL

echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1" -SqlFile "生成模拟数据.sql"
echo.
echo  生成完毕。打开网页看板即可看到效果。
echo  正式上线前，请在数据库里执行下面三句把模拟数据清掉：
echo     TRUNCATE TABLE dbo.DeviceData;
echo     TRUNCATE TABLE dbo.DeviceRealtime;
echo     DELETE FROM dbo.AlarmRecord;
goto END

:CANCEL
echo.
echo  已取消，未做任何改动。

:END
echo.
echo  按任意键关闭本窗口...
pause >nul
