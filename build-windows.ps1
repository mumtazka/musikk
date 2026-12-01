$ErrorActionPreference = "Stop"
dotnet publish DesktopLyrics.csproj -c Release -r win-x64 --self-contained true -o publish
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (!(Test-Path $iscc)) { throw "Install Inno Setup 6 to build the installer." }
& $iscc installer.iss
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Installer available at installer\DesktopLyricsSetup.exe"
