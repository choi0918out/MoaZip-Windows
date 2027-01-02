#Requires -Version 7.0
# 임시 파일과 모의 Git/GitHub 응답만 사용한다.
. "$PSScriptRoot/../.github/scripts/Release.ps1"

function Assert-Test($Ok, $Message) {
    if (!$Ok) { throw "배포 테스트 실패 · $Message" }
}

function Assert-Rejected([scriptblock]$Action, $Pattern) {
    try { & $Action | Out-Null }
    catch {
        if ($_.Exception.Message -match $Pattern) { return }
        throw
    }
    throw "배포 금지 조건을 통과했습니다 · $Pattern"
}

function git {
    $script:LASTEXITCODE = 0
    switch ($args[0]) {
        'rev-parse' {
            if ($args[1] -ceq 'HEAD') { return $env:GITHUB_SHA }
            Assert-Test ($args[1] -ceq "$($env:GITHUB_SHA):README.md") '배포 커밋의 README 확인'
            return $blobSha
        }
        'log' {
            Assert-Test (($args -join ' ') -ceq 'log -1 --format=%B HEAD') '현재 커밋 메시지 검사'
            return $commitText
        }
        'merge-base' { return }
        'ls-tree' { if ($hasWorkflow) { return '.github/workflows/release.yml' } }
        'show' {
            Assert-Test ($args[1] -ceq "$($env:PUSH_BEFORE):build.ps1") '푸시 직전 커밋 사용'
            return ('$version = ''{0}''' -f $old)
        }
        default { throw '예상하지 않은 Git 명령' }
    }
}

function Invoke-ReleaseApi($Path, $Method = 'GET', $Body, $Upload) {
    $calls.Add("$Method $Path")
    $commit = @{ object = @{ sha = $env:GITHUB_SHA } }
    switch ("$Method $Path") {
        'GET git/matching-refs/tags/v' { return ,@(@{ ref = "refs/tags/$existingTag" }) }
        'GET releases?per_page=100&page=1' { return ,@(@{ id = 1; tag_name = $existingRelease }) }
        'GET git/ref/heads/main' {
            if ($lateChange -and $calls.Contains('다운로드')) { return @{ object = @{ sha = '변경' } } }
            if ($stale -or ($changed -and $calls.Contains('POST releases'))) { return @{ object = @{ sha = '변경' } } }
            return $commit
        }
        'POST git/refs' {
            Assert-Test ($Body.sha -ceq $env:GITHUB_SHA -and $Body.ref -ceq 'refs/tags/v2.12.0') '태그 대상'
            return $commit
        }
        'POST releases' {
            Assert-Test ($Body.draft -and $Body.body -ceq '- 배포 내용' -and $Body.target_commitish -ceq $env:GITHUB_SHA) '초안 내용'
            return $release
        }
        'POST releases/2/assets?name=MoaZip-2.12.0-win-x64.zip' {
            Assert-Test ($Upload -ceq $zip.Path) '업로드 경로'
            return
        }
        'POST releases/2/assets?name=MoaZip-2.12.0-setup-x64.exe' {
            Assert-Test ($Upload -ceq $setup.Path) '설치형 업로드 경로'
            return
        }
        'GET git/ref/tags/v2.12.0' { return $commit }
        'GET releases/2' { return $release }
        'PATCH releases/2' {
            Assert-Test (!$Body.draft -and $Body.make_latest -ceq 'true') '최신 릴리스 공개'
            $release.draft = $false
            return
        }
        'GET releases/latest' { return $release }
        'GET contents/README.md?ref=main' { return $readme }
        'POST graphql' {
            $request = $Body.variables.input
            $fields = $request.branch.Keys
            Assert-Test ($fields.Count -eq 2 -and $fields -ccontains 'repositoryNameWithOwner' -and
                $fields -ccontains 'branchName' -and $fields -notcontains 'refName') 'README 커밋 브랜치 필드 검증'
            Assert-Test ($Body.query -cmatch 'createCommitOnBranch' -and $request.expectedHeadOid -ceq $env:GITHUB_SHA -and
                $request.branch.repositoryNameWithOwner -ceq $repo -and $request.branch.branchName -ceq 'main') 'main 변경 방지'
            $files = $request.fileChanges.additions
            Assert-Test ($files.Count -eq 1 -and $files[0].path -ceq 'README.md' -and
                $files[0].contents -ceq $expectedReadme) 'README 제목과 다운로드 링크만 갱신'
            if ($conflict) { return [pscustomobject]@{ errors = @(@{ message = '동시 변경' }) } }
            return @{ data = @{ createCommitOnBranch = @{ commit = @{ oid = 'e' * 40 } } } }
        }
        default { throw "예상하지 않은 API 호출 $Method $Path" }
    }
}

