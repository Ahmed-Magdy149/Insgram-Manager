@echo off
rem Builds the desktop app and the phone app into the "dist" folder.
cd /d "%~dp0"

echo Building the phone app...
dotnet publish "Insgram.App\Insgram.App.csproj" -f net11.0-android -c Release -v quiet --nologo || goto failed
if not exist dist mkdir dist
copy /y "Insgram.App\bin\Release\net11.0-android\publish\com.insgrammanager.app-Signed.apk" "dist\InsgramManager.apk" >nul || goto failed

echo Building the desktop app...
dotnet publish "Insgram.App\Insgram.App.csproj" -f net11.0-windows10.0.19041.0 -c Release --self-contained -o "dist\Desktop" -v quiet --nologo || goto failed

echo.
echo Done.
echo   Phone:   dist\InsgramManager.apk
echo   Desktop: dist\Desktop\InsgramManager.exe
if "%~1"=="" pause
exit /b 0

:failed
echo.
echo The build failed. The reason is above.
if "%~1"=="" pause
exit /b 1
