#Requires -Version 7.0
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+(\.\d+)?$')][string]$Version,
    [ValidatePattern('^\d+\.\d+(\.\d+)?$')][string]$PreviousVersion
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$build = Join-Path $root 'build'
$temp = Join-Path $build ('deploy-test-' + [guid]::NewGuid().ToString('N'))
$deploy = "$temp\deploy-current.ps1"
$source = "$temp\dist\$Version\MoaZip"
$current = "$temp\dist\Current"

function Get-Snapshot($path) {
    $items = foreach ($file in Get-ChildItem -LiteralPath $path -Recurse -Force -File) {
        [IO.Path]::GetRelativePath($path, $file.FullName) + '=' + (Get-FileHash -LiteralPath $file.FullName).Hash
    }
    return ($items | Sort-Object) -join [Environment]::NewLine
}

function Assert-Rejected {
    try { & $deploy -Version $Version }
    catch {
        if ($_.Exception.Message -notlike '*Current 배치 실패*') { throw }
        return
    }
    throw '배치를 중단해야 하는 조건에서 성공했습니다.'
}

try {
    [void][IO.Directory]::CreateDirectory("$temp\dist")
    Copy-Item -LiteralPath "$root\deploy-current.ps1" -Destination $deploy
    foreach ($v in $PreviousVersion, $Version) {
        if (!$v) { continue }
        [void][IO.Directory]::CreateDirectory("$temp\dist\$v")
        Copy-Item -LiteralPath "$root\dist\$v\MoaZip" -Destination "$temp\dist\$v" -Recurse -Force
        Copy-Item -LiteralPath "$root\dist\MoaZip-$v-win-x64.zip" -Destination "$temp\dist"
        if ($v -eq $Version -and $PreviousVersion -eq '2.11') {
            if ((Get-ChildItem -LiteralPath $current -Recurse -File).Count -ne 28) { throw '기존 구성 불일치' }
            $legacy = Get-Snapshot $current
            [void][IO.Directory]::CreateDirectory("$current\Associations")
            Set-Content -LiteralPath "$current\Associations\MoaZip-Default.rar" -Value 'keep'
            Assert-Rejected
            if ((Get-Content -LiteralPath "$current\Associations\MoaZip-Default.rar") -ne 'keep') { throw '구버전 파일 손실' }
            Remove-Item -LiteralPath "$current\Associations\MoaZip-Default.rar"
            [IO.Directory]::Delete("$current\Associations")
            if ((Get-Snapshot $current) -ne $legacy) { throw '이전 버전 변경' }
        }
        & $deploy -Version $v
        if ((Get-Snapshot $current) -ne (Get-Snapshot "$root\dist\$v\MoaZip")) { throw "배치 불일치 $v" }
    }
    $original = Get-Snapshot $current
    & $deploy -Version $Version
    if ([version]$Version -ge [version]'2.11.1') {
        $settings = Get-ChildItem -LiteralPath "$current\Associations" -File -Force
        if ($settings.Count -ne 18 -or ($settings | Where-Object Length) -or
            (Get-ChildItem -LiteralPath $current -Recurse -File).Count -ne 46) { throw '새 구성 불일치' }
        $rar = 'Associations\MoaZip-Default.rar'
        foreach ($directory in $source,$current) {
            $path = "$directory\$rar"
            Move-Item -LiteralPath $path -Destination $temp
            Assert-Rejected
            Set-Content -LiteralPath $path -Value 'keep'
            Assert-Rejected
            if ((Get-Content -LiteralPath $path) -ne 'keep') { throw '변경된 설정 파일 손실' }
            Remove-Item -LiteralPath $path
            Move-Item -LiteralPath "$temp\MoaZip-Default.rar" -Destination $path
            [IO.File]::Create("$directory\Associations\keep.rar").Dispose()
            Assert-Rejected
            Remove-Item -LiteralPath "$directory\Associations\keep.rar"
        }
        Move-Item -LiteralPath "$current\icons\zip.ico" -Destination $temp
        [IO.File]::Create("$current\icons\zip.ico").Dispose()
        Assert-Rejected
        Remove-Item -LiteralPath "$current\icons\zip.ico"
        Move-Item -LiteralPath "$temp\zip.ico" -Destination "$current\icons"
        Move-Item -LiteralPath "$current\Associations" -Destination $temp
        New-Item -ItemType Junction -Path "$current\Associations" -Target "$temp\Associations" | Out-Null
        try { Assert-Rejected } finally { [IO.Directory]::Delete("$current\Associations") }
        Move-Item -LiteralPath "$temp\Associations" -Destination $current
        if ((Get-Snapshot $current) -ne $original) { throw '설정 파일 검증 중 손실' }
    }
    $dll = [IO.File]::Open("$current\MoaZipMenu.dll", 'Open', 'Read', 'Read')
    try { Assert-Rejected } finally { $dll.Dispose() }
    Move-Item -LiteralPath "$source\icons\zip.ico" -Destination $temp
    Assert-Rejected
    Move-Item -LiteralPath "$temp\zip.ico" -Destination "$source\icons"
    Add-Content -LiteralPath "$source\README.md" -Value 'changed'
    Assert-Rejected
    Copy-Item -LiteralPath "$root\dist\$Version\MoaZip\README.md" -Destination $source -Force
    Set-Content -LiteralPath "$current\icons\keep.ico" -Value 'keep'
    Assert-Rejected
    if ((Get-Content -LiteralPath "$current\icons\keep.ico") -ne 'keep') { throw '추가 파일 손실' }
    Remove-Item -LiteralPath "$current\icons\keep.ico"
    [void][IO.Directory]::CreateDirectory("$current\keep")
    Assert-Rejected
    [IO.Directory]::Delete("$current\keep")
    New-Item -ItemType Junction -Path "$current\link" -Target $source | Out-Null
    try { Assert-Rejected } finally { [IO.Directory]::Delete("$current\link") }
    if ((Get-Snapshot $current) -ne $original) { throw '기존 배포 파일 변경' }
    Set-Content -LiteralPath "$source\keep.txt" -Value 'keep'
    Compress-Archive -LiteralPath $source -DestinationPath "$temp\dist\MoaZip-$Version-win-x64.zip" -Force
    Assert-Rejected
    if ((Get-Snapshot $current) -ne $original) { throw '보관 폴더의 추가 파일 유입' }
    if (Get-ChildItem -LiteralPath "$temp\dist" -Force -Filter '.Current*') { throw '임시 파일 잔존' }
    Write-Host 'Current 배치 테스트 통과'
} finally {
    if ([IO.Path]::GetDirectoryName($temp) -eq $build -and [IO.Directory]::Exists($temp)) {
        Remove-Item -LiteralPath $temp -Recurse -Force
    }
}
