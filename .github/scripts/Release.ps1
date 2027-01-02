#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = 'choi0918out/MoaZip-Windows'
. "$PSScriptRoot/ReleaseReadme.ps1"

function Get-BuildVersion([string]$Source) {
    $lines = [regex]::Matches($Source, '(?m)^\s*\$version[ \t]*=[ \t]*''([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})''[ \t]*\r?$')
    if ($lines.Count -ne 1) { throw "build.ps1의 정식 버전 X.Y.Z가 필요합니다." }
    $text = $lines[0].Groups[1].Value
    $v = [version]$text
    if ($v.ToString() -cne $text -or [Math]::Max($v.Major, [Math]::Max($v.Minor, $v.Build)) -gt 65534) {
        throw "앱에서 처리할 수 없는 버전 $text"
    }
    return $v
}

function Get-ReleaseNotes([version]$Version, [string]$Changelog) {
    $heading = [regex]::Escape($Version.ToString())
    $sections = [regex]::Matches($Changelog, "(?ms)^##[ \t]+$heading[ \t]*(?:\r?\n|\z)(.*?)(?=^##[ \t]+|\z)")
    if ($sections.Count -ne 1) { throw "CHANGELOG.md에 정식 항목 '## $Version'이 하나 있어야 합니다." }
    $notes = $sections[0].Groups[1].Value.Trim()
    if (!$notes) { throw "변경 기록이 비어 있습니다." }
    return $notes
}

function Get-ReleasePlan {
    $version = Get-BuildVersion (Get-Content ./build.ps1 -Raw)
    $notes = Get-ReleaseNotes $version (Get-Content ./CHANGELOG.md -Raw)
    $manifest = Get-Content ./engine/Cargo.toml -Raw
    if ($manifest -cnotmatch ('(?m)^version\s*=\s*"' + [regex]::Escape($version.ToString()) + '"[ \t]*\r?$')) {
        throw "Rust 패키지 버전을 $version 버전과 맞춰 주세요."
    }
    $publish = $false
    $reason = '검증 전용'
    $before = $env:PUSH_BEFORE
    if ($env:GITHUB_REPOSITORY -ceq $repo -and $env:GITHUB_EVENT_NAME -ceq 'push' -and
        $env:GITHUB_REF -ceq 'refs/heads/main' -and $before -cne ('0' * 40)) {
        if ($before -cnotmatch '^[0-9a-f]{40}$' -or $env:GITHUB_SHA -cnotmatch '^[0-9a-f]{40}$' -or
            (git rev-parse HEAD) -cne $env:GITHUB_SHA) { throw '푸시 커밋 확인 실패' }
        git merge-base --is-ancestor $before HEAD
        if ($LASTEXITCODE) { throw '이전 main 커밋이 현재 이력에 없습니다.' }
        $workflow = git ls-tree --name-only $before -- .github/workflows/release.yml
        if ($LASTEXITCODE) { throw '이전 워크플로 확인 실패' }
        if ($workflow) {
            $source = git show "$($before):build.ps1"
            if ($LASTEXITCODE) { throw '푸시 직전 버전 확인 실패' }
            $old = Get-BuildVersion ($source -join [Environment]::NewLine)
            if ($version -lt $old) { throw "버전 하향 금지 ($old → $version)" }
            $publish = $version -gt $old
            $reason = if ($publish) { "정식 배포 대상 ($old → $version)" } else { '버전 유지, 검증 전용' }
            if ($version -eq $old) {
                $message = @(git log -1 --format=%B HEAD)
                if ($LASTEXITCODE) { throw '재시도 커밋 확인 실패' }
                # Git이 붙인 줄바꿈만 제외하고 마지막 줄 전체를 대소문자까지 대조한다.
                $last = (($message -join "`n").TrimEnd([char]10) -split "`n")[-1]
                if ($last.Equals("MoaZip-Release-Retry: v$version $before", [StringComparison]::Ordinal)) {
                    $publish = $true
                    $reason = "정식 배포 재시도 ($version)"
                }
            }
        } else { $reason = '워크플로 최초 도입, 검증 전용' }
    }
    return [pscustomobject]@{
        Version = $version; Notes = $notes; Publish = $publish; Reason = $reason
        Tag = "v$version"; FileName = "MoaZip-$version-artifact.zip"
        ZipName = "MoaZip-$version-win-x64.zip"; SetupName = "MoaZip-$version-setup-x64.exe"
    }
}

