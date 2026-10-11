#Requires -Version 5.1

<#
.SYNOPSIS
    用本机源码重新打包并以本机 nupkg 重装 BBDownT dotnet tool。

.DESCRIPTION
    等价于 "BBDownT --update"：源码 → nupkg → dotnet tool 全链路都在本机完成，只使用本机 nupkg 源。
    与 --update 的区别是整条流程（pack -> uninstall -> install）都由本脚本串行等待，
    退出时结果已确定；不会像 Windows 下从 store 内运行的 --update 那样退化为分离式后台进程。

    未检测到已安装的 dotnet tool 时，自动走首次安装路径（默认 --global）。

    行为约定（与 C# 侧 BBDownTToolUpdater 保持一致）：
    * 只用 --source（替换全部 NuGet 源），避免装到 nuget.org 上同名的上游版本；
    * 统一 uninstall + install，不走 dotnet tool update（同版本时 update 可能是 no-op）；
    * 候选版本不高于已装版本、或已装版本未知时追加 --allow-downgrade；
    * uninstall 失败仅告警并继续 install；install 失败会先把受保护状态文件放回原位。

.NOTES
    环境要求：.NET SDK 9（README 说明 CI 使用 9.0.317）。受保护的 cookie/config 等会先备份再动手。

.EXAMPLE
    .\install.ps1
    默认：重新打包到 <仓库根>\artifacts 并重装。

.EXAMPLE
    .\install.ps1 -NoPack -SourceDir D:\artifacts
    跳过打包，直接用已存在的 nupkg 重装。

.EXAMPLE
    .\install.ps1 -ToolPath D:\tools -SkipRecordSource
    重装到自定义工具目录，且不写 --set-update-source 记录。
#>
[CmdletBinding()]
param(
    # 包含 BBDownT.*.nupkg 的源目录（同时也是 dotnet pack 的输出目录）；默认 <仓库根>\artifacts
    [string]$SourceDir,

    # dotnet pack 的构建配置
    [string]$Configuration = 'Release',

    # 跳过打包，直接使用 $SourceDir 中已有的 nupkg
    [switch]$NoPack,

    # 单个 dotnet 命令的超时秒数
    [int]$TimeoutSeconds = 900,

    # 强制按全局工具处理（默认自动探测）
    [switch]$Global,

    # 强制按局部工具处理（默认自动探测）
    [switch]$Local,

    # 强制按自定义工具目录处理（默认自动探测）
    [string]$ToolPath,

    # 不执行 BBDownT --set-update-source <源目录>
    [switch]$SkipRecordSource
)

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

# --update 里受保护的白名单（UpdateStateGuard.DurableStateFiles）：宁可少备份，也不能误伤工具目录下的其它文件
$script:DurableStateFiles = @(
    'BBDownT.data', 'BBDownTTV.data', 'BBDownTApp.data',
    'BBDownT.config', 'BBDownT.archives', 'BBDownT.web.json'
)
$script:BackupDirPrefix = '.update-backup-'
$script:DotnetPath = 'dotnet'

# ---------- 输出 ----------

function Write-Step { param([string]$Message) Write-Host "[install] $Message" -ForegroundColor Cyan }
function Write-Note { param([string]$Message) Write-Host "[install] $Message" }
function Write-Ok { param([string]$Message) Write-Host "[install] $Message" -ForegroundColor Green }
function Write-WarnLine { param([string]$Message) Write-Host "[install][警告] $Message" -ForegroundColor Yellow }
function Write-FailLine { param([string]$Message) $Host.UI.WriteErrorLine("[install][失败] $Message") }

# ---------- 通用 ----------

function ConvertTo-EscapedArgument {
    param([string[]]$Values)

    $parts = @()
    foreach ($value in $Values) {
        if ([string]::IsNullOrEmpty($value)) { continue }
        if ($value -match '[\s"]') {
            # 命令行转义：反斜杠只在紧跟引号时需要翻倍，末尾连续反斜杠也要翻倍
            $escaped = $value -replace '(\\*)"', '$1$1\"'
            $escaped = $escaped -replace '(\\+)$', '$1$1'
            $parts += '"' + $escaped + '"'
        }
        else {
            $parts += $value
        }
    }
    return ($parts -join ' ')
}

