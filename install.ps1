# Installs the power outage widget for the current user:
#   irm https://raw.githubusercontent.com/PavelSemenikhin/power-outage-widget/main/install.ps1 | iex
# The widget is compiled from source with the C# compiler that ships with Windows,
# so there is nothing to download except one .cs file.

$ErrorActionPreference = 'Stop'
$source = 'https://raw.githubusercontent.com/PavelSemenikhin/power-outage-widget/main/widget/Widget.cs'

# Programs go to D: when the machine has a fixed D: drive
$drive = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='D:' AND DriveType=3" -ErrorAction SilentlyContinue
$dir = if ($drive) { 'D:\Programs\PowerOutageWidget' } else { Join-Path $env:LOCALAPPDATA 'PowerOutageWidget' }
$exe = Join-Path $dir 'PowerOutageWidget.exe'
$cs = Join-Path $dir 'Widget.cs'
New-Item -ItemType Directory -Force -Path $dir | Out-Null

[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
Invoke-WebRequest -UseBasicParsing -Uri $source -OutFile $cs

# Replace a running copy
Get-Process PowerOutageWidget -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path "$fw\csc.exe")) { $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$output = & "$fw\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ "/out:$exe" `
    "/r:$fw\WPF\PresentationCore.dll" "/r:$fw\WPF\PresentationFramework.dll" "/r:$fw\WPF\WindowsBase.dll" "/r:$fw\System.Xaml.dll" `
    $cs
if ($LASTEXITCODE) { $output; throw 'Build failed' }

# Start with Windows
$shortcut = Join-Path ([Environment]::GetFolderPath('Startup')) 'Power Outage Widget.lnk'
$link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
$link.TargetPath = $exe
$link.WorkingDirectory = $dir
$link.Save()

Start-Process $exe
Write-Host "Done: $exe"
Write-Host 'Double click refreshes, the bottom right corner resizes, right click opens the menu.'