function Get-ReleaseFiles($Plan, [string]$Directory) {
    $files = @(Get-ChildItem -LiteralPath $Directory -File -Force)
    if ($files.Count -ne 2) { throw '배포 파일 이름 또는 개수 오류' }
    foreach ($name in $Plan.ZipName, $Plan.SetupName) {
        $match = @($files | Where-Object Name -CEQ $name)
        if ($match.Count -ne 1 -or $match[0].Length -le 0 -or $match[0].Length -gt 64MB -or
            $match[0].Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw '배포 파일 이름, 경로 또는 크기 오류' }
        $file = $match[0]
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        [pscustomobject]@{
            Name = $name; Path = $file.FullName; Size = $file.Length; Hash = $hash
            Url = "https://github.com/$repo/releases/download/$($Plan.Tag)/$name"
        }
    }
}

function Expand-ReleaseBundle($Plan, $Archive, [string]$Root) {
    if ($Archive.Entries.Count -ne 2) { throw '보관본 항목 개수 오류' }
    $names = $Plan.ZipName, $Plan.SetupName
    foreach ($name in $names) {
        $entry = $Archive.GetEntry($name)
        if (!$entry -or $entry.Length -le 0 -or $entry.Length -gt 64MB -or
            ($entry.ExternalAttributes -band 0x410) -or (($entry.ExternalAttributes -shr 16) -band 0xF000) -notin 0,0x8000) {
            throw "보관본 항목 이름, 경로 또는 크기 오류 · $name"
        }
    }
    # 두 경로를 확인한 뒤 새 폴더에 고정 파일명으로만 쓴다. 선언한 크기도 신뢰하지 않는다.
    $stage = New-Item -ItemType Directory -Path (Join-Path $Root ([guid]::NewGuid().ToString('N')))
    $buffer = [byte[]]::new(65536)
    foreach ($name in $names) {
        $entry = $Archive.GetEntry($name)
        $output = [IO.File]::Open((Join-Path $stage.FullName $name), 'CreateNew', 'Write', 'None')
        try {
            $source = $entry.Open()
            try {
                while (($count = $source.Read($buffer, 0, $buffer.Length)) -gt 0) {
                    if ($output.Length + $count -gt $entry.Length) { throw '보관본 항목 크기 초과' }
                    $output.Write($buffer, 0, $count)
                }
                if ($output.Length -ne $entry.Length) { throw '보관본 항목 크기 불일치' }
            } finally { $source.Dispose() }
        } finally { $output.Dispose() }
    }
    Get-ReleaseFiles $Plan $stage.FullName
}

