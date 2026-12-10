@echo off
rem Builds the desktop app and the phone app into the "dist" folder.
cd /d "%~dp0"

rem Windows does not replace the files of a program that is still open, also when its window is gone.
powershell -NoProfile -Command "$p = @(Get-Process InsgramManager,Insgram_Manager -ErrorAction SilentlyContinue | Where-Object Path -like ((Get-Location).Path + '\dist\Desktop\*')); exit [int]($p.Count -gt 0)"
if not errorlevel 1 goto build
echo The desktop app is still open, maybe without a window. A job that runs in it will stop.
if not "%~1"=="" goto failed
choice /m "Close it and continue"
if errorlevel 2 goto failed
powershell -NoProfile -Command "$p = @(Get-Process InsgramManager,Insgram_Manager -ErrorAction SilentlyContinue | Where-Object Path -like ((Get-Location).Path + '\dist\Desktop\*')); $p | Stop-Process -Force; Start-Sleep 2"

:build

echo Building the phone app...
dotnet publish "Insgram.App\Insgram.App.csproj" -f net10.0-android -c Release -v quiet --nologo || goto failed
if not exist dist mkdir dist
copy /y "Insgram.App\bin\Release\net10.0-android\publish\com.insgrammanager.app-Signed.apk" "dist\InsgramManager.apk" >nul || goto failed

echo Building the desktop app...
rem Files of an older version must not stay next to the new ones. The data is not here, it is in the user folder.
if exist "dist\Desktop" rmdir /s /q "dist\Desktop"
dotnet publish "Insgram.App\Insgram.App.csproj" -f net10.0-windows10.0.19041.0 -c Release --self-contained -o "dist\Desktop" -v quiet --nologo || goto failed

rem Files without changes keep their old date, which looks as if nothing was built.
powershell -NoProfile -Command "Get-Item dist\InsgramManager.apk, dist\Desktop, dist\Desktop\InsgramManager.exe | ForEach-Object { $_.LastWriteTime = Get-Date }"

rem Only the phone app goes to OneDrive, so the phone can install it from there. The desktop app is too large for it.
set "CLOUD="
if not defined OneDrive goto done
if not exist "%OneDrive%\dist" mkdir "%OneDrive%\dist"
copy /y "dist\InsgramManager.apk" "%OneDrive%\dist\InsgramManager.apk" >nul && set "CLOUD=1"
if not defined CLOUD echo The phone app could not be copied to OneDrive.

:done
echo.
echo Done.
echo   Phone:   dist\InsgramManager.apk
echo   Desktop: dist\Desktop\InsgramManager.exe
if defined CLOUD echo   OneDrive: dist\InsgramManager.apk
if "%~1"=="" pause
exit /b 0

:failed
echo.
echo The build failed. The reason is above.
if "%~1"=="" pause
exit /b 1
