@echo off
chcp 936 >nul
title 温湿度监测系统 - 部署环境检测

echo ============================================
echo  温湿度监测系统 - 部署环境检测
echo ============================================
echo.
echo  正在检测本机环境，请稍候...
echo.

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0环境检测.ps1"

echo.
echo  检测完毕。报告已保存在本目录的【部署环境检测报告.txt】。
echo.
echo  按任意键关闭本窗口...
pause >nul