# 작업 간 전달용 ZIP에는 두 배포 파일만 넣고 공개 시에는 내부 파일만 사용한다.
function Get-ReleasePackage($Plan, [string]$Directory, [string]$ExpectedHash) {
    $root = Get-Item -LiteralPath $Directory -Force
    if (!$root.PSIsContainer -or $root.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw '보관 폴더 경로 오류'
    }
    $path = Join-Path $root.FullName $Plan.FileName
    $verify = $PSBoundParameters.ContainsKey('ExpectedHash')
    if ($verify) {
        $items = @(Get-ChildItem -LiteralPath $root.FullName -Force)
        if ($items.Count -ne 1 -or $items[0].PSIsContainer -or !$items[0].Name.Equals($Plan.FileName, [StringComparison]::Ordinal) -or
            $items[0].Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or $items[0].Length -le 0 -or $items[0].Length -gt 129MB) {
            throw '보관본 이름, 개수 또는 크기 오류'
        }
        $stream = [IO.File]::OpenRead($path)
    } else {
        $original = @(Get-ReleaseFiles $Plan $root.FullName)
        $stream = [IO.File]::Open($path, 'CreateNew', 'ReadWrite', 'None')
    }
    try {
        if (!$verify) {
            $archive = [IO.Compression.ZipArchive]::new($stream, 'Create', $true)
            try {
                foreach ($file in $original) {
                    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.Path, $file.Name, 'NoCompression')
                }
            } finally { $archive.Dispose() }
            $stream.Position = 0
        }
        $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
        if ($verify -and $hash -cne $ExpectedHash) { throw '빌드와 보관본 SHA-256 불일치' }
        $stream.Position = 0
        $archive = [IO.Compression.ZipArchive]::new($stream, 'Read', $true)
        try { $packages = @(Expand-ReleaseBundle $Plan $archive $root.FullName) }
        finally { $archive.Dispose() }
        if (!$verify) {
            for ($i = 0; $i -lt 2; $i++) {
                if ($original[$i].Hash -cne $packages[$i].Hash) { throw '패키지 구성 중 파일 변경 감지' }
            }
        }
        return [pscustomobject]@{ Path = $path; Size = $stream.Length; Hash = $hash; Packages = $packages }
    } finally { $stream.Dispose() }
}

function Test-UpdatePackage($Plan, $Bundle) {
    $Packages = $Bundle.Packages
    foreach ($file in $Packages) {
        $line = "$($file.Name) · $($file.Size)바이트 · SHA-256 $($file.Hash)"
        Write-Host $line
        if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $line }
    }
    if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value '작업 간 전달용 묶음 ZIP' }
    $metadata = @{
        tag_name = $Plan.Tag; draft = $false; prerelease = $false
        assets = @(foreach ($file in $Packages) {
            @{ name = $file.Name; size = $file.Size; digest = "sha256:$($file.Hash)"; browser_download_url = $file.Url }
        })
    }
    $metadata | ConvertTo-Json -Depth 4 | Set-Content ./build/release.json -Encoding utf8
    & ./build/UpdateTest.exe --local ./build/release.json $Packages[0].Path
    if ($LASTEXITCODE) { throw '앱 업데이트 패키지 검사 실패' }
}

function Invoke-ReleaseApi([string]$Path, [string]$Method = 'GET', $Body, [string]$Upload) {
    $options = @{
        Headers = @{ Authorization = "Bearer $env:GITHUB_TOKEN"; Accept = 'application/vnd.github+json' }
        Method = $Method; TimeoutSec = 120
        Uri = "https://api.github.com/repos/$repo/$Path"
    }
    if ($Path -ceq 'graphql') { $options.Uri = 'https://api.github.com/graphql' }
    if ($Upload) {
        $options.Uri = "https://uploads.github.com/repos/$repo/$Path"
        $options.InFile = $Upload
        $options.ContentType = if ($Upload.EndsWith('.zip')) { 'application/zip' } else { 'application/octet-stream' }
    } elseif ($Body) {
        $options.Body = $Body | ConvertTo-Json -Depth 8 -Compress
        $options.ContentType = 'application/json; charset=utf-8'
    }
    Invoke-RestMethod @options
}