function ConvertTo-ProcessTimeoutMilliseconds {
    param([int]$Seconds)

    if ($Seconds -le 0) { $Seconds = 900 }
    return [int][Math]::Min([double]$Seconds * 1000, 2147480000)
}

function New-ConsoleProcessStartInfo {
    param(
        [string]$FileName,
        [string[]]$Arguments,
        [string]$WorkingDirectory,
        [switch]$Capture
    )

    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $FileName
    $startInfo.Arguments = (ConvertTo-EscapedArgument -Values $Arguments)
    $startInfo.UseShellExecute = $false
    if ($WorkingDirectory) { $startInfo.WorkingDirectory = $WorkingDirectory }
    if ($Capture) {
        $startInfo.RedirectStandardOutput = $true
        $startInfo.RedirectStandardError = $true
        $startInfo.CreateNoWindow = $true
        # 子进程按 UTF-8 输出中文，重定向读取时不同样解码就会乱码（标准属性在 .NET Framework 4.5+ 起可用）
        try {
            $startInfo.StandardOutputEncoding = [System.Text.Encoding]::UTF8
            $startInfo.StandardErrorEncoding = [System.Text.Encoding]::UTF8
        }
        catch { }
    }
    return $startInfo
}

function Stop-ProcessTree {
    param([System.Diagnostics.Process]$Process)

    try { $Process.Kill() } catch { }
    try { $Process.WaitForExit(5000) } catch { }
}

<#
.SYNOPSIS
    实时转发输出地执行 dotnet，返回退出码。超过 $TimeoutSec 秒则终止子进程并按失败处理。
#>
function Invoke-Dotnet {
    param(
        [Parameter(Mandatory = $true)][string[]]$Arguments,
        [string]$WorkingDirectory,
        [int]$TimeoutSec = $TimeoutSeconds
    )

    Write-Note ("dotnet " + ($Arguments -join ' '))
    $startInfo = New-ConsoleProcessStartInfo -FileName $script:DotnetPath -Arguments $Arguments -WorkingDirectory $WorkingDirectory
    $milliseconds = ConvertTo-ProcessTimeoutMilliseconds -Seconds $TimeoutSec
    $process = [System.Diagnostics.Process]::Start($startInfo)
    if (-not $process.WaitForExit($milliseconds)) {
        Stop-ProcessTree -Process $process
        return -1000
    }
    return $process.ExitCode
}

<#
.SYNOPSIS
    捕获输出地执行 dotnet，返回 @{ ExitCode; Output; Error }。用于解析 dotnet tool list 的结果。
#>
function Invoke-DotnetCapture {
    param(
        [Parameter(Mandatory = $true)][string[]]$Arguments,
        [string]$WorkingDirectory,
        [int]$TimeoutSec = 120
    )

    $startInfo = New-ConsoleProcessStartInfo -FileName $script:DotnetPath -Arguments $Arguments -WorkingDirectory $WorkingDirectory -Capture
    $milliseconds = ConvertTo-ProcessTimeoutMilliseconds -Seconds $TimeoutSec
    $process = [System.Diagnostics.Process]::Start($startInfo)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    if (-not $process.WaitForExit($milliseconds)) {
        Stop-ProcessTree -Process $process
        return [pscustomobject]@{ ExitCode = -1000; Output = ''; Error = 'dotnet 执行超时' }
    }
    return [pscustomobject]@{
        ExitCode = $process.ExitCode
        Output   = $stdout.Result
        Error    = $stderr.Result
    }
}

<#
.SYNOPSIS
    执行刚安装好的 BBDownT 本体（例如写入 --set-update-source 记录）。返回退出码。
