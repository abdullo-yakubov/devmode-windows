<#
.SYNOPSIS
  Собирает DevMode и ставит агент и трей в автозапуск текущего пользователя.

.DESCRIPTION
  1. Публикует консоль, агент и трей в %LOCALAPPDATA%\Programs\DevMode.
  2. Добавляет папку в PATH пользователя (команда devmode доступна в любом терминале).
  3. Создаёт задачу Планировщика «DevMode Agent» при входе в систему (без прав администратора).
  4. Кладёт ярлык трея в папку «Автозагрузка».
  Удалить всё: scripts\uninstall.ps1
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\DevMode')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

Write-Host "Сборка в $InstallDir ..."
dotnet publish "$root\src\DevMode.Cli"   -c Release -r win-x64 --self-contained false -o $InstallDir
dotnet publish "$root\src\DevMode.Agent" -c Release -r win-x64 --self-contained false -o $InstallDir
dotnet publish "$root\src\DevMode.Tray"  -c Release -r win-x64 --self-contained false -o $InstallDir

$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
if (($userPath -split ';') -notcontains $InstallDir) {
    [Environment]::SetEnvironmentVariable('Path', "$userPath;$InstallDir", 'User')
    Write-Host 'Папка добавлена в PATH. Открой новый терминал, чтобы команда devmode заработала.'
}

$agent = Join-Path $InstallDir 'DevMode.Agent.exe'
$action = New-ScheduledTaskAction -Execute $agent
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit 0
Register-ScheduledTask -TaskName 'DevMode Agent' -Action $action -Trigger $trigger -Settings $settings -Force | Out-Null
Start-ScheduledTask -TaskName 'DevMode Agent'

$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Startup')) 'DevMode.lnk'))
$link.TargetPath = Join-Path $InstallDir 'DevMode.Tray.exe'
$link.Save()
Start-Process (Join-Path $InstallDir 'DevMode.Tray.exe')

Write-Host 'Готово. Значок DevMode в трее, агент запущен.'
Write-Host 'Первый шаг: devmode on dev --dry-run'
