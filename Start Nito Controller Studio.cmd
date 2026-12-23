@echo off
setlocal
pushd "%~dp0" || exit /b 1
where dotnet >nul 2>nul
if errorlevel 1 goto missing
echo Building Nito Controller Studio...
dotnet run --project "src\SteelplayBridge.App\SteelplayBridge.App.csproj" --configuration Release
if errorlevel 1 goto failed
popd
exit /b 0

:missing
echo Please install the Windows x64 .NET 10 SDK from Microsoft.
echo https://dotnet.microsoft.com/download/dotnet/10.0
:failed
echo Nito Controller Studio could not start or closed with an error.
popd
pause
exit /b 1
