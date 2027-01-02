#Requires -Version 7.0

function ConvertTo-ReleaseReadme([byte[]]$Bytes, [version]$Version) {
    if ($Version.Build -lt 0 -or $Version.Revision -ge 0) { throw 'README 대상 버전은 X.Y.Z여야 합니다.' }
    # BOM도 문자열의 첫 글자로 유지하고, 잘못된 UTF-8은 대체 문자로 저장하지 않는다.
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $text = $utf8.GetString($Bytes)
    $title = '(?m)^\uFEFF?#[ \t]+모아집[ \t]+'
    $link = '(?m)^###[ \t]+\[[^\]\r\n]*모아집 다운로드[^\]\r\n]*\]\('
    if ([regex]::Matches($text, $title).Count -ne 1 -or [regex]::Matches($text, $link).Count -ne 1) {
        throw 'README 제목과 상단 모아집 다운로드 링크가 각각 하나씩 필요합니다.'
    }
    $number = '[0-9]+\.[0-9]+\.[0-9]+'
    $prefix = 'https://github.com/choi0918out/MoaZip-Windows/releases/download/v'
    $pattern = '\A' + $title + "(?<title>$number)[ \t]*\r?\n(?:[ \t]*\r?\n)*" +
        $link + [regex]::Escape($prefix) + "(?<tag>$number)/MoaZip-(?<file>\k<tag>)-win-x64\.zip\)[ \t]*\r?$"
    $header = [regex]::Match($text, $pattern)
    if (!$header.Success) { throw 'README 상단 제목 또는 공식 ZIP 다운로드 주소가 잘못되었습니다.' }
    # 뒤쪽부터 세 숫자만 교체해 링크 문구와 본문, 줄바꿈을 그대로 둔다.
    foreach ($name in 'file', 'tag', 'title') {
        $part = $header.Groups[$name]
        $text = $text.Remove($part.Index, $part.Length).Insert($part.Index, $Version.ToString())
    }
    return ,$utf8.GetBytes($text)
}
