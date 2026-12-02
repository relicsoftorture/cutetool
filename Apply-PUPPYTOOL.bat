@echo off
:: Installs / updates PUPPYTOOL from this folder by hand (normally PUPPYTOOL updates itself from GitHub).
cd /d "%~dp0"
fltmc >nul 2>&1 || (echo Right-click this file and choose "Run as administrator". & pause & exit /b 1)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0PUPPYTOOL\Install-PUPPYTOOL.ps1" -FromUpdate
pause