function Invoke-WebRequest($Uri, $OutFile, $TimeoutSec) {
    $file = if ($Uri -ceq $zip.Url) { $zip } else { $setup }
    Assert-Test ($Uri -ceq $file.Url) '공개 URL'
    Copy-Item -LiteralPath $file.Path -Destination $OutFile -Force
    if ($badDownload -and $file -eq $setup) { Add-Content -LiteralPath $OutFile -Value '변경' }
    $calls.Add('다운로드')
}
function Start-Sleep($Seconds) {}

$names = 'GITHUB_REPOSITORY','GITHUB_EVENT_NAME','GITHUB_REF','PUSH_BEFORE','GITHUB_SHA','GITHUB_TOKEN'
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
$tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).ProviderPath
$testId = [guid]::NewGuid().ToString('N')
$temp = New-Item -ItemType Directory -Path (Join-Path $tempRoot $testId)
Push-Location -LiteralPath $temp.FullName
try {
    $env:GITHUB_TOKEN = '테스트'
    $env:GITHUB_REPOSITORY = 'choi0918out/MoaZip-Windows'
    $env:GITHUB_EVENT_NAME = 'push'
    $env:GITHUB_REF = 'refs/heads/main'
    $env:GITHUB_SHA = 'a' * 40
    $env:PUSH_BEFORE = 'b' * 40
    New-Item -ItemType Directory -Path engine, incoming, dist, invalid | Out-Null
    'version = "2.12.0"' | Set-Content ./engine/Cargo.toml
    '$version = ''2.12.0''' | Set-Content ./build.ps1
    $changelog = @'
# 변경 기록

## 2.13.0 (미공개 로컬판)
- 제외

## 2.12.0
- 배포 내용

## 2.11.1
- 이전 버전
'@
    $changelog | Set-Content ./CHANGELOG.md
    Assert-Rejected { Get-BuildVersion '$version = ''2.12''' } '정식 버전'
    Assert-Rejected { Get-BuildVersion '$version = ''02.12.0''' } '처리할 수 없는'
    Assert-Rejected { Get-ReleaseNotes '2.13.0' $changelog } '정식 항목'
    Assert-Rejected { Get-ReleaseNotes '2.12.0' ($changelog + [Environment]::NewLine + $changelog) } '정식 항목'
    Assert-Rejected { Get-ReleaseNotes '2.12.0' '## 2.12.0' } '비어'
    $old = '2.9.9'
    $hasWorkflow = $false
    Assert-Test (!(Get-ReleasePlan).Publish) '워크플로 도입'
    $hasWorkflow = $true
    $env:GITHUB_EVENT_NAME = 'workflow_dispatch'
    Assert-Test (!(Get-ReleasePlan).Publish) '수동 실행'
    $env:GITHUB_EVENT_NAME = 'push'
    $env:GITHUB_REF = 'refs/heads/other'
    Assert-Test (!(Get-ReleasePlan).Publish) '다른 브랜치'
    $env:GITHUB_REF = 'refs/heads/main'
    $plan = Get-ReleasePlan
    Assert-Test ($plan.Publish -and $plan.Notes -ceq '- 배포 내용') '정식 버전 상승과 변경 기록 추출'
    $old = '2.12.0'
    $retry = "MoaZip-Release-Retry: v2.12.0 $env:PUSH_BEFORE"
    foreach ($commitText in @('일반 커밋', $retry.Replace('v2.12.0','v2.11.0'), $retry.Replace($env:PUSH_BEFORE,$env:GITHUB_SHA),
            $retry.ToLowerInvariant(), " $retry", "$retry ", "$retry`n다른 줄")) {
        Assert-Test (!(Get-ReleasePlan).Publish) '동일 버전 재시도 문구 불일치'
    }
    $commitText = @('같은 버전 수정', '', $retry, '')
    $retryPlan = Get-ReleasePlan
    Assert-Test ($retryPlan.Publish -and $retryPlan.Reason -match '재시도') '버전과 이전 커밋을 명시한 재시도'
    $env:GITHUB_EVENT_NAME = 'workflow_dispatch'
    Assert-Test (!(Get-ReleasePlan).Publish) '수동 재시도 차단'
    $env:GITHUB_EVENT_NAME = 'push'
    Write-Host '동일 버전 재시도 문구와 이전 커밋 검증 통과'
    $old = '2.13.0'
    Assert-Rejected { Get-ReleasePlan } '하향'
    '테스트' | Set-Content ./dist/other.zip
    Assert-Rejected { Get-ReleasePackage $plan ./dist } '개수'
    '설치형' | Set-Content "./dist/$($plan.SetupName)"
    Assert-Rejected { Get-ReleasePackage $plan ./dist } '이름'
    Rename-Item -LiteralPath ./dist/other.zip -NewName $plan.ZipName
    $built = Get-ReleasePackage $plan ./dist
    Copy-Item -LiteralPath $built.Path -Destination ./incoming
    Assert-Rejected { Get-ReleasePackage $plan ./incoming '' } 'SHA-256'
    $packages = Get-ReleasePackage $plan ./incoming $built.Hash
    $zip, $setup = $packages.Packages
    Assert-Test ($packages.Hash -ceq $built.Hash -and $packages.Packages.Count -eq 2 -and
        $zip.Hash -ceq $built.Packages[0].Hash -and $setup.Hash -ceq $built.Packages[1].Hash) '보관본 재검증'
    Assert-Rejected { Get-ReleasePackage $plan ./incoming $built.Hash } '개수'
    $invalidPath = Join-Path $temp.FullName "invalid/$($plan.FileName)"
    foreach ($bad in 'folder/other.exe', $plan.ZipName, 'empty', 'reparse', 'extra') {
        $archive = [IO.Compression.ZipFile]::Open($invalidPath, 'Create')
        try {
            $name = if ($bad -in 'empty','reparse','extra') { $plan.SetupName } else { $bad }
            foreach ($entryName in $plan.ZipName, $name) {
                $file = $archive.CreateEntry($entryName)
                if ($bad -eq 'reparse') { $file.ExternalAttributes = 0x400 }
                $out = $file.Open()
                try { if ($bad -ne 'empty') { $out.WriteByte(1) } }
                finally { $out.Dispose() }
            }
            if ($bad -eq 'extra') { [void]$archive.CreateEntry('extra') }
        } finally { $archive.Dispose() }
        $hash = (Get-FileHash -LiteralPath $invalidPath).Hash
        Assert-Rejected { Get-ReleasePackage $plan ./invalid $hash } '보관본 항목'
        Assert-Test (@(Get-ChildItem ./invalid -Force).Count -eq 1) '잘못된 묶음은 추출 전에 거부'
        Remove-Item -LiteralPath $invalidPath
    }
    Copy-Item -LiteralPath $built.Path -Destination $invalidPath
    Add-Content -LiteralPath $invalidPath -Value '변경'
    Assert-Rejected { Get-ReleasePackage $plan ./invalid $built.Hash } 'SHA-256'
    Write-Host '단일 보관본 생성·재검증·변조·중복·경로·크기·추가 항목 차단 통과'
    $calls = [Collections.Generic.List[string]]::new()
    $asset = @{
        name = $plan.ZipName; size = $zip.Size; state = 'uploaded'
        digest = "sha256:$($zip.Hash.ToLowerInvariant())"; browser_download_url = $zip.Url
    }
    $setupAsset = @{
        name = $plan.SetupName; size = $setup.Size; state = 'uploaded'
        digest = "sha256:$($setup.Hash.ToLowerInvariant())"; browser_download_url = $setup.Url
    }
    $release = @{ id = 2; tag_name = $plan.Tag; draft = $true; prerelease = $false; assets = @($setupAsset, $asset) }
    $existingTag = 'v2.12'
    $existingRelease = 'v2.11.1'
    $stale = $changed = $badDownload = $lateChange = $conflict = $false
    $blobSha = 'c' * 40
    $base = "https://github.com/$repo/releases/download"
    $link = "### [⬇ 모아집 다운로드 (Windows x64 · ZIP)]($base/v2.11.1/MoaZip-2.11.1-win-x64.zip)"
    $header = "# 모아집 2.11.1`r`n`r`n$link"
    $tail = "`n`n한글 2.11.1 [이전 버전]($base/v2.11.1/MoaZip-2.11.1-win-x64.zip)"
    $original = "`u{feff}$header$tail"
    $exeLink = "### [⬇ 모아집 다운로드 (Windows x64 · 설치형 EXE)]($base/v2.12.0/MoaZip-2.12.0-setup-x64.exe)"
    $zipLink = "### [⬇ 모아집 다운로드 (Windows x64 · 포터블 ZIP)]($base/v2.12.0/MoaZip-2.12.0-win-x64.zip)"
    $updated = "`u{feff}# 모아집 2.12.0`r`n`r`n$exeLink`r`n`r`n$zipLink$tail"
    $next = ConvertTo-ReleaseReadme ([Text.Encoding]::UTF8.GetBytes($updated)) '2.13.0'
    Assert-Test ([Text.Encoding]::UTF8.GetString($next) -ceq $updated.Replace('2.12.0','2.13.0')) '두 링크 갱신'
    Assert-Rejected { ConvertTo-ReleaseReadme ([Text.Encoding]::UTF8.GetBytes($updated.Replace('setup-', 'bad-'))) '2.13.0' } 'README'
    $expectedReadme = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($updated))
    $original | Set-Content ./README.md -NoNewline -Encoding utf8NoBOM
    $readme = @{
        type = 'file'; path = 'README.md'; encoding = 'base64'; sha = $blobSha
        content = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($original), 'InsertLineBreaks')
    }
    foreach ($invalid in @($link, '# 모아집 2.11.1', "$header`n$link", "$header`n# 모아집 2.11.1",
            $header.Replace('github.com', 'example.org'), $header.Replace('/v2.11.1/', '/v2.10.0/'))) {
        Assert-Rejected { ConvertTo-ReleaseReadme ([Text.Encoding]::UTF8.GetBytes($invalid)) $plan.Version } 'README'
    }
    $old = '2.12.0'
    $commitText = '일반 커밋'
    Assert-Rejected { Publish-MoaZip (Get-ReleasePlan) $packages } '배포 조건'
    Assert-Test (!$calls.Count) '검증 전용 실행에서 API 호출 차단'
    Assert-Rejected { Publish-MoaZip $retryPlan $packages } '같거나 더 높은'
    Assert-Rejected { Publish-MoaZip $plan $packages } '같거나 더 높은'
    $existingTag = 'v2.11.1'
    $existingRelease = 'v2.13.0'
    Assert-Rejected { Publish-MoaZip $retryPlan $packages } '같거나 더 높은'
    Assert-Rejected { Publish-MoaZip $plan $packages } '같거나 더 높은'
    $existingRelease = 'v2.11.1'
    $stale = $true
    Assert-Rejected { Publish-MoaZip $plan $packages } 'main'
    Assert-Test (!($calls -match '^POST')) '이미 지난 커밋 또는 기존 릴리스 보호'
    $stale = $false
    $changed = $true
    Assert-Rejected { Publish-MoaZip $plan $packages } 'main'
    $changed = $false
    $release.assets = @($asset)
    Assert-Rejected { Publish-MoaZip $plan $packages } '개수'
    $release.assets = @($setupAsset, $asset)
    $setupAsset.size++
    Assert-Rejected { Publish-MoaZip $plan $packages } '불일치'
    $setupAsset.size--
    $asset.digest = 'sha256:0'
    Assert-Rejected { Publish-MoaZip $plan $packages } '불일치'
    Assert-Test (!($calls -match '^PATCH|graphql|contents/')) '검증 전 공개와 README 변경 차단'
    $asset.digest = "sha256:$($zip.Hash.ToLowerInvariant())"
    $calls.Clear()
    Publish-MoaZip $plan $packages 6>$null
    Assert-Test (($calls[-7..-1] -join ',') -ceq 'PATCH releases/2,GET releases/latest,다운로드,다운로드,GET git/ref/heads/main,GET contents/README.md?ref=main,POST graphql') '공개 및 다운로드 확인 후 README 갱신'
    Assert-Test ([Convert]::ToBase64String((Get-Content ./README.md -AsByteStream -Raw), 'InsertLineBreaks') -ceq $readme.content) '로컬 원본 유지'
    $calls.Clear()
    $updated | Set-Content ./README.md -NoNewline -Encoding utf8NoBOM
    Update-ReleaseReadme $plan 6>$null
    Assert-Test (!$calls.Count) '같은 내용은 커밋 생략'
    $original | Set-Content ./README.md -NoNewline -Encoding utf8NoBOM
    $readme.sha = 'd' * 40
    Assert-Rejected { Update-ReleaseReadme $plan } 'blob SHA'
    $readme.sha = $blobSha
    $readme.content = $expectedReadme
    Assert-Rejected { Update-ReleaseReadme $plan } '내용'
    Assert-Test (!($calls -match '^POST')) 'README 불일치 시 커밋 차단'
    $readme.content = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($original))
    $calls.Clear()
    $release.draft = $true
    $lateChange = $true
    Assert-Rejected { Publish-MoaZip $plan $packages 6>$null } '검증 완료.*main이 변경'
    Assert-Test (!($calls -match 'graphql')) '공개 후 main 변경 시 커밋 차단'
    $lateChange = $false
    $calls.Clear()
    $release.draft = $true
    $conflict = $true
    Assert-Rejected { Publish-MoaZip $plan $packages 6>$null } '검증 완료.*동시 변경.*재배포하지'
    Assert-Test (@($calls -match '다운로드').Count -eq 2 -and @($calls -match 'graphql').Count -eq 1) '충돌 시 재시도 차단'
    $calls.Clear()
    $release.draft = $true
    $badDownload = $true
    Assert-Rejected { Publish-MoaZip $plan $packages } '다운로드 SHA-256'
    Assert-Test (@($calls -match '다운로드').Count -eq 10 -and !($calls -match 'graphql|contents/')) '다운로드 실패 시 README 유지'
    Write-Host '배포 조건·태그 보호·초안·최신 릴리스·다운로드·README 갱신 모의 검사 통과'
} finally {
    foreach ($name in $names) {
        if ($null -eq $saved[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    }
    Pop-Location
    $resolved = (Resolve-Path -LiteralPath $temp.FullName).ProviderPath
    if (![IO.Path]::IsPathFullyQualified($resolved) -or $resolved -cne (Join-Path $tempRoot $testId) -or
        (Get-Item -LiteralPath $resolved).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw '검사 임시 폴더 경로가 변경되어 정리하지 않았습니다.'
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
