$ErrorActionPreference = 'Stop'
$root = (Get-Location).Path
$qa = Join-Path $env:RUNNER_TEMP 'musikk-qa'
New-Item -ItemType Directory -Force $qa | Out-Null
$install = Join-Path $qa 'installed'
$p = Start-Process -FilePath (Join-Path $root 'installer/DesktopLyricsSetup.exe') -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/TASKS=""',"/DIR=`"$install`"","/LOG=`"$qa\install.log`"") -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Installer exit $($p.ExitCode)" }
$exe = Join-Path $install 'DesktopLyrics.exe'
if (!(Test-Path $exe)) { throw 'Executable missing after install' }
Write-Host "PASS: clean silent installer, file exists"
$app = Start-Process -FilePath $exe -PassThru
try {
  Start-Sleep -Seconds 12
  $app.Refresh()
  if ($app.HasExited) { throw "App exited early ($($app.ExitCode))" }
  Write-Host "PASS: installed app stayed alive 12 seconds. Session=$($app.SessionId), working set=$([math]::Round($app.WorkingSet64/1MB,1)) MiB, responding=$($app.Responding)"
  if (!$app.Responding) { throw 'App unresponsive' }
  $shell = Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq $app.SessionId
  Write-Host "Explorer in same session: $([bool]$shell); interactive: $([Environment]::UserInteractive); main handle: $($app.MainWindowHandle)"
  Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class MusikkWindowProbe {
  delegate bool EnumProc(IntPtr window, IntPtr state);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback,IntPtr state);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent,EnumProc callback,IntPtr state);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w,out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w);
  [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr w);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr w,StringBuilder name,int max);
  [StructLayout(LayoutKind.Sequential)] struct Rect {public int left,top,right,bottom;}
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr w,out Rect rect);
  static string Class(IntPtr w) {var name=new StringBuilder(256);GetClassName(w,name,name.Capacity);return name.ToString();}
  public static string[] Find(uint process) {
    var found=new List<string>();
    EnumProc scan=(w,state)=> {
      uint pid;GetWindowThreadProcessId(w,out pid);
      Rect r;
      if(pid==process && IsWindowVisible(w) && GetWindowRect(w,out r) && r.right-r.left>=300 && r.bottom-r.top>=300)
        found.Add("class="+Class(w)+" parent="+Class(GetParent(w))+" size="+(r.right-r.left)+"x"+(r.bottom-r.top));
      return true;
    };
    EnumWindows((w,s)=>{scan(w,s);EnumChildWindows(w,scan,s);return true;},IntPtr.Zero);
    return found.ToArray();
  }
}
'@
  $windows = [MusikkWindowProbe]::Find([uint32]$app.Id)
  if ($windows.Count -eq 0) { throw "Installed application has no visible large desktop window" }
  $windows | ForEach-Object { Write-Host "PASS: actual native app window: $_" }
  if (!(Test-Path (Join-Path $install 'Assets/OFL.txt'))) { throw 'Font license missing in installation' }
  Write-Host 'PASS: font license included in installer'

} finally {
  if (!$app.HasExited) { Stop-Process -Id $app.Id -Force }
}
$test = Join-Path $qa 'harness'
New-Item -ItemType Directory -Force $test | Out-Null
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0-windows10.0.19041.0</TargetFramework><UseWPF>true</UseWPF><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
  <ItemGroup><ProjectReference Include="$root\DesktopLyrics.csproj" /></ItemGroup>
</Project>
"@ | Set-Content (Join-Path $test 'Harness.csproj')
Copy-Item .github/qa/Harness.cs.txt (Join-Path $test 'Program.cs')
dotnet run --project (Join-Path $test 'Harness.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw "Harness exit $LASTEXITCODE" }
$uninstaller = Join-Path $install 'unins000.exe'
if (!(Test-Path $uninstaller)) { throw 'Uninstaller missing' }
$p = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$qa\uninstall.log`"") -Wait -PassThru
if ($p.ExitCode -ne 0 -or (Test-Path $exe)) { throw 'Uninstall failed' }
Write-Host 'PASS: uninstall removed app executable'
