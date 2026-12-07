@echo off
setlocal EnableExtensions
title ERP one-click dev
cd /d "%~dp0"

echo === ERP one-click dev start ===

rem -- guards: tools on PATH, .env present --
where dotnet >nul 2>nul
if errorlevel 1 (
  echo [ERROR] dotnet SDK not found on PATH. Install: winget install Microsoft.DotNet.SDK.11
  pause
  exit /b 1
)
where node >nul 2>nul
if errorlevel 1 (
  echo [ERROR] Node.js not found on PATH. Install: winget install OpenJS.NodeJS.LTS
  pause
  exit /b 1
)
if not exist ".env" (
  echo [ERROR] .env not found in repo root. Copy .env.example to .env and fill PGHOST/PGPORT/PGDATABASE/PGUSER/PGPASSWORD.
  pause
  exit /b 1
)

rem -- show which database migrations will touch (password never displayed) --
for /f "tokens=1,* delims==" %%a in ('findstr /b "PGHOST PGPORT PGDATABASE PGUSER" .env') do set "DISP_%%a=%%b"
echo Database: %DISP_PGUSER%@%DISP_PGHOST%:%DISP_PGPORT%/%DISP_PGDATABASE%  (from .env)

rem -- schema: additive + idempotent, applies pending migrations only --
echo [1/3] Applying pending EF migrations...
dotnet tool restore >nul 2>nul
dotnet ef database update --project apps/api
if errorlevel 1 (
  echo [ERROR] dotnet ef database update failed. Is PostgreSQL running? Are the PG* values in .env correct?
  pause
  exit /b 1
)

rem -- web dependencies, first run only --
if not exist "apps\web\node_modules\" (
  echo [2/3] Installing web dependencies ^(first run only^)...
  pushd apps\web
  npm install
  if errorlevel 1 (
    popd
    echo [ERROR] npm install failed.
    pause
    exit /b 1
  )
  popd
) else (
  echo [2/3] Web dependencies already installed.
)

rem -- launch API + web in their own windows, then open the browser --
echo [3/3] Starting API ^(http://localhost:5000^) and web ^(http://localhost:3000^)...
start "ERP-API" /D "%~dp0" cmd /k dotnet run --project apps/api
start "ERP-WEB" /D "%~dp0apps\web" cmd /k npm run dev

echo Waiting for the dev server, then opening the browser...
timeout /t 10 /nobreak >nul
start "" http://localhost:3000/en

echo.
echo Done. API: http://localhost:5000/swagger   Web: http://localhost:3000/en
echo To stop everything, close the ERP-API and ERP-WEB windows.
pause
