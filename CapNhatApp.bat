@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
title Cập nhật FileGuard
pushd "%~dp0" || exit /b 1

set "SDK=%LOCALAPPDATA%\FileGuard\dotnet\dotnet.exe"
if not exist "%SDK%" set "SDK=dotnet.exe"
if not exist "Desktop\FileGuard.csproj" (
    echo Không tìm thấy Desktop\FileGuard.csproj. Hãy đặt tệp này ở thư mục gốc dự án.
    goto :failed
)

echo [1/3] Đang biên dịch và đóng gói FileGuard...
"%SDK%" publish "Desktop\FileGuard.csproj" -c Release -o "Desktop\obj\CapNhat" --nologo
if errorlevel 1 (
    echo Đóng gói thất bại. Bản hiện tại vẫn được giữ nguyên.
    goto :failed
)

echo [2/3] Đang kiểm tra bản mới và đóng ứng dụng cũ...
powershell.exe -NoLogo -NoProfile -NonInteractive -Command ^
    "$ErrorActionPreference = 'Stop';" ^
    "$root = (Get-Location).Path;" ^
    "$exe = Join-Path $root 'FileGuard.exe';" ^
    "$new = Join-Path $root 'Desktop\obj\CapNhat\FileGuard.exe';" ^
    "$backup = Join-Path $root 'Desktop\obj\FileGuard.previous.exe';" ^
    "if ((Get-Item -LiteralPath $new).Length -eq 0) { throw 'FileGuard.exe is empty.' }" ^
    "foreach ($app in (Get-Process -Name FileGuard -ErrorAction SilentlyContinue)) {" ^
    "    if ($app.Path -ne $exe -or $app.HasExited) { continue }" ^
    "    if (!$app.CloseMainWindow() -or !$app.WaitForExit(15000)) { throw 'Please close FileGuard and try again.' }" ^
    "}" ^
    "if ([IO.File]::Exists($exe)) { [IO.File]::Replace($new, $exe, $backup) }" ^
    "else { [IO.File]::Move($new, $exe) }"
if errorlevel 1 (
    echo Không thể thay tệp. Hãy đóng FileGuard và chạy lại.
    goto :failed
)

echo [3/3] Đang mở FileGuard...
start "" "%CD%\FileGuard.exe"
if errorlevel 1 (
    echo Không mở được ứng dụng. Hãy kiểm tra FileGuard.exe trong thư mục dự án.
    goto :failed
)
popd
exit /b 0

:failed
popd
pause
exit /b 1