function Assert-ReleaseTarget($Plan, [long]$DraftId = 0) {
    # 최신 표시가 옛 버전에 붙었거나, 태그가 삭제된 릴리스와 초안이 있어도 보호한다.
    $refs = Invoke-ReleaseApi 'git/matching-refs/tags/v'
    $tags = @(foreach ($ref in $refs) {
        $name = $ref.ref -creplace '^refs/tags/', ''
        if ($DraftId -and $name -ceq $Plan.Tag) {
            if ($ref.object.sha -cne $env:GITHUB_SHA) { throw '태그 대상 변경 감지' }
            continue
        }
        $name
    })
    for ($page = 1; ; $page++) {
        $items = Invoke-ReleaseApi "releases?per_page=100&page=$page"
        foreach ($item in $items) {
            if (!$DraftId -or $item.id -ne $DraftId) { $tags += $item.tag_name }
        }
        if ($items.Count -lt 100) { break }
    }
    foreach ($tag in $tags) {
        if ($tag -cmatch '^v([0-9]+\.[0-9]+)(\.[0-9]+)?$') {
            $existing = if ($Matches[2]) { [version]$tag.Substring(1) } else { [version]"$($Matches[1]).0" }
            if ($existing -ge $Plan.Version) { throw "같거나 더 높은 버전이 있습니다 ($tag)." }
        }
    }
    if ($DraftId -and (Invoke-ReleaseApi "git/ref/tags/$($Plan.Tag)").object.sha -cne $env:GITHUB_SHA) {
        throw '배포 태그 확인 실패'
    }
    if ((Invoke-ReleaseApi 'git/ref/heads/main').object.sha -cne $env:GITHUB_SHA) {
        throw 'main이 변경되어 이전 커밋을 배포할 수 없습니다.'
    }
}

function Assert-ReleaseAsset($Release, $Plan, $Packages, [long]$Id, [bool]$Draft) {
    if ($Release.id -ne $Id -or $Release.tag_name -cne $Plan.Tag -or $Release.draft -ne $Draft -or
        $Release.prerelease -or $Release.assets.Count -ne 2) { throw '릴리스 상태 또는 자산 개수 오류' }
    foreach ($file in $Packages) {
        $asset = @($Release.assets | Where-Object name -CEQ $file.Name)
        if ($asset.Count -ne 1 -or $asset[0].state -cne 'uploaded' -or $asset[0].size -ne $file.Size -or
            $asset[0].digest -ne "sha256:$($file.Hash)" -or (!$Draft -and $asset[0].browser_download_url -cne $file.Url)) {
            throw "릴리스 이름, 크기, SHA-256 또는 주소 불일치 · $($file.Name)"
        }
    }
}

function Test-PublicDownload($File) {
    $temp = New-TemporaryFile
    try {
        Invoke-WebRequest -Uri $File.Url -OutFile $temp.FullName -TimeoutSec 120
        if ((Get-Item -LiteralPath $temp.FullName).Length -ne $File.Size -or
            (Get-FileHash -LiteralPath $temp.FullName -Algorithm SHA256).Hash -cne $File.Hash) {
            throw '공개 다운로드 SHA-256 불일치'
        }
    } finally { Remove-Item -LiteralPath $temp.FullName }
}

function Update-ReleaseReadme($Plan) {
    $source = Get-Content -LiteralPath ./README.md -AsByteStream -Raw
    $content = [Convert]::ToBase64String((ConvertTo-ReleaseReadme $source $Plan.Version))
    $original = [Convert]::ToBase64String($source)
    if ($content -ceq $original) {
        Write-Host "README가 이미 $($Plan.Version) 버전입니다."
        return
    }
    if ((Invoke-ReleaseApi 'git/ref/heads/main').object.sha -cne $env:GITHUB_SHA) {
        throw '배포 도중 main이 변경되었습니다.'
    }
    $blob = git rev-parse "$($env:GITHUB_SHA):README.md"
    if ($LASTEXITCODE -or $blob -cnotmatch '^[0-9a-f]{40}$') { throw '배포 커밋의 README blob 확인 실패' }
    $file = Invoke-ReleaseApi 'contents/README.md?ref=main'
    if ($file.type -cne 'file' -or $file.path -cne 'README.md' -or $file.encoding -cne 'base64' -or
        $file.sha -cne $blob -or ($file.content -replace '\s', '') -cne $original) {
        throw 'main의 README 내용 또는 blob SHA가 배포 커밋과 다릅니다.'
    }
    # 조회 직후에 다른 커밋이 올라와도 GitHub가 갱신을 원자적으로 거부하도록 한다.
    $result = Invoke-ReleaseApi 'graphql' POST @{
        query = 'mutation($input: CreateCommitOnBranchInput!) { createCommitOnBranch(input: $input) { commit { oid } } }'
        variables = @{ input = @{
            branch = @{ repositoryNameWithOwner = $repo; branchName = 'main' }
            expectedHeadOid = $env:GITHUB_SHA
            message = @{ headline = "모아집 $($Plan.Version) README 다운로드 링크 갱신" }
            fileChanges = @{ additions = @(@{ path = 'README.md'; contents = $content }) }
        } }
    }
    if ($result.PSObject.Properties['errors'] -and $result.errors) {
        throw "GitHub README 커밋 거부 · $($result.errors[0].message)"
    }
    $oid = $result.data.createCommitOnBranch.commit.oid
    if ($oid -cnotmatch '^[0-9a-f]{40}$' -or $oid -ceq $env:GITHUB_SHA) { throw 'README 커밋 확인 실패' }
    Write-Host "README 갱신 완료 $oid"
}

