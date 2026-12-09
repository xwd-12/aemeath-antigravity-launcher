<#
.SYNOPSIS
    在桌面创建或更新 Antigravity 开机动画快捷方式（默认沿用原图标，放置 assets/app.ico 则自动切换）。
#>

[CmdletBinding()]
param(
    [string]$ShortcutName = "Antigravity"
)

$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path

# 若本地尚未生成 config.json，则从模板自动初始化一份
$LocalConfigPath = Join-Path $ProjectRoot "config.json"
$ExampleConfigPath = Join-Path $ProjectRoot "config.example.json"
if (-not (Test-Path $LocalConfigPath) -and (Test-Path $ExampleConfigPath)) {
    Copy-Item -Path $ExampleConfigPath -Destination $LocalConfigPath
    Write-Host "已基于 config.example.json 初始化本地配置文件：$LocalConfigPath" -ForegroundColor Cyan
}

# 查找编译后的启动器可执行文件
$CandidateExes = @(
    (Join-Path $ProjectRoot "Launcher\bin\Release\net8.0-windows\win-x64\AemeathLauncher.exe"),
    (Join-Path $ProjectRoot "Launcher\bin\Release\net8.0-windows\AemeathLauncher.exe"),
    (Join-Path $ProjectRoot "Launcher\bin\Debug\net8.0-windows\AemeathLauncher.exe"),
    (Join-Path $ProjectRoot "AemeathLauncher.exe")
)

$LauncherExe = $CandidateExes | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $LauncherExe) {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw "未检测到 dotnet CLI，请先安装 .NET 8 SDK，或先在其他环境编译 AemeathLauncher.exe。"
    }
    Write-Host "未找到 AemeathLauncher.exe，正在执行 Release 编译..." -ForegroundColor Yellow
    dotnet build (Join-Path $ProjectRoot "Launcher\AemeathLauncher.csproj") -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "编译失败，请检查 .NET 8 SDK 环境。"
    }
    $LauncherExe = $CandidateExes | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $LauncherExe) {
        throw "编译完成但未找到输出文件 AemeathLauncher.exe。"
    }
}

# 确定图标来源：优先使用 assets/app.ico，否则回退至 Antigravity.exe 原图标
$CustomIcon = Join-Path $ProjectRoot "assets\app.ico"
$IconLocation = $null

if (Test-Path $CustomIcon) {
    $IconLocation = $CustomIcon
    Write-Host "检测到自定义图标：$CustomIcon" -ForegroundColor Cyan
} else {
    $ConfigPath = Join-Path $ProjectRoot "config.json"
    $AntigravityExe = $null

    if (Test-Path $ConfigPath) {
        try {
            $Cfg = Get-Content $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($Cfg.antigravityPath -and (Test-Path $Cfg.antigravityPath)) {
                $AntigravityExe = $Cfg.antigravityPath
            }
        } catch {}
    }

    if (-not $AntigravityExe) {
        $AutoCandidates = @()
        if ($env:LOCALAPPDATA) {
            $AutoCandidates += (Join-Path $env:LOCALAPPDATA "Programs\antigravity\Antigravity.exe")
            $AutoCandidates += (Join-Path $env:LOCALAPPDATA "Programs\Antigravity\Antigravity.exe")
            $AutoCandidates += (Join-Path $env:LOCALAPPDATA "antigravity\Antigravity.exe")
        }
        if ($env:ProgramFiles) {
            $AutoCandidates += (Join-Path $env:ProgramFiles "Antigravity\Antigravity.exe")
        }
        if (${env:ProgramFiles(x86)}) {
            $AutoCandidates += (Join-Path ${env:ProgramFiles(x86)} "Antigravity\Antigravity.exe")
        }
        $AntigravityExe = $AutoCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    }

    if (-not $AntigravityExe) {
        $RegAppPaths = @(
            "Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\App Paths\Antigravity.exe",
            "Registry::HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\App Paths\Antigravity.exe",
            "Registry::HKEY_LOCAL_MACHINE\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\Antigravity.exe"
        )
        foreach ($RegKeyPath in $RegAppPaths) {
            try {
                if (Test-Path $RegKeyPath) {
                    $RegDefault = (Get-ItemProperty -Path $RegKeyPath -ErrorAction SilentlyContinue).'(default)'
                    if ($RegDefault) {
                        $ExpandedReg = [Environment]::ExpandEnvironmentVariables($RegDefault).Trim().Trim('"')
                        if ($ExpandedReg -and (Test-Path $ExpandedReg)) {
                            $AntigravityExe = $ExpandedReg
                            break
                        }
                    }
                }
            } catch {}
        }
    }

    if ($AntigravityExe) {
        $IconLocation = "$AntigravityExe,0"
        Write-Host "沿用 Antigravity 原图标：$AntigravityExe" -ForegroundColor Cyan
    } else {
        $IconLocation = "$LauncherExe,0"
        Write-Warning "暂未探测到 Antigravity.exe，图标暂指向启动器本身。"
    }
}

$DesktopDir = [Environment]::GetFolderPath("Desktop")
$ShortcutPath = Join-Path $DesktopDir "$ShortcutName.lnk"

$WshShell = New-Object -ComObject WScript.Shell
$Shortcut = $WshShell.CreateShortcut($ShortcutPath)
$Shortcut.TargetPath = $LauncherExe
$Shortcut.WorkingDirectory = $ProjectRoot
$Shortcut.IconLocation = $IconLocation
$Shortcut.Description = "Antigravity（赠予雪中的你 · 开机动画版）"
$Shortcut.Save()

Write-Host ""
Write-Host "快捷方式已生成：$ShortcutPath" -ForegroundColor Green
Write-Host "启动目标：$LauncherExe"
Write-Host "调试预览命令：`"$LauncherExe`" --preview"
