@echo off
setlocal EnableExtensions
title Dat Ve Su Kien Phan Tan - Khoi chay Web

set "SCRIPT_DIR=%~dp0"
for %%I in ("%SCRIPT_DIR%..") do set "ROOT_DIR=%%~fI"
cd /d "%ROOT_DIR%"

set "CLIENT_PORT=5226"
set "API_PORT=5000"
set "RABBITMQ_MGMT_PORT=15672"

if exist "%ROOT_DIR%\.env" (
    for /f "usebackq tokens=1,2 delims==" %%A in ("%ROOT_DIR%\.env") do (
        if /i "%%~A"=="CLIENT_PORT" if not "%%~B"=="" set "CLIENT_PORT=%%~B"
        if /i "%%~A"=="API_PORT" if not "%%~B"=="" set "API_PORT=%%~B"
        if /i "%%~A"=="RABBITMQ_MGMT_PORT" if not "%%~B"=="" set "RABBITMQ_MGMT_PORT=%%~B"
    )
)
set "CLIENT_PORT=%CLIENT_PORT: =%"
set "API_PORT=%API_PORT: =%"
set "RABBITMQ_MGMT_PORT=%RABBITMQ_MGMT_PORT: =%"

set "WEB_URL=http://localhost:%CLIENT_PORT%"
set "WEB_HEALTH_URL=http://localhost:%CLIENT_PORT%/health"
set "API_HEALTH_URL=http://localhost:%API_PORT%/health"

echo ============================================================
echo   HE THONG DAT VE SU KIEN PHAN TAN (DOCKER COMPOSE)
echo ============================================================
echo.

call :check_url "%WEB_HEALTH_URL%"
if errorlevel 1 goto :ensure_env

call :check_url "%API_HEALTH_URL%"
if errorlevel 1 goto :ensure_env

echo [OK] Web va Backend API dang chay san.
echo Dang mo trinh duyet: %WEB_URL%
start "" "%WEB_URL%"
powershell -NoProfile -Command "Start-Sleep -Seconds 3" >nul 2>&1
exit /b 0

:ensure_env
if exist "%ROOT_DIR%\.env" goto :check_docker
if not exist "%ROOT_DIR%\.env.example" goto :check_docker
copy /y "%ROOT_DIR%\.env.example" "%ROOT_DIR%\.env" >nul
echo [INFO] Da tao file .env tu .env.example.

:check_docker
echo [1/3] Kiem tra Docker Engine...
where docker >nul 2>&1
if not errorlevel 1 goto :check_docker_daemon
echo [LOI] Khong tim thay Docker CLI. Vui long cai dat Docker Desktop.
pause
exit /b 1

:check_docker_daemon
docker info >nul 2>&1
if not errorlevel 1 goto :docker_ready

echo       Docker chua chay. Dang tim va mo Docker Desktop...
set "DOCKER_EXE="
if exist "%ProgramFiles%\Docker\Docker\Docker Desktop.exe" set "DOCKER_EXE=%ProgramFiles%\Docker\Docker\Docker Desktop.exe"
if not defined DOCKER_EXE if exist "%LocalAppData%\Docker\Docker Desktop.exe" set "DOCKER_EXE=%LocalAppData%\Docker\Docker Desktop.exe"

if not defined DOCKER_EXE (
    echo [LOI] Khong tim thay Docker Desktop. Hay mo Docker thu cong roi thu lai.
    pause
    exit /b 1
)

start "" "%DOCKER_EXE%"
set /a DOCKER_TRIES=0

:wait_docker
docker info >nul 2>&1
if not errorlevel 1 goto :docker_ready
set /a DOCKER_TRIES+=1
if %DOCKER_TRIES% GEQ 40 (
    echo [LOI] Docker khoi dong qua lau ^(qua 120 giay^).
    pause
    exit /b 1
)
echo       Dang cho Docker Engine san sang... ^(%DOCKER_TRIES%/40^)
powershell -NoProfile -Command "Start-Sleep -Seconds 3" >nul 2>&1
goto :wait_docker

:docker_ready
echo [2/3] Giai phong cong %CLIENT_PORT% neu co tien trinh host cu va khoi chay Docker Compose...
powershell -NoProfile -Command "Get-Process -Name 'Ticket.Client' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq 'dotnet.exe' -and $_.CommandLine -like '*Ticket.Client*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }" >nul 2>&1

docker compose up --build -d
if errorlevel 1 (
    echo.
    echo [LOI] 'docker compose up --build -d' that bai.
    pause
    exit /b 1
)

echo [3/3] Dang cho Ticket API va Ticket Client san sang...
set /a READY_TRIES=0

:wait_ready
call :check_url "%API_HEALTH_URL%"
if errorlevel 1 goto :wait_retry
call :check_url "%WEB_HEALTH_URL%"
if errorlevel 1 goto :wait_retry
goto :open_browser

:wait_retry
set /a READY_TRIES+=1
if %READY_TRIES% GEQ 60 (
    echo.
    echo [CANH BAO] Dich vu chua san sang het sau 120 giay. Trang thai container:
    docker compose ps
    pause
    exit /b 1
)
set /a READY_MOD=READY_TRIES %% 5
if %READY_TRIES%==1 echo       Dang cho container khoi dong va migrate CSDL...
if %READY_MOD%==0 echo       Van dang cho dich vu phan hoi... ^(%READY_TRIES%/60^)
powershell -NoProfile -Command "Start-Sleep -Seconds 2" >nul 2>&1
goto :wait_ready

:open_browser
echo.
echo ============================================================
echo   Web Giao dien: %WEB_URL%
echo   Swagger API:   http://localhost:%API_PORT%/swagger
echo   RabbitMQ UI:   http://localhost:%RABBITMQ_MGMT_PORT%
echo ============================================================
echo   He thong dang chay trong Docker Compose.
echo   De tat toan bo Web va Docker, hay chay file Dung-Web.bat.
echo ============================================================
echo.

start "" "%WEB_URL%"
powershell -NoProfile -Command "Start-Sleep -Seconds 4" >nul 2>&1
exit /b 0

:check_url
where curl.exe >nul 2>&1
if errorlevel 1 goto :check_url_ps
curl.exe -fsS --max-time 2 "%~1" >nul 2>&1
exit /b %ERRORLEVEL%

:check_url_ps
powershell -NoProfile -Command "try { $r = Invoke-WebRequest -Uri '%~1' -UseBasicParsing -TimeoutSec 2; if ($r.StatusCode -ge 200 -and $r.StatusCode -lt 400) { exit 0 } else { exit 1 } } catch { exit 1 }" >nul 2>&1
exit /b %ERRORLEVEL%
