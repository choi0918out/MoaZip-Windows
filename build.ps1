#Requires -Version 7.0
param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$compiler = "$net\csc.exe"
$version = '2.16.0'
. "$PSScriptRoot/.github/scripts/ReleaseReadme.ps1"
$readme = ConvertTo-ReleaseReadme (Get-Content -LiteralPath ./README.md -AsByteStream -Raw) $version
$dist = "dist\$version\MoaZip"
$package = "dist\MoaZip-$version-win-x64.zip"
New-Item -Path "build","$dist\licenses" -ItemType Directory -Force | Out-Null
$files = @{
  '7z.dll' = '500DB9EB17F3C21B729BA41DD02ECFE1823DA05028C7E4BA129084CC74CC364E'
  '7z.exe' = 'DC0493429FE28136FCB177A0E77C9875CBB3B0BFF5F2F8EEBA4DF302E98CEF76'
  '7z2606-src.tar.xz' = 'A4E374C8F864F51DF48C2CFD0E1413EC3B2EA030DEAE852D6A655402EBB61AC4'
}
foreach($name in $files.Keys) {
    if ((Get-FileHash -LiteralPath "vendor\$name").Hash -ne $files[$name]) {throw "Check vendor\$name"}
}
$flags = @('/nologo','/platform:x64','/codepage:65001','/optimize+','/warnaserror+','/r:System.Security.dll')
$wpf = @("/r:$net\WPF\PresentationCore.dll","/r:$net\WPF\PresentationFramework.dll","/r:$net\WPF\WindowsBase.dll","/r:System.Drawing.dll","/r:System.Windows.Forms.dll","/r:System.Xaml.dll","/r:Microsoft.CSharp.dll","/r:$net\WPF\UIAutomationClient.dll","/r:$net\WPF\UIAutomationTypes.dll")
$core = @('src\SevenZip.cs','src\Archive.cs','src\ArchiveEdit.cs','src\ArchiveRepack.cs','src\ArchiveCover.cs','src\ArchiveLaunch.cs','src\OutputPlan.cs','src\Volumes.cs','src\RustZip.cs','src\ZipNames.cs','src\Performance.cs','src\Storage.cs','src\Transfer.cs')
$updates = @('/r:System.Net.Http.dll','/r:System.Runtime.Serialization.dll','/r:System.IO.Compression.dll','src\Releases.cs','src\UpdateFiles.cs','src\InstallRecord.cs','src\UpdateHelper.cs','src\Updates.cs')
$app = $core + $updates + @('src\App.cs','src\Navigation.cs','src\Launch.cs','src\FileView.cs','src\DragOut.cs','src\DropLocation.cs','src\ArchiveBar.cs','src\Editing.cs','src\Repack.cs','src\Attach.cs','src\Preview.cs','src\Theme.cs','src\Preferences.cs','src\OperationDefaults.cs','src\Extraction.cs','/resource:src\Preferences.xaml,Preferences.xaml','src\Batch.cs','src\Associations.cs','src\DefaultNavigation.cs','src\Formats.cs','src\Explorer.cs','src\ExplorerDialog.cs','src\Dialogs.cs','src\Vault.cs','src\VaultDialogs.cs')
function Assert-ProcessExit {
    if ($LASTEXITCODE -ne 0) {throw "Process failed with exit code $LASTEXITCODE"}
}
$visualStudio = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$visualStudio) {throw 'Visual Studio x64 C++ build tools required'}
$vc = Join-Path $visualStudio 'VC\Auxiliary\Build\vcvars64.bat'
& cmd.exe /d /c "call ""$vc"" >nul && cl.exe /nologo /utf-8 /O2 /EHsc /std:c++17 /MT /LD /W4 /WX /guard:cf /Fobuild\ExplorerCommand.obj src\ExplorerCommand.cpp ole32.lib shlwapi.lib uuid.lib /link /guard:cf /EXPORT:DllGetClassObject,PRIVATE /EXPORT:DllCanUnloadNow,PRIVATE /OUT:build\MoaZipMenu.dll /IMPLIB:build\MoaZipMenu.lib"
if ($LASTEXITCODE) {throw 'Explorer command build failed'}
Copy-Item -LiteralPath build\MoaZipMenu.dll -Destination $dist -Force
$triple='x86_64-pc-windows-msvc'
$env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS='-C target-feature=+crt-static'
$manifest = 'engine\Cargo.toml'
& cargo build --release --locked --target $triple --manifest-path $manifest
Assert-ProcessExit
$target = if($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { 'engine\target' }
Copy-Item -LiteralPath "$target\$triple\release\moazip-core.exe" -Destination build -Force
Copy-Item -LiteralPath "$target\$triple\release\moazip-core.exe" -Destination $dist -Force
& $compiler @flags @wpf /out:build\Icon.exe tests\Icon.cs src\Formats.cs
Assert-ProcessExit
& .\build\Icon.exe build $dist
Assert-ProcessExit
New-Item -ItemType Directory -Path "$dist\icons" -Force | Out-Null
Copy-Item -Path 'build\icons\*.ico' -Destination "$dist\icons" -Force
& "$net\MSBuild.exe" src\Markup.proj /nologo /verbosity:minimal
Assert-ProcessExit
function Get-MarkupResource([string]$name) {
    "/resource:build\markup\MoaZip.g.resources,$name.g.resources"
}
if ($Test) {
    & $compiler @flags @wpf /r:System.IO.Compression.dll /out:build\Startup.exe tests\Startup.cs
    Assert-ProcessExit
    & cargo test --release --locked --target $triple --manifest-path $manifest
    Assert-ProcessExit
    Copy-Item -LiteralPath 'vendor\7z.dll' -Destination build -Force
    & $compiler @flags /define:BENCHMARK /out:build\ZipBenchmark.exe @core tests\ZipBenchmark.cs
    Assert-ProcessExit
    & $compiler @flags /out:build\Streams.exe @core tests\Streams.cs
    Assert-ProcessExit
    & .\build\Streams.exe
    Assert-ProcessExit
    & $compiler @flags /out:build\Smoke.exe /r:System.IO.Compression.dll @core tests\Smoke.cs
    Assert-ProcessExit
    if(Get-Command makecab.exe -ErrorAction SilentlyContinue) {
        & makecab.exe README.md build\manual.cab | Out-Null
        Assert-ProcessExit
    }
    & .\build\Smoke.exe
    Assert-ProcessExit
    & $compiler @flags /out:build\EditTest.exe /r:System.IO.Compression.dll /r:System.Drawing.dll @core tests\EditTest.cs tests\RepackSample.cs
    Assert-ProcessExit
    & .\build\EditTest.exe
    Assert-ProcessExit
    & $compiler @flags /out:build\LaunchTest.exe /r:System.IO.Compression.dll @core tests\LaunchTest.cs
    Assert-ProcessExit
    & .\build\LaunchTest.exe
    Assert-ProcessExit
    & $compiler @flags /out:build\RepackTest.exe /r:System.IO.Compression.dll /r:System.Drawing.dll @core tests\RepackTest.cs tests\RepackSample.cs
    Assert-ProcessExit
    & .\build\RepackTest.exe
    Assert-ProcessExit
    & $compiler @flags /out:build\EncodingTest.exe /r:System.IO.Compression.dll @core tests\EncodingTest.cs
    Assert-ProcessExit
    & .\build\EncodingTest.exe
    Assert-ProcessExit
    & $compiler @flags @wpf /r:System.IO.Compression.dll /out:build\Render.exe /main:Render (Get-MarkupResource 'Render') @app tests\Render.cs tests\RepackSample.cs
    Assert-ProcessExit
    & $compiler @flags @wpf /r:System.IO.Compression.dll /out:build\QuickTest.exe /main:QuickTest (Get-MarkupResource 'QuickTest') @app tests\QuickTest.cs
    Assert-ProcessExit
    & .\build\QuickTest.exe
    Assert-ProcessExit
    & $compiler @flags @wpf /r:System.IO.Compression.dll /out:build\ShellDrop.exe /main:ShellDrop (Get-MarkupResource 'ShellDrop') @app tests\ShellDrop.cs
    Assert-ProcessExit
    & .\build\ShellDrop.exe
    Assert-ProcessExit
    & $compiler @flags @wpf /win32manifest:tests\ExplorerTest.manifest /out:build\ExplorerTest.exe /main:ExplorerTest (Get-MarkupResource 'ExplorerTest') @app tests\ExplorerTest.cs
    Assert-ProcessExit
    & .\build\Render.exe
    Assert-ProcessExit
    & $compiler @flags /out:build\VaultTest.exe @core src\Vault.cs tests\VaultTest.cs
    Assert-ProcessExit
    & $compiler @flags @wpf "/r:$net\WPF\UIAutomationProvider.dll" /define:UPDATE_HTTP_TEST /out:build\Interaction.exe /main:Interaction (Get-MarkupResource 'Interaction') @app tests\Interaction.cs tests\LaunchTest.cs tests\RepackSample.cs
    Assert-ProcessExit
}
& $compiler @flags @wpf /define:MOAZIP_RELEASE /target:winexe /win32icon:src\Moa.ico "/out:$dist\MoaZip.exe" (Get-MarkupResource 'MoaZip') @app
Assert-ProcessExit
Copy-Item -LiteralPath 'vendor\7z.dll' -Destination $dist -Force
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot "$dist\README.md"), $readme)
Copy-Item -LiteralPath 'vendor\License.txt','vendor\copying.txt','vendor\7z2606-src.tar.xz' -Destination "$dist\licenses" -Force
$meta = (& cargo metadata --format-version 1 --locked --filter-platform $triple --manifest-path $manifest | ConvertFrom-Json)
Assert-ProcessExit
$credits = New-Object System.Text.StringBuilder
foreach($pkg in $meta.packages) {
    if ($pkg.name -eq 'moazip-core') {continue}
    [void]$credits.AppendLine("==== $($pkg.name) $($pkg.version) / $($pkg.license) ====")
    [void]$credits.AppendLine($pkg.repository)
    $files = Get-ChildItem -LiteralPath (Split-Path $pkg.manifest_path) -File | Where-Object {$_.Name -match '^(LICEN|COPYING|NOTICE|UNLICENSE|COPYRIGHT)'}
    if (!$files) {throw "Missing license for $($pkg.name)"}
    if($pkg.name -eq 'lz4-sys') {$files=@($files)+(Get-Item (Join-Path (Split-Path $pkg.manifest_path) 'liblz4\lib\LICENSE'))}
    if($pkg.name -eq 'zstd-sys') {$files=@($files)+(Get-Item (Join-Path (Split-Path $pkg.manifest_path) 'zstd\LICENSE'))}
    foreach($f in $files) {
        [void]$credits.AppendLine($f.Name)
        [void]$credits.AppendLine([IO.File]::ReadAllText($f.FullName))
    }
}
[IO.File]::WriteAllText((Join-Path $PSScriptRoot "$dist\licenses\Rust-dependencies.txt"),$credits.ToString())
$sysroot=(& rustc --print sysroot)
Assert-ProcessExit
Copy-Item -LiteralPath "$sysroot\share\doc\rust\COPYRIGHT-library.html" -Destination "$dist\licenses" -Force
Compress-Archive -LiteralPath $dist -DestinationPath $package -Force
$setup = "dist\MoaZip-$version-setup-x64.exe"
$setupSources = @('/r:System.Net.Http.dll','/r:System.Runtime.Serialization.dll','/r:System.IO.Compression.dll',
    '/win32icon:src\Moa.ico','src\Setup.cs','src\SetupWindow.cs','src\InstallRecord.cs','src\Releases.cs',
    'src\UpdateFiles.cs','src\Formats.cs','build\Payload.cs')
