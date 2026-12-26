@echo off
setlocal EnableExtensions
title Dat Ve Su Kien Phan Tan - Dung Web va Docker

set "SCRIPT_DIR=%~dp0"
for %%I in ("%SCRIPT_DIR%..") do set "ROOT_DIR=%%~fI"
cd /d "%ROOT_DIR%"

echo ============================================================
echo   DUNG WEB VA CAC CONTAINER DOCKER
echo ============================================================
echo.

echo [1/2] Dang dung Web (Ticket.Client)...
powershell -NoProfile -Command "$pids = New-Object System.Collections.Generic.HashSet[int]; Get-Process -Name 'Ticket.Client' -ErrorAction SilentlyContinue | ForEach-Object { [void]$pids.Add($_.Id) }; Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq 'dotnet.exe' -and $_.CommandLine -like '*Ticket.Client*' } | ForEach-Object { [void]$pids.Add([int]$_.ProcessId) }; Get-NetTCPConnection -LocalPort 5226 -State Listen -ErrorAction SilentlyContinue | ForEach-Object { if ($_.OwningProcess -gt 0) { [void]$pids.Add([int]$_.OwningProcess) } }; foreach ($pidItem in $pids) { Stop-Process -Id $pidItem -Force -ErrorAction SilentlyContinue }; if ($pids.Count -gt 0) { Write-Output '      Da dung Ticket.Client (cong 5226).' } else { Write-Output '      Ticket.Client hien khong chay.' }"

echo.
echo [2/2] Dang dung cac container Docker...
where docker >nul 2>&1
if errorlevel 1 goto :done_no_docker

docker info >nul 2>&1
if errorlevel 1 goto :docker_off

docker compose down
if errorlevel 1 (
    echo.
    echo [LOI] Khong the dung Docker Compose.
    pause
    exit /b 1
)

echo.
echo ============================================================
echo   [OK] Da dung Web va tat ca container Docker cua du an.
echo ============================================================
powershell -NoProfile -Command "Start-Sleep -Seconds 3" >nul 2>&1
exit /b 0

:docker_off
echo       Docker Engine dang tat, khong co container nao dang chay.
goto :done_ok

:done_no_docker
echo       Khong tim thay Docker CLI.

:done_ok
echo.
echo ============================================================
echo   [OK] Da hoan tat dung Web.
echo ============================================================
powershell -NoProfile -Command "Start-Sleep -Seconds 3" >nul 2>&1
exit /b 0
