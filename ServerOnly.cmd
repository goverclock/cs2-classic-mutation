@echo off
setlocal
cd /d "%~dp0"
title CS2 - Dust II - Server Only
powershell.exe -NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "%~dp0ServerOnly.ps1"
if errorlevel 1 pause
