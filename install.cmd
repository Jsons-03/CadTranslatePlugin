@echo off
chcp 65001 >nul
setlocal enabledelayedexpansion
title CAD 一键翻译插件 安装程序

set "SRC=%~dp0CadTranslatePlugin.bundle"
set "DEST=%APPDATA%\Autodesk\ApplicationPlugins\CadTranslatePlugin.bundle"

if not exist "%SRC%\PackageContents.xml" (
  echo [错误] 未找到 CadTranslatePlugin.bundle 文件夹。
  echo        请把本脚本与 CadTranslatePlugin.bundle 放在同一个目录下再运行。
  pause
  exit /b 1
)

tasklist /fi "imagename eq acad.exe" 2>nul | find /i "acad.exe" >nul
if not errorlevel 1 (
  echo [提示] AutoCAD 正在运行，插件文件被占用。请先关闭 AutoCAD 后再运行本脚本。
  pause
  exit /b 1
)

if exist "%DEST%" (
  set "BAK=%DEST%.bak_%date:~0,4%%date:~5,2%%date:~8,2%_%time:~0,2%%time:~3,2%"
  set "BAK=!BAK: =0!"
  echo 已检测到旧版本，先备份到：
  echo   !BAK!
  if not exist "!BAK!" mkdir "!BAK!" 
  xcopy "%DEST%" "!BAK!\" /E /I /Y >nul
)

echo.
echo 正在安装到：
echo   %DEST%
xcopy "%SRC%" "%DEST%" /E /I /Y >nul
if errorlevel 1 (
  echo.
  echo [错误] 安装失败，可能是文件被占用或无写入权限。请关闭 AutoCAD 后重试。
  pause
  exit /b 1
)

echo.
echo ==========================================================
echo  安装完成
echo ==========================================================
echo  1. 打开 AutoCAD 2022（或 2018-2024 的 64 位版本）
echo  2. 命令行输入 CADTR  打开翻译面板
echo  3. 首次使用为 30 天免费试用，面板/设置里可查看本机机器码
echo  4. 输入 CADTDIAG 可一键生成诊断包（排查问题用）
echo.
echo  配置文件：%%APPDATA%%\CadTranslatePlugin\config.xml
echo  运行日志：%%APPDATA%%\CadTranslatePlugin\logs\
echo ==========================================================
pause
