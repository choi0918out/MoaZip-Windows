#Requires -Version 7.0

function ConvertTo-ReleaseReadme([byte[]]$Bytes, [version]$Version) {
    if ($Version.Build -lt 0 -or $Version.Revision -ge 0) { throw 'README 대상 버전은 X.Y.Z여야 합니다.' }
    # BOM도 문자열의 첫 글자로 유지하고, 잘못된 UTF-8은 대체 문자로 저장하지 않는다.
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $text = $utf8.GetString($Bytes)
    $title = '(?m)^\uFEFF?# 모아집 '
    $link = '(?m)^### \[[^\]\r\n]*모아집 다운로드'
    $prefix = 'https://github.com/choi0918out/MoaZip-Windows/releases/download/v'
    # 기존 ZIP 한 줄 또는 설치형과 포터블 두 줄만 허용한다.
    function Get-DownloadLinks($Number, $Newline, $Legacy) {
        $base = "$prefix$Number/MoaZip-$Number"
        if ($Legacy) { return "### [⬇ 모아집 다운로드 (Windows x64 · ZIP)]($base-win-x64.zip)" }
        return "### [⬇ 모아집 다운로드 (Windows x64 · 설치형 EXE)]($base-setup-x64.exe)$Newline$Newline" +
               "### [⬇ 모아집 다운로드 (Windows x64 · 포터블 ZIP)]($base-win-x64.zip)"
    }
    $header = [regex]::Match($text, '\A' + $title + '(?<version>[0-9]+\.[0-9]+\.[0-9]+)(?<nl>\r?\n)\k<nl>')
    $count = [regex]::Matches($text, $link).Count
    if (!$header.Success -or [regex]::Matches($text, $title).Count -ne 1 -or $count -notin 1,2) {
        throw 'README 상단 제목과 다운로드 링크 수를 확인하세요.'
    }
    $part = $header.Groups['version']
    $nl = $header.Groups['nl'].Value
    $old = Get-DownloadLinks $part.Value $nl ($count -eq 1)
    if ($text.Substring($header.Length) -cnotmatch ('\A' + [regex]::Escape($old) + '(?=\r?\n|\z)')) {
        throw 'README 상단 제목 또는 공식 다운로드 주소가 잘못되었습니다.'
    }
    $text = $text.Remove($header.Length, $old.Length).Insert($header.Length, (Get-DownloadLinks $Version $nl $false))
    return ,$utf8.GetBytes($text.Remove($part.Index, $part.Length).Insert($part.Index, $Version.ToString()))
}