$zipHash = (Get-FileHash -LiteralPath $package).Hash
function Write-SetupMetadata([string]$Tool) {
    @"
[assembly: System.Reflection.AssemblyVersion("$version.0")]
namespace Moa { internal static class Payload {
    internal const string Zip="$zipHash",Tool="$Tool";
} }
"@ | Set-Content -LiteralPath build\Payload.cs -Encoding utf8NoBOM
}
Write-SetupMetadata ''
& $compiler @flags @wpf /target:winexe /define:UNINSTALL /out:build\Uninstall.exe @setupSources
Assert-ProcessExit
Write-SetupMetadata (Get-FileHash -LiteralPath build\Uninstall.exe).Hash
& $compiler @flags @wpf /target:winexe "/resource:$package,MoaZip.zip" /resource:build\Uninstall.exe,Uninstall.exe "/out:$setup" @setupSources
Assert-ProcessExit
Get-FileHash -LiteralPath $package,$setup | Format-List
if ($Test) {
    & $compiler @flags @wpf /define:UPDATE_HTTP_TEST /out:build\UpdateTest.exe /main:UpdateTest (Get-MarkupResource 'UpdateTest') @app tests\UpdateTest.cs
    Assert-ProcessExit
    & $compiler @flags @wpf /define:SETUP_TEST /out:build\SetupTest.exe @setupSources tests\SetupTest.cs
    Assert-ProcessExit
    $oldZip = 'dist\MoaZip-2.12.0-win-x64.zip'
    $fixtures = @($package)
    if (Test-Path -LiteralPath $oldZip) { $fixtures += $oldZip }
    & .\build\SetupTest.exe $setup @fixtures
    Assert-ProcessExit
    & .\build\UpdateTest.exe @fixtures
    Assert-ProcessExit
    $previous = @{}
    if ((Test-Path -LiteralPath 'dist\2.11\MoaZip') -and (Test-Path -LiteralPath 'dist\MoaZip-2.11-win-x64.zip')) {
        $previous.PreviousVersion = '2.11'
    }
    & .\tests\DeployCurrent.ps1 -Version $version @previous
}
& .\deploy-current.ps1 -Version $version