#>
function Invoke-BBDownT {
    param(
        [Parameter(Mandatory = $true)][string]$Executable,
        [Parameter(Mandatory = $true)][string[]]$Arguments,
        [int]$TimeoutSec = 120
    )

    # 不重定向输出：控制台程序按控制台代码页输出，重定向后按 UTF-8 解码会把中文读成乱码。
    $startInfo = New-ConsoleProcessStartInfo -FileName $Executable -Arguments $Arguments
    $milliseconds = ConvertTo-ProcessTimeoutMilliseconds -Seconds $TimeoutSec
    $process = [System.Diagnostics.Process]::Start($startInfo)
    if (-not $process.WaitForExit($milliseconds)) {
        Stop-ProcessTree -Process $process
        return -1000
    }
    return $process.ExitCode
}

function Resolve-FullPath {
    param([string]$Path)

    return [System.IO.Path]::GetFullPath($Path)
}

# ---------- 安装位置解析 ----------

<#
.SYNOPSIS
    程序目录（C# 侧 APP_DIR = Path.GetDirectoryName(Environment.ProcessPath)）：受保护的 cookie/config 放在这里。
    与 DotnetToolInstall.GlobalToolsRoot 同规则兜底：DOTNET_CLI_HOME\.dotnet\tools，否则 %USERPROFILE%\.dotnet\tools。
#>
function Resolve-ToolDirectory {
    $command = Get-Command BBDownT -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command -and $command.Source) {
        return (Split-Path -Parent $command.Source)
    }
    $baseDir = if ($env:DOTNET_CLI_HOME) { $env:DOTNET_CLI_HOME } else { $HOME }
    return (Join-Path (Join-Path $baseDir '.dotnet') 'tools')
}

<#
.SYNOPSIS
    局部工具清单所在目录：dotnet tool 命令必须以它为工作目录。
#>
function Resolve-ManifestDirectory {
    param([string]$StartDirectory)

    $directory = $StartDirectory
    while ($directory) {
        if (Test-Path -LiteralPath (Join-Path $directory '.config\dotnet-tools.json')) { return $directory }
        $parent = Split-Path -Parent $directory
        if (-not $parent -or $parent -eq $directory) { break }
        $directory = $parent
    }
    return $StartDirectory
}

<#
.SYNOPSIS
    解析 dotnet tool list 输出，返回 BBDownT 的版本号字符串（找不到返回 $null）。
#>
function Get-ToolListVersion {
    param(
        [string[]]$ScopeArguments,
        [string]$WorkingDirectory
    )

    $arguments = @('tool', 'list') + $ScopeArguments
    $result = Invoke-DotnetCapture -Arguments $arguments -WorkingDirectory $WorkingDirectory -TimeoutSec 120
    if ($result.ExitCode -ne 0) { return $null }
    foreach ($line in ($result.Output -split "`r?`n")) {
        if ($line -match '^\s*(?<id>\S+)\s+(?<version>[0-9][^\s]*)\s') {
            if ($Matches['id'] -ieq 'BBDownT') { return $Matches['version'] }
        }
    }
    return $null
}

<#
.SYNOPSIS
    探测已安装的 BBDownT：返回 @{ Scope; ToolPath; ManifestDirectory; Version }，Scope 为 None 表示未安装。
#>
function Find-InstalledTool {
    param([string]$RepoRoot)

    $toolDirectory = Resolve-ToolDirectory

    # 1) 全局工具
    $version = Get-ToolListVersion -ScopeArguments @('--global')
    if ($version) {
        return @{ Scope = 'Global'; ToolPath = $toolDirectory; ManifestDirectory = $null; Version = $version }
    }

    # 2) 局部工具：dotnet 会从工作目录向上找 dotnet-tools.json
    $version = Get-ToolListVersion -ScopeArguments @('--local') -WorkingDirectory $RepoRoot
    if ($version) {
        return @{
            Scope            = 'Local'
            ToolPath         = $null
            ManifestDirectory = (Resolve-ManifestDirectory -StartDirectory $RepoRoot)
            Version          = $version
        }
    }

    # 3) 兜底：上一次 --update 留下的记录（BBDownT.update.json）
    $recordPath = Join-Path $toolDirectory 'BBDownT.update.json'
    if (Test-Path -LiteralPath $recordPath) {
        try {
            $record = Get-Content -LiteralPath $recordPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($record -and $record.Scope) {
                $scope = [string]$record.Scope
                if ($scope -ieq 'global') {
                    $path = if ($record.ToolPath) { $record.ToolPath } else { $toolDirectory }
                    return @{ Scope = 'Global'; ToolPath = $path; ManifestDirectory = $null; Version = $record.PackageVersion }
                }
                if ($scope -ieq 'toolpath' -and $record.ToolPath) {
                    return @{ Scope = 'ToolPath'; ToolPath = $record.ToolPath; ManifestDirectory = $null; Version = $record.PackageVersion }
                }
                if ($scope -ieq 'local') {
                    $manifest = if ($record.ManifestPath) { Split-Path -Parent $record.ManifestPath } else { $RepoRoot }
                    return @{ Scope = 'Local'; ToolPath = $null; ManifestDirectory = $manifest; Version = $record.PackageVersion }
                }
            }
        }
        catch {
            Write-WarnLine "更新源记录 $recordPath 无法解析，已忽略。"
        }
    }

    return @{ Scope = 'None'; ToolPath = $null; ManifestDirectory = $null; Version = $null }
}

