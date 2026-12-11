#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDir,
    [Parameter(Mandatory)][string]$OutputDir,
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')][string]$Version
)

$ErrorActionPreference = 'Stop'
$entries = @(Get-ChildItem -LiteralPath $PublishDir -Force)
if ($entries.Count -ne 1 -or $entries[0].Name -cne 'SerialLog.App.exe' -or $entries[0].PSIsContainer) {
    throw '轻量构建目录必须只有 SerialLog.App.exe，不得包含数据、运行时旁文件或更新助手。'
}
$source = $entries[0].FullName
$info = [Diagnostics.FileVersionInfo]::GetVersionInfo($source)
if ($info.FileVersion -ne "$Version.0") { throw "轻量 EXE 版本不匹配：$($info.FileVersion)" }

$bytes = [IO.File]::ReadAllBytes($source)
$pe = [System.Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($bytes, $false))
try {
    if ($pe.PEHeaders.CoffHeader.Machine -ne 'Amd64' -or $pe.PEHeaders.PEHeader.Subsystem -ne 'WindowsGui') {
        throw '轻量 EXE 必须使用 win-x64 GUI 宿主，以显示缺少运行时的安装提示。'
    }
} finally { $pe.Dispose() }

# .NET HostModel 单文件标记前的 8 字节记录清单偏移量。
$signature = [Convert]::FromHexString('8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE')
$latin = [Text.Encoding]::Latin1
$position = $latin.GetString($bytes).IndexOf($latin.GetString($signature), [StringComparison]::Ordinal)
if ($position -lt 8) { throw '轻量 EXE 缺少 .NET 单文件清单。' }
$header = [BitConverter]::ToInt64($bytes, $position - 8)
if ($header -lt 1 -or $header -gt $bytes.Length - 38) { throw '单文件清单偏移量无效。' }

$stream = [IO.MemoryStream]::new($bytes, $false)
$reader = [IO.BinaryReader]::new($stream)
try {
    $stream.Position = $header
    $major = $reader.ReadUInt32()
    $null = $reader.ReadUInt32()
    $count = $reader.ReadInt32()
    if ($major -ne 6 -or $count -lt 1 -or $count -gt 4096) { throw '不支持的单文件清单版本或文件数。' }
    $null = $reader.ReadString()
    $null = $reader.ReadInt64()
    $null = $reader.ReadInt64()
    $configOffset = $reader.ReadInt64()
    $configLength = $reader.ReadInt64()
    $null = $reader.ReadUInt64()
    if ($configOffset -lt 1 -or $configOffset -gt $header -or $configLength -lt 1 -or $configLength -gt $header - $configOffset) {
        throw '单文件 runtimeconfig.json 的位置无效。'
    }
    $embedded = @(for ($index = 0; $index -lt $count; $index++) {
        $null = $reader.ReadInt64()
        $null = $reader.ReadInt64()
        $null = $reader.ReadInt64()
        $null = $reader.ReadByte()
        $reader.ReadString()
    })
    $runtime = ([Text.Encoding]::UTF8.GetString($bytes, [int]$configOffset, [int]$configLength) | ConvertFrom-Json).runtimeOptions
} finally { $reader.Dispose() }

$desktop = @($runtime.frameworks | Where-Object { $_.name -eq 'Microsoft.WindowsDesktop.App' -and $_.version -match '^10\.' })
if ($runtime.tfm -ne 'net10.0' -or $desktop.Count -ne 1 -or $runtime.includedFrameworks -or
    ($embedded -match '(^|[/\\])(coreclr|hostfxr|hostpolicy|PresentationFramework|System\.Private\.CoreLib)\.dll$')) {
    throw '轻量 EXE 必须依赖外部 .NET 10 Desktop Runtime，不得内置运行时。'
}
if ($embedded -match '(^|[/\\])(data|workspace\.json)([/\\]|$)|\.log$|(^|[/\\])SerialLog\.Updater\.exe$') {
    throw '轻量 EXE 不得内嵌用户数据、日志或独立更新助手。'
}

New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
$destination = Join-Path $OutputDir "SerialLog-v$Version-win-x64-lite.exe"
$checksum = "$destination.sha256.txt"
if ((Test-Path -LiteralPath $destination) -or (Test-Path -LiteralPath $checksum)) { throw '轻量发布资产已存在，未覆盖。' }
Copy-Item -LiteralPath $source -Destination $destination
$hash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
Set-Content -LiteralPath $checksum -Encoding ascii -Value $hash
Write-Output "轻量单 EXE：$destination；$($bytes.Length) 字节；依赖 .NET Desktop Runtime $($desktop[0].version) (x64)；SHA256=$hash"