function Publish-MoaZip($Plan, $Bundle) {
    $Packages = $Bundle.Packages
    if ($Packages.Count -ne 2 -or $Packages[0].Name -cne $Plan.ZipName -or $Packages[1].Name -cne $Plan.SetupName) {
        throw '배포 파일 구성 오류'
    }
    if (!$Plan.Publish -or !$env:GITHUB_TOKEN) { throw '배포 조건을 만족하지 않습니다.' }
    Assert-ReleaseTarget $Plan
    # 새 참조만 생성한다. 동시 생성 충돌 시 GitHub가 요청을 거부한다.
    $tag = Invoke-ReleaseApi 'git/refs' POST @{ ref = "refs/tags/$($Plan.Tag)"; sha = $env:GITHUB_SHA }
    if ($tag.object.sha -cne $env:GITHUB_SHA) { throw '생성된 태그 확인 실패' }
    $draft = Invoke-ReleaseApi 'releases' POST @{
        tag_name = $Plan.Tag; target_commitish = $env:GITHUB_SHA; name = "모아집 $($Plan.Version)"
        body = $Plan.Notes; draft = $true; prerelease = $false
    }
    $id = [long]$draft.id
    if ($id -le 0 -or !$draft.draft -or $draft.tag_name -cne $Plan.Tag) { throw '초안 생성 확인 실패' }
    foreach ($file in $Packages) {
        $null = Invoke-ReleaseApi "releases/$id/assets?name=$($file.Name)" POST -Upload $file.Path
    }
    Assert-ReleaseTarget $Plan $id
    Assert-ReleaseAsset (Invoke-ReleaseApi "releases/$id") $Plan $Packages $id $true
    $null = Invoke-ReleaseApi "releases/$id" PATCH @{ draft = $false; make_latest = 'true' }

    # 공개 직후 최신 API와 다운로드 주소에 반영되기까지 잠시 걸릴 수 있다.
    for ($attempt = 1; ; $attempt++) {
        try {
            Assert-ReleaseAsset (Invoke-ReleaseApi 'releases/latest') $Plan $Packages $id $false
            foreach ($file in $Packages) {
                Test-PublicDownload $file
                Write-Host "최신 릴리스와 다운로드 검증 완료 $($file.Name) $($file.Size)바이트 SHA-256 $($file.Hash)"
            }
            break
        } catch {
            if ($attempt -ge 5) { throw }
            Start-Sleep -Seconds 5
        }
    }
    try {
        Update-ReleaseReadme $Plan
    } catch {
        throw "$($Plan.Tag) 공개 및 다운로드 검증 완료. README 자동 갱신 실패 · $($_.Exception.Message) 재배포하지 말고 최신 main의 README 제목과 다운로드 링크만 확인해 수정하세요."
    }
}