<#
.SYNOPSIS
    作用域参数。Local 的管理命令不带作用域参数、但必须把工作目录设为清单目录，列表命令要 --local。
#>
function Get-ScopeArguments {
    param(
        [hashtable]$Install,
        [switch]$ForList
    )

    switch ($Install.Scope) {
        'Global' { return @('--global') }
        'ToolPath' {
            if (-not $Install.ToolPath) { throw "--tool-path 作用域缺少目录" }
            return @('--tool-path', $Install.ToolPath)
        }
        'Local' {
            if ($ForList) { return @('--local') }
            return @()
        }
        default { return @() }
    }
}

# ---------- nupkg 候选包 ----------

<#
.SYNOPSIS
    取源目录中版本最高的 BBDownT.*.nupkg（对齐 NupkgInspector.FindCandidateNupkg 的取最高版本语义）。
    返回 @{ Path; Version; VersionText }，无候选返回 $null。
#>
function Pick-CandidateNupkg {
    param([Parameter(Mandatory = $true)][string]$SourceDirectory)

    if (-not (Test-Path -LiteralPath $SourceDirectory)) { return $null }

    $best = $null
    $files = @(Get-ChildItem -LiteralPath $SourceDirectory -File -Filter '*.nupkg' -ErrorAction SilentlyContinue)
    foreach ($file in $files) {
        if (-not ($file.Name -like 'BBDownT.*')) { continue }
        if ($file.Name -like '*.snupkg') { continue }
        $versionText = $file.Name.Substring('BBDownT.'.Length)
        $versionText = $versionText -replace '\.nupkg$', ''
        $parsed = $null
        if (-not [version]::TryParse($versionText, [ref]$parsed)) {
            Write-WarnLine "跳过无法解析版本号的文件：$($file.Name)"
            continue
        }
        if ($null -eq $best -or $parsed -gt $best.Version) {
            $best = @{ Path = $file.FullName; Version = $parsed; VersionText = $versionText }
        }
    }
    return $best
}

# ---------- 受保护状态文件 ----------

<#
.SYNOPSIS
    复制工具目录下存在的受保护文件到 .update-backup-<时间戳>。没有任何受保护文件返回 $null；失败也返回 $null（不阻断安装）。
#>
function Protect-StateFiles {
    param([Parameter(Mandatory = $true)][string]$ToolDirectory)

    try {
        if (-not (Test-Path -LiteralPath $ToolDirectory)) { return $null }
        $present = @()
        foreach ($name in $script:DurableStateFiles) {
            if (Test-Path -LiteralPath (Join-Path $ToolDirectory $name)) { $present += $name }
        }
        if ($present.Count -eq 0) { return $null }

        $backupDirectory = Join-Path $ToolDirectory ($script:BackupDirPrefix + (Get-Date).ToString('yyyyMMddHHmmssffff'))
        $suffix = 1
        while (Test-Path -LiteralPath $backupDirectory) {
            $backupDirectory = (Join-Path $ToolDirectory ($script:BackupDirPrefix + (Get-Date).ToString('yyyyMMddHHmmssffff'))) + '-' + $suffix
            $suffix++
        }
        New-Item -ItemType Directory -Path $backupDirectory -Force | Out-Null
        foreach ($name in $present) {
            Copy-Item -LiteralPath (Join-Path $ToolDirectory $name) -Destination (Join-Path $backupDirectory $name) -Force
        }
        return $backupDirectory
    }
    catch {
        Write-WarnLine "备份受保护状态文件失败：$($_.Exception.Message)"
        return $null
    }
}

