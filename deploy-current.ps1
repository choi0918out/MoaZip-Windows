#Requires -Version 7.0
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+(\.\d+)?$')]
    [string]$Version
)
$ErrorActionPreference = 'Stop'
$dist = Join-Path $PSScriptRoot 'dist'
$source = "$dist\$Version\MoaZip"
$package = "$dist\MoaZip-$Version-win-x64.zip"
$current = "$dist\Current"
$id = [guid]::NewGuid().ToString('N')
$stage = "$dist\.Current-stage-$id"
$previous = "$dist\.Current-previous-$id"

# 빌드와 ZIP에 같은 불필요한 파일이 들어간 경우도 거른다.
$baseFiles = 'MoaZip.exe','moazip-core.exe','MoaZipMenu.dll','7z.dll','README.md',
         'licenses\7z2606-src.tar.xz','licenses\copying.txt','licenses\License.txt',
         'licenses\COPYRIGHT-library.html','licenses\Rust-dependencies.txt'
$extensions = 'zip 7z rar tar zst zstd tzst lz4 gz tgz bz2 xz cab iso jar zipx apk epub'.Split(' ')
$baseFiles += $extensions | ForEach-Object { "icons\$_.ico" }

$settingsFiles = $extensions | ForEach-Object { "Associations\MoaZip-Default.$_" }

function Assert-PlainPath($path) {
    if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) {
        throw "연결된 경로는 사용할 수 없습니다. $path"
    }
}

function Assert-Layout($root) {
    Assert-PlainPath $root
    Assert-PlainPath "$root\MoaZip.exe"
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo("$root\MoaZip.exe")
    if ($info.ProductName -ne '모아집') { throw "모아집 실행 파일을 확인하세요. $root" }
    $folders = 'icons','licenses'
    $files = $baseFiles
    if ([version]$info.FileVersion -ge [version]'2.11.1.0') {
        $folders += 'Associations'
        $files += $settingsFiles
    }
    $expected = $folders + $files
    $count = 0
    foreach ($folder in @('') + $folders) {
        foreach ($item in Get-ChildItem -LiteralPath (Join-Path $root $folder) -Force) {
            Assert-PlainPath $item.FullName
            $name = [IO.Path]::GetRelativePath($root, $item.FullName)
            if ($name -notin $expected -or $item.PSIsContainer -ne ($name -in $folders)) {
                throw "배포 대상 외 항목을 별도 보관하세요. $($item.FullName)"
            }
            if (!$item.PSIsContainer -and (($name -in $settingsFiles) -ne ($item.Length -eq 0))) {
                throw "파일 크기를 확인하세요. $name"
            }
            $count++
        }
    }
    if ($count -ne $expected.Count) { throw "배포 파일이 누락되었습니다. $root" }
    return [pscustomobject]@{ Version=$info.FileVersion; Folders=$folders; Files=$files }
}

function Copy-VerifiedPackage($layout) {
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        if ($zip.Entries.Count -ne $layout.Files.Count) { throw "ZIP 항목 수를 확인하세요. $package" }
        foreach ($folder in $layout.Folders) { [void][IO.Directory]::CreateDirectory("$stage\$folder") }
        foreach ($file in $layout.Files) {
            $entry = $zip.GetEntry("MoaZip/" + $file.Replace('\','/'))
            if (!$entry) { throw "ZIP에서 파일을 찾을 수 없습니다. $file" }
            [IO.File]::Copy("$source\$file", "$stage\$file")
            $stream = $entry.Open()
            try { $hash = (Get-FileHash -InputStream $stream).Hash }
            finally { $stream.Dispose() }
            if ($hash -ne (Get-FileHash -LiteralPath "$stage\$file").Hash) {
                throw "ZIP과 배포 파일의 내용이 다릅니다. $file"
            }
        }
    } finally { $zip.Dispose() }
}

$lock = $null
try {
    Assert-PlainPath $dist
    $lock = [IO.FileStream]::new("$dist\.Current.lock", 'CreateNew', 'Write', 'None', 1, [IO.FileOptions]::DeleteOnClose)
    Assert-PlainPath "$dist\$Version"
    Assert-PlainPath $package
    $layout = Assert-Layout $source
    $fileVersion = $layout.Version
    if ($fileVersion -ne ($Version + '.0' * (4 - $Version.Split('.').Count))) {
        throw "실행 파일 버전($fileVersion)이 $Version 보관본과 다릅니다."
    }
    Copy-VerifiedPackage $layout

    if (Test-Path -LiteralPath $current) {
        $old = Assert-Layout $current
        foreach ($file in $old.Files) {
            # 실행 중인 앱과 탐색기가 로드한 DLL도 쓰기 잠금을 확인한다.
            [IO.File]::Open("$current\$file", 'Open', 'ReadWrite', 'None').Dispose()
        }
        [IO.Directory]::Move($current, $previous)
    }
    try { [IO.Directory]::Move($stage, $current) }
    catch {
        if ([IO.Directory]::Exists($previous)) { [IO.Directory]::Move($previous, $current) }
        throw
    }
    if ([IO.Directory]::Exists($previous)) {
        try {
            # 검사가 끝난 뒤 추가된 파일은 지우지 않는다.
            foreach ($file in $old.Files) { [IO.File]::Delete("$previous\$file") }
            foreach ($folder in $old.Folders) { [IO.Directory]::Delete("$previous\$folder") }
            [IO.Directory]::Delete($previous)
        } catch { Write-Warning "이전 폴더 정리가 끝나지 않았습니다. $previous" }
    }
    Write-Host "모아집 $Version 배치 완료. $current\MoaZip.exe"
} catch {
    if ([IO.Directory]::Exists($previous)) { Write-Warning "이전 배포본 보존 위치 $previous" }
    throw "Current 배치 실패. $($_.Exception.Message) 모아집과 파일을 사용 중인 프로그램을 닫고 원인을 해결한 뒤 .\deploy-current.ps1 -Version $Version 을 다시 실행하세요."
} finally {
    if ($lock) { $lock.Dispose() }
    if ([IO.Path]::GetDirectoryName($stage) -eq $dist -and [IO.Directory]::Exists($stage)) {
        [IO.Directory]::Delete($stage, $true)
    }
}
