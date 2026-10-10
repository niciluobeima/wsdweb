@echo off
chcp 936 >nul
title 温湿度监测系统 - 创建数据库

echo ============================================
echo  温湿度监测系统 - 创建数据库
echo ============================================
echo.
echo  【重要】本操作会先删除已有的 WsdDb 数据库再重建！
echo.
echo    库里的历史数据、设备配置、用户账号都会丢失，且无法恢复。
echo.
echo  如果只是想补全表结构、保留现有数据，
echo  请关掉本窗口，改用【升级.bat】。
echo.
set /p GO=确认要重建数据库吗？输入 Y 回车继续，其他键取消：
if /i not "%GO%"=="Y" goto CANCEL

echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1" -SqlFile wsd.sql
goto END

:CANCEL
echo.
echo  已取消，未做任何改动。

:END
echo.
echo  按任意键关闭本窗口...
pause >nul
