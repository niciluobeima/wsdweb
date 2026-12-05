@echo off
chcp 936 >nul
title 放行 WsdWeb 86 端口（防火墙入站）

:: 检查管理员权限
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo.
    echo   [错误] 需要管理员权限！
    echo   请关闭本窗口，右键点本文件 → 以管理员身份运行。
    echo.
    pause
    exit /b 1
)

echo.
echo  正在放行 TCP 86 入站规则 ...
netsh advfirewall firewall add rule name="WsdWeb 86" dir=in action=allow protocol=TCP localport=86
echo.
if %errorlevel% equ 0 (
    echo  [成功] 规则已创建，名称：WsdWeb 86
    echo.
    echo  当前规则状态：
    netsh advfirewall firewall show rule name="WsdWeb 86"
) else (
    echo  [失败] 未创建成功，请确认以管理员身份运行。
)
echo.
pause