<#
.SYNOPSIS
    仅补缺恢复：目标存在且非空绝不覆盖（对齐 UpdateStateGuard.RestoreIfMissing）。
#>
function Restore-StateFiles {
    param(
        [Parameter(Mandatory = $true)][string]$ToolDirectory,
        [Parameter(Mandatory = $true)][string]$BackupDirectory
    )

    try {
        if (-not (Test-Path -LiteralPath $BackupDirectory)) { return }
        foreach ($name in $script:DurableStateFiles) {
            $source = Join-Path $BackupDirectory $name
            $destination = Join-Path $ToolDirectory $name
            if (-not (Test-Path -LiteralPath $source)) { continue }
            $existing = Get-Item -LiteralPath $destination -ErrorAction SilentlyContinue
            if ($existing -and $existing.Length -gt 0) { continue }
            Copy-Item -LiteralPath $source -Destination $destination -Force
        }
    }
    catch {
        Write-FailLine "恢复受保护状态文件失败：$($_.Exception.Message)（备份目录：$BackupDirectory）"
    }
}

<#
.SYNOPSIS
    失败收尾：备份里还有能救回的东西就保留，否则删掉，避免在工具目录留残骸。
#>
function Remove-BackupIfUseless {
    param(
        [Parameter(Mandatory = $true)][string]$ToolDirectory,
        [string]$BackupDirectory
    )

    try {
        if (-not $BackupDirectory -or -not (Test-Path -LiteralPath $BackupDirectory)) { return }
        foreach ($name in $script:DurableStateFiles) {
            $source = Join-Path $BackupDirectory $name
            if (-not (Test-Path -LiteralPath $source)) { continue }
            $destination = Join-Path $ToolDirectory $name
            $existing = Get-Item -LiteralPath $destination -ErrorAction SilentlyContinue
            if (-not $existing -or $existing.Length -ne (Get-Item -LiteralPath $source).Length) {
                Write-FailLine "状态文件可能需要手动恢复，备份保留在：$BackupDirectory"
                return
            }
        }
        Remove-Item -LiteralPath $BackupDirectory -Recurse -Force -ErrorAction SilentlyContinue
    }
    catch {
        Write-WarnLine "清理备份目录失败：$BackupDirectory"
    }
}

# ---------- 主流程 ----------

$startedAt = Get-Date
$backupDirectory = $null
$toolDirectory = $null
$exitCode = 1

