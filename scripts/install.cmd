@echo off
rem Installs Saathi for the current user. Double-click this file in the unzipped VDM folder.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
pause
