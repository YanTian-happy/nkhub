@echo off
chcp 65001 >nul
rem 副板启动：用自己的数据目录，不和主程序抢 %APPDATA%\NkHub\data
rem 端口会自动往后找（主程序 18800，副板通常 18801）
set "HERE=%~dp0"
if not exist "%HERE%用户数据" mkdir "%HERE%用户数据"
start "" "%HERE%dist\nkhub.exe" --data-dir "%HERE%用户数据"
