<#
.SYNOPSIS
  Выключает режим, убирает DevMode из автозапуска и удаляет установленные файлы.
  Настройки и статистика в %LOCALAPPDATA%\DevMode остаются (удали папку вручную, если не нужны).
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\DevMode')
)

$ErrorActionPreference = 'Continue'
$cli = Join-Path $InstallDir 'devmode.exe'
if (Test-Path $cli) { & $cli off }

Unregister-ScheduledTask -TaskName 'DevMode Agent' -Confirm:$false -ErrorAction SilentlyContinue
Get-Process DevMode.Agent, DevMode.Tray -ErrorAction SilentlyContinue | Stop-Process
Remove-Item (Join-Path ([Environment]::GetFolderPath('Startup')) 'DevMode.lnk') -ErrorAction SilentlyContinue

$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
[Environment]::SetEnvironmentVariable('Path', (($userPath -split ';') | Where-Object { $_ -and $_ -ne $InstallDir }) -join ';', 'User')

if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
Write-Host 'DevMode удалён.'