try {
    Write-Step 'BBDownT 构建并安装（阻塞到完成）'

    $repoRoot = $PSScriptRoot
    if (-not $repoRoot) { $repoRoot = (Get-Location).Path }
    $projectPath = Join-Path $repoRoot 'BBDownT\BBDownT.csproj'
    if (-not (Test-Path -LiteralPath $projectPath)) {
        throw "未找到工程文件：$projectPath（请把 install.ps1 放在仓库根目录）"
    }
    Write-Note "仓库根：$repoRoot"

    $dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $dotnetCommand) {
        throw "未找到 dotnet，请先安装 .NET SDK 9（README 说明 CI 使用 9.0.317）：dotnet --list-sdks"
    }
    if ($dotnetCommand.Source) { $script:DotnetPath = $dotnetCommand.Source }

    if ([string]::IsNullOrWhiteSpace($SourceDir)) {
        $SourceDir = Join-Path $repoRoot 'artifacts'
    }
    elseif (-not [System.IO.Path]::IsPathRooted($SourceDir)) {
        $SourceDir = Join-Path (Get-Location).Path $SourceDir
    }
    $SourceDir = Resolve-FullPath -Path $SourceDir

    # 正在运行的 BBDownT 会锁住 store 里那份旧程序集：uninstall 只能半失败、install 会认为新版已就位，
    # 结果就是"报告成功却仍跑旧代码"。宁可在这里停住。
    $running = @(Get-Process -Name 'BBDownT' -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        $pids = ($running | ForEach-Object { $_.Id }) -join ', '
        throw "检测到正在运行的 BBDownT（PID: $pids），请先全部退出后再执行本脚本"
    }

    $toolDirectory = Resolve-ToolDirectory

    if ($Global) {
        $install = @{ Scope = 'Global'; ToolPath = $toolDirectory; ManifestDirectory = $null; Version = (Get-ToolListVersion -ScopeArguments @('--global')) }
    }
    elseif ($Local) {
        $manifest = Resolve-ManifestDirectory -StartDirectory $repoRoot
        $install = @{ Scope = 'Local'; ToolPath = $null; ManifestDirectory = $manifest; Version = (Get-ToolListVersion -ScopeArguments @('--local') -WorkingDirectory $manifest) }
    }
    elseif ($ToolPath) {
        $install = @{ Scope = 'ToolPath'; ToolPath = (Resolve-FullPath -Path $ToolPath); ManifestDirectory = $null; Version = (Get-ToolListVersion -ScopeArguments @('--tool-path', (Resolve-FullPath -Path $ToolPath))) }
    }
    else {
        $install = Find-InstalledTool -RepoRoot $repoRoot
    }

    $firstInstall = ($install.Scope -eq 'None')
    if ($firstInstall) {
        Write-Step '未检测到已安装的 BBDownT dotnet tool，走首次安装路径（全局）'
        $install = @{ Scope = 'Global'; ToolPath = $toolDirectory; ManifestDirectory = $null; Version = $null }
    }
    else {
        Write-Step ("检测到已安装：作用域 $($install.Scope)，版本 $(if ($install.Version) { $install.Version } else { '未知' })")
    }

    if (-not $NoPack) {
        Write-Step "重新打包到 $SourceDir"
        $code = Invoke-Dotnet -Arguments @('pack', 'BBDownT/BBDownT.csproj', '-c', $Configuration, '-o', $SourceDir) -WorkingDirectory $repoRoot -TimeoutSec $TimeoutSeconds
        if ($code -ne 0) {
            throw "dotnet pack 失败（退出码 $code，超时返回 -1000），未改动现有安装"
        }
    }
    else {
        Write-Step "已指定 -NoPack，跳过打包，直接使用 $SourceDir 中的 nupkg"
    }

    $candidate = Pick-CandidateNupkg -SourceDirectory $SourceDir
    if (-not $candidate) {
        throw "源目录中没有可用的 BBDownT.*.nupkg：$SourceDir（请先打包，或去掉 -NoPack）"
    }
    Write-Step "候选包：$($candidate.Path)（版本 $($candidate.VersionText)）"

    $scopeArguments = Get-ScopeArguments -Install $install
    $workingDirectory = if ($install.Scope -eq 'Local') { $install.ManifestDirectory } else { $null }

    $backupDirectory = Protect-StateFiles -ToolDirectory $toolDirectory
    if ($backupDirectory) {
        Write-Note "已备份受保护状态文件到 $backupDirectory"
    }

    if (-not $firstInstall) {
        Write-Step '卸载现有版本'
        $code = Invoke-Dotnet -Arguments (@('tool', 'uninstall', 'BBDownT') + $scopeArguments) -WorkingDirectory $workingDirectory -TimeoutSec $TimeoutSeconds
        if ($code -ne 0) {
            Write-WarnLine "dotnet tool uninstall 退出码 $code（仅告警，继续重装）"
        }
    }

    Write-Step '安装'
    $installArguments = @('tool', 'install', 'BBDownT') + $scopeArguments + @('--source', $SourceDir, '--version', $candidate.VersionText)

    $installedVersion = $null
    [void][version]::TryParse([string]$install.Version, [ref]$installedVersion)
    if (-not $firstInstall -and (($null -eq $installedVersion) -or ($candidate.Version -le $installedVersion))) {
        $installArguments += '--allow-downgrade'
    }

    $code = Invoke-Dotnet -Arguments $installArguments -WorkingDirectory $workingDirectory -TimeoutSec $TimeoutSeconds
    if ($code -ne 0) {
        throw "dotnet tool install 失败（退出码 $code，超时为 -1000）。请查看上面的 dotnet 输出；若提示找不到包，通常是 NuGet 官方源可达性或 --source 路径问题（见 README 的 nuget.config 兜底）"
    }

    Write-Step '校验安装结果'
    $installedNowText = Get-ToolListVersion -ScopeArguments (Get-ScopeArguments -Install $install -ForList) -WorkingDirectory $workingDirectory
    if (-not $installedNowText) {
        throw "安装后仍无法通过 dotnet tool list 找到 BBDownT（作用域 $($install.Scope)）"
    }
    $installedNow = $null
    [void][version]::TryParse($installedNowText, [ref]$installedNow)
    if ($null -eq $installedNow -or $installedNow -ne $candidate.Version) {
        throw "版本校验失败：期望 $($candidate.VersionText)，实际 $installedNowText"
    }
    Write-Ok "已装版本 $installedNowText 与候选包一致"

    if ($install.Scope -ne 'Local' -and $install.ToolPath) {
        $storeDirectory = Join-Path $install.ToolPath (".store\BBDownT\$($candidate.VersionText)")
        if (Test-Path -LiteralPath $storeDirectory) {
            $dlls = @(Get-ChildItem -LiteralPath $storeDirectory -Recurse -File -Filter 'BBDownT.dll' -ErrorAction SilentlyContinue)
            if ($dlls.Count -gt 0) {
                Write-Note "落地程序集：$($dlls[0].FullName)"
            }
            else {
                Write-WarnLine "store 目录存在但未找到 BBDownT.dll：$storeDirectory"
            }
        }
        else {
            Write-WarnLine "未找到预期的 store 目录：$storeDirectory（安装仍可能成功，请以 dotnet tool list 为准）"
        }
    }

    if ($backupDirectory) {
        Restore-StateFiles -ToolDirectory $toolDirectory -BackupDirectory $backupDirectory
        Remove-Item -LiteralPath $backupDirectory -Recurse -Force -ErrorAction SilentlyContinue
        $backupDirectory = $null
    }

    if (-not $SkipRecordSource) {
        $bbdownTCommand = Get-Command BBDownT -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($bbdownTCommand -and $bbdownTCommand.Source) {
            Write-Step "记录更新源：--set-update-source $SourceDir"
            try {
                $code = Invoke-BBDownT -Executable $bbdownTCommand.Source -Arguments @('--set-update-source', $SourceDir) -TimeoutSec 120
                if ($code -ne 0) { Write-WarnLine "写入更新源记录失败（退出码 $code），不影响本次安装" }
            }
            catch {
                Write-WarnLine "写入更新源记录失败：$($_.Exception.Message)"
            }
        }
        else {
            Write-WarnLine "PATH 中暂未找到 BBDownT（新开的终端才会生效），已跳过记录更新源；可稍后手动执行：BBDownT --set-update-source `"$SourceDir`""
        }
    }

    $elapsed = (Get-Date) - $startedAt
    Write-Host ''
    Write-Ok ("完成：BBDownT $($candidate.VersionText)（作用域 $($install.Scope)），源目录 $SourceDir，耗时 {0:N1}s" -f $elapsed.TotalSeconds)
    if ($install.Scope -ne 'Local' -and $install.ToolPath -and ($env:Path -notlike "*$($install.ToolPath)*")) {
        Write-WarnLine "工具目录不在当前会话 PATH 中：$($install.ToolPath)（新开终端或手动加入）"
    }
    $exitCode = 0
}
catch {
    Write-FailLine $_.Exception.Message
    if ($backupDirectory) {
        $fallbackToolDirectory = if ($toolDirectory) { $toolDirectory } else { Resolve-ToolDirectory }
        Restore-StateFiles -ToolDirectory $fallbackToolDirectory -BackupDirectory $backupDirectory
        Remove-BackupIfUseless -ToolDirectory $fallbackToolDirectory -BackupDirectory $backupDirectory
        $backupDirectory = $null
    }
    $exitCode = 1
}

exit $exitCode
