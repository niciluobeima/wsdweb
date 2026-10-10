@echo off
chcp 936 >nul
title 温湿度监测系统 - 升级数据库结构

echo ============================================
echo  温湿度监测系统 - 升级数据库结构
echo ============================================
echo.
echo  本操作是【安全】的：
echo    - 只创建缺失的表、索引和初始数据
echo    - 不会删除任何已有的表和记录
echo    - 可以重复执行，结果始终一致
echo.

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1" -SqlFile wsd_ensure.sql

echo.
echo  按任意键关闭本窗口...
pause >nul
