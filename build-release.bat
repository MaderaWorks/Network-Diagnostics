@echo off
setlocal
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo .NET 8 SDK was not found.
  echo Install the .NET 8 SDK from https://dotnet.microsoft.com/download/dotnet/8.0
  pause
  exit /b 1
)

echo Running tests...
dotnet test "NetworkDiagnostics.sln" -c Release --nologo
if errorlevel 1 (
  echo Tests failed. Release not published.
  pause
  exit /b 1
)

dotnet publish "NetworkDiagnostics\NetworkDiagnostics.csproj" -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true
if errorlevel 1 (
  echo Build failed.
  pause
  exit /b 1
)
echo.
echo Build complete:
echo NetworkDiagnostics\bin\Release\net8.0-windows\win-x64\publish\NetworkDiagnostics.exe
pause
