#Requires -Version 7.0
param([Parameter(Mandatory)][string]$Package)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$temp = Join-Path $root ('build\update-host-' + [guid]::NewGuid().ToString('N'))
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$flags = @('/nologo','/platform:x64','/codepage:65001','/optimize+','/warnaserror+','/target:winexe','/define:UPDATE_TEST',
    "/r:$net\WPF\PresentationCore.dll","/r:$net\WPF\PresentationFramework.dll","/r:$net\WPF\WindowsBase.dll",
    '/r:System.Xaml.dll','/r:System.Net.Http.dll','/r:System.Runtime.Serialization.dll','/r:System.IO.Compression.dll')
$files = 'src\Releases.cs','src\UpdateFiles.cs','src\UpdateHelper.cs','src\Formats.cs','tests\UpdateHost.cs'
try {
    $env:MOAZIP_TEST_ROOT=$temp
    [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Package).Path,$temp)
    $current="$temp\MoaZip"
    $exe="$current\MoaZip.exe"
    & "$net\csc.exe" @flags /define:NEXT_BUILD "/out:$exe" @files
    if ($LASTEXITCODE) {throw '테스트 새 버전 컴파일 실패'}
    Compress-Archive -LiteralPath $current -DestinationPath "$temp\next.zip"
    & "$net\csc.exe" @flags "/out:$exe" @files
    if ($LASTEXITCODE) {throw '테스트 이전 버전 컴파일 실패'}
    foreach ($scenario in 'cancel','locked','crash','normal') {
        $env:MOAZIP_SCENARIO=$scenario
        $trace="$temp\trace.txt"
        [IO.File]::WriteAllText($trace,'')
        $lock=$null
        try {
            if ($scenario -eq 'locked') {$lock=[IO.File]::OpenRead("$current\MoaZipMenu.dll")}
            $p=Start-Process -FilePath $exe -WorkingDirectory $current -WindowStyle Hidden -PassThru
            if (!$p.WaitForExit(30000) -or $p.ExitCode) {throw "도우미 준비 실패 $scenario $([IO.File]::ReadAllText($trace))"}
            $expected=if ($scenario -eq 'normal') {'3.0.1.0'} else {'3.0.0.0'}
            $signal=if ($scenario -eq 'cancel') {'cancelled'} else {"ready $expected"}
            $until=[DateTime]::UtcNow.AddSeconds(22)
            do {
                Start-Sleep -Milliseconds 200
                $log=[IO.File]::ReadAllText($trace)
                if ($log.Contains($signal) -and !(Get-ChildItem -LiteralPath $temp -Force -Filter '.MoaZip-*')) {break}
            } while ([DateTime]::UtcNow -lt $until)
            if (!$log.Contains($signal) -or (Get-ChildItem -LiteralPath $temp -Force -Filter '.MoaZip-*') -or
                [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion -ne $expected) {
                throw "결과 불일치 $scenario $log"
            }
            if ($scenario -in 'locked','crash' -and !$log.Contains('failed')) {throw "실패 처리 불일치 $scenario"}
            Start-Sleep -Milliseconds 1550
            Write-Host "도우미 격리 시험 통과 $scenario"
        } finally {if ($lock) {$lock.Dispose()}}
    }
} finally {
    $env:MOAZIP_TEST_ROOT=$null
    $env:MOAZIP_SCENARIO=$null
    if ([IO.Path]::GetDirectoryName($temp) -eq "$root\build" -and [IO.Directory]::Exists($temp)) {
        Remove-Item -LiteralPath $temp -Recurse -Force
    }
}
