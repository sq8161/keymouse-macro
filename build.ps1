# 文件名：build.ps1
# 文件功能：编译键鼠宏操作并生成可分发的ZIP压缩包。
# 文件用途：使用Windows内置.NET Framework编译器构建应用与运行时核心库。
$ErrorActionPreference = 'Stop'
$sourceDirectory = Join-Path $PSScriptRoot 'src'
$outputDirectory = Join-Path $PSScriptRoot 'out'
$packageDirectory = Join-Path $outputDirectory '键鼠宏操作'
$runtimeDirectory = Join-Path $packageDirectory 'runtime'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) {
    throw '找不到Windows的.NET Framework编译器。'
}

New-Item -ItemType Directory -Path $runtimeDirectory -Force | Out-Null
$commonArguments = @('/nologo', '/codepage:65001', '/optimize+', '/warnaserror+', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll')
$coreLibrary = Join-Path $runtimeDirectory 'MacroPad.Core.dll'
$coreSources = @((Join-Path $sourceDirectory 'WinInput.cs'), (Join-Path $sourceDirectory 'Macros.cs'), (Join-Path $sourceDirectory 'KeyboardTimeline.cs'), (Join-Path $sourceDirectory 'RawInputCapture.cs'))
& $compiler @commonArguments /target:library "/out:$coreLibrary" @coreSources
if ($LASTEXITCODE -ne 0) { throw '核心库编译失败。' }

$application = Join-Path $packageDirectory '键鼠宏操作.exe'
$manifest = Join-Path $sourceDirectory 'app.manifest'
$icon = Join-Path $PSScriptRoot 'assets\app-icon.ico'
$uiSources = @((Join-Path $sourceDirectory 'Program.cs'), (Join-Path $sourceDirectory 'MacroViews.cs'), (Join-Path $sourceDirectory 'AppSettings.cs'), (Join-Path $sourceDirectory 'SettingsDialog.cs'), (Join-Path $sourceDirectory 'AppUpdate.cs'), (Join-Path $sourceDirectory 'UpdateInstaller.cs'))
& $compiler @commonArguments /target:winexe /platform:anycpu /r:System.Net.Http.dll /r:System.IO.Compression.dll "/out:$application" "/r:$coreLibrary" "/win32manifest:$manifest" "/win32icon:$icon" @uiSources
if ($LASTEXITCODE -ne 0) { throw '桌面应用编译失败。' }

Copy-Item -LiteralPath (Join-Path $sourceDirectory 'app.config') -Destination ($application + '.config') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '使用说明.txt') -Destination $packageDirectory -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $packageDirectory -Force
Copy-Item -LiteralPath $icon -Destination (Join-Path $packageDirectory 'app-icon.ico') -Force
$version = [Reflection.AssemblyName]::GetAssemblyName($application).Version.ToString(3)
$archive = Join-Path $outputDirectory "keymouse-macro-$version-windows.zip"
$pendingArchive = $archive + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
try {
    # 只打包发布文件，避免把本地录制和设置带入ZIP。
    $zip = [System.IO.Compression.ZipFile]::Open($pendingArchive, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($relativePath in @('键鼠宏操作.exe', '键鼠宏操作.exe.config', '使用说明.txt', 'LICENSE', 'app-icon.ico', 'runtime/MacroPad.Core.dll')) {
            $sourceFile = Join-Path $packageDirectory $relativePath
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $sourceFile, "键鼠宏操作/$relativePath") | Out-Null
        }
        $zip.CreateEntry('键鼠宏操作/record/') | Out-Null
    }
    finally { $zip.Dispose() }
    Move-Item -LiteralPath $pendingArchive -Destination $archive -Force
}
finally { [System.IO.File]::Delete($pendingArchive) }
$checksum = $archive + '.sha256'
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath $checksum -Value ($hash + '  ' + [IO.Path]::GetFileName($archive)) -Encoding Ascii
Get-Item -LiteralPath $archive, $checksum | Select-Object FullName, Length
