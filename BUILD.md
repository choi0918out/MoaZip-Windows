# 빌드 및 확인

Windows x64, .NET Framework 4.8, PowerShell 7, Rust MSVC 도구 모음, Visual Studio C++ 빌드 도구와 Windows SDK가 필요합니다. 첫 컴파일에는 Cargo 패키지를 받기 위한 인터넷 연결이 필요합니다. Rust 1.101.0으로 확인했습니다. Cargo.lock에 의존성 버전을 고정했습니다.

이 PC에서는 상위 작업 폴더의 build\rustenv에 Rust를 설치했습니다. 이 폴더를 사용하려면 hybrid 폴더에서 다음을 실행합니다. 다른 PC에서 rustup과 cargo가 PATH에 있으면 이 환경 설정은 생략하세요.

~~~powershell
$local = (Resolve-Path ..\build\rustenv).Path
$env:CARGO_HOME = "$local\cargo"
$env:RUSTUP_HOME = "$local\rustup"
$env:CARGO_TARGET_DIR = "$PWD\build\target210"
$env:Path = "$env:CARGO_HOME\bin;$env:Path"
~~~

빌드와 테스트를 함께 실행합니다.

~~~powershell
.\build.ps1 -Test
~~~

## 보관본과 실행 폴더

빌드 스크립트는 vendor 파일의 해시를 확인하고 WPF 아이콘과 실행 파일을 만듭니다. 테스트를 생략하려면 `-Test`를 빼세요. 두 경우 모두 빌드와 ZIP 패키징이 성공하면 마지막에 실행 폴더를 갱신합니다.

- 평소 실행하거나 바로 가기로 지정할 경로는 `dist\Current\MoaZip.exe`입니다. 버전이 바뀌어도 경로는 같습니다.
- 2.15.3 보관본은 `dist\2.15.3\MoaZip`과 `dist\MoaZip-2.15.3-win-x64.zip`입니다. 같은 버전을 다시 빌드하면 이 두 결과물이 갱신됩니다.
- `deploy-current.ps1`은 별도 임시 폴더에 전체 파일을 복사하고 ZIP과 파일별 SHA-256을 대조합니다. 검증 후 기존 Current를 옮기고 새 폴더를 배치합니다. 교체 실패 시 기존 폴더를 복원합니다. Windows 파일 연결과 설정은 변경하지 않습니다.

배치만 실패했다면 모아집과 파일을 사용하는 프로그램을 닫으세요. 탐색기가 DLL을 사용 중이면 탐색기를 다시 시작한 뒤 시도하세요. 양쪽 폴더에 개인 파일이나 정션을 두지 마세요. 추가 항목을 따로 보관하고 보관본과 ZIP이 일치하는지 확인한 후, PowerShell 7에서 해당 버전으로 배치만 재시도할 수 있습니다.

~~~powershell
.\deploy-current.ps1 -Version 2.15.3
~~~

`-Test`는 `build` 아래 임시 사본으로 배치와 실패 시 보존을 검사합니다. 2.11 보관 폴더와 ZIP이 모두 있으면 28개에서 46개로 교체하는 검사도 자동으로 수행합니다. `.\tests\DeployCurrent.ps1 -Version 2.15.3 -PreviousVersion 2.11`로 이 검사만 다시 실행할 수 있습니다. 이후 배포 파일 구성이 달라지면 `deploy-current.ps1`의 허용 목록을 갱신하고 이전 버전의 Current도 인식하도록 호환성을 확인하세요.

## GitHub 자동 배포

저장소의 **Actions → 모아집 Windows 빌드 및 배포 → Run workflow**에서 선택한 커밋의 빌드와 패키지를 검증할 수 있습니다. 수동 실행, 워크플로를 처음 추가하는 푸시, 같은 버전의 `main` 푸시는 태그와 릴리스를 만들지 않습니다. 검증 결과와 SHA-256은 실행 요약에, 검증용 ZIP은 실행의 아티팩트에 7일간 남습니다. 아티팩트를 내려받으면 그 안에 배포 ZIP이 들어 있습니다.

정식 배포 절차

1. `build.ps1`의 `$version = 'X.Y.Z'`를 올리고 `src/App.cs`의 `AssemblyVersion("X.Y.Z.0")`, `engine/Cargo.toml`과 `engine/Cargo.lock`의 `moazip-core` 버전을 맞춥니다. 각 숫자는 앞자리 0 없이 0~65534 범위로 씁니다.
2. `CHANGELOG.md`에 `## X.Y.Z` 제목을 한 번만 쓰고 한국어로 변경 내용을 적습니다. 다음 두 단계 제목 전까지의 본문이 릴리스 노트가 됩니다. 버전 뒤에 미공개 로컬판 표시가 붙은 제목은 제외합니다. 정식 항목 누락·중복 또는 빈 본문은 검증에 실패합니다.
3. 변경을 함께 `choi0918out/MoaZip-Windows`의 `main`에 푸시합니다. 여러 커밋을 한 번에 보낼 때도 푸시 직전의 `main`과 마지막 커밋을 비교합니다. 버전이 올랐고 빌드·검증에 성공한 경우에만 해당 커밋을 가리키는 `vX.Y.Z` 태그를 만들고 초안을 등록합니다. 공개가 끝날 때까지 추가 푸시를 기다리세요.
4. 실행 로그에서 최신 릴리스와 내려받은 ZIP의 해시 검증까지 통과했는지 확인합니다. 별도 PAT나 저장소 비밀 값은 필요 없습니다. 빌드에서는 읽기 권한만 사용하며 공개 작업에서만 내장 `GITHUB_TOKEN`에 `contents: write`를 부여합니다.

Windows 실행기에서 Rust 1.101.0으로 `./build.ps1 -Test`를 실행하고, 앱의 `UpdateTest.exe --local`로 ZIP 내용과 실행 파일 버전을 검증합니다. 공개 작업은 같은 실행의 아티팩트를 내려받아 빌드 단계의 SHA-256과 대조합니다. 초안에는 `MoaZip-X.Y.Z-win-x64.zip` 한 개만 허용하며 GitHub가 계산한 SHA-256과 크기를 검사합니다. 공개 후에는 최신 릴리스 API와 공개 다운로드도 검사합니다. **로컬과 GitHub 실행기의 ZIP은 같은 소스에서도 바이트가 달라질 수 있습니다.** 공개 파일과 대조할 때는 해당 GitHub 실행에 기록된 배포 ZIP의 해시를 사용하세요. 로컬 ZIP이나 아티팩트 바깥쪽 압축 파일의 해시와 구분하세요.

실패 시 대처

- 일시적인 빌드·네트워크 오류로 태그 생성 전에 실패했다면 해당 커밋이 여전히 `main` 끝인지 확인한 후 원래 푸시 실행에서 **Re-run all jobs**를 선택합니다. 권한 오류는 저장소의 Actions 설정과 태그 보호 규칙을 확인하세요.
- 코드를 고쳐 같은 버전으로 다시 푸시하면 검증만 수행합니다. 수정본을 배포하려면 다음 정식 버전과 변경 기록을 함께 푸시하세요. 수동 실행으로 공개를 강제할 수 없습니다.
- 이전 커밋의 실행, 버전 하향, 같거나 더 높은 기존 정식 버전, 같은 태그나 초안이 있으면 공개를 중단합니다. 태그·초안 생성 후 실패하면 자동 삭제나 덮어쓰기를 하지 않습니다. 태그 대상, 초안 내용과 자산, 실행 요약의 해시를 확인하고 문제를 고친 뒤 새 버전으로 진행하세요.
- 공개 이후 검사가 실패하면 이미 배포됐을 수 있습니다. 최신 릴리스의 태그·자산과 다운로드 해시를 먼저 확인하세요. 공개본에 결함이 있으면 새 버전으로 수정합니다.

로컬에서는 PowerShell 7에서 `./tests/ReleaseWorkflow.ps1`로 배포 조건과 모의 API 검사를 실행합니다. 실제 GitHub 쓰기와 로컬 배포 폴더 변경은 없습니다.

## 앱 내 업데이트

- 기본값은 자동 확인 꺼짐입니다. 배포 빌드에서 일반 실행과 파일 열기 시 첫 화면 표시 뒤 사용자가 저장한 `updates.txt`가 정확히 `1`인 경우에만 24시간마다 자동 확인합니다. 파일 누락·손상·기본값 복원은 꺼짐으로 처리합니다. 수동 확인에는 이 설정과 시간 제한을 적용하지 않습니다. 탐색기 일회성 작업과 테스트 실행에는 자동 요청이 없습니다. 설정과 마지막 시각은 기존 설정 폴더의 `updates.txt`와 `updates.last`에 기록합니다.
- `src\Releases.cs`가 고정 저장소의 HTTPS releases/latest API를 조회합니다. 정식 vX.Y 또는 vX.Y.Z만 숫자로 비교하며 정확한 태그와 이름에 맞는 x64 ZIP, 크기와 GitHub가 제공한 SHA-256 digest가 필요합니다. API 1 MiB·15초, ZIP 64 MiB·120초, 압축 해제 총 128 MiB 제한을 둡니다. 다운로드 리디렉션은 HTTPS release-assets.githubusercontent.com으로 최대 3번만 허용합니다.
- `src\UpdateHelper.cs`는 사용자 동의 후 현재 실행 파일의 사본을 같은 드라이브의 형제 폴더에서 실행합니다. 실제 부모 프로세스의 경로와 프로그램 해시를 확인하고, 파이프로 받은 ZIP을 독립적으로 다시 조회한 릴리스 정보와 대조합니다. 경로나 해시를 명령줄에서 받지 않습니다.
- `src\UpdateFiles.cs`가 정해진 46개 파일과 버전, 재분석 지점, 잠금 및 압축 해제 후 파일별 해시를 검사합니다. `dist\버전\MoaZip`은 교체하지 않습니다. 창이 실제로 닫히고 부모가 종료된 후에만 기존 폴더를 백업하고 새 폴더로 교체합니다. 시작 실패 시 복원하고 시작 응답이 늦으면 백업을 남깁니다. 배포 구성 변경 시 이 허용 목록과 `deploy-current.ps1`을 함께 검토하세요.
- `-Test`에서 `tests\UpdateTest.cs`가 모의 HTTP 전송, 잘못된 태그·주소·해시·ZIP과 실행 파일 버전 거부를 검사합니다. 2.12.0 ZIP이 있으면 잠금·추가 파일 보호, 실제 교체·복원도 검사합니다. 외부 네트워크가 필요한 별도 검사는 일반 Windows 사용자 세션에서 `.\build\UpdateTest.exe --online`을 실행합니다. 미리 받은 공식 응답과 ZIP은 `.\build\UpdateTest.exe --local 응답.json 배포.zip`으로 검사합니다. 두 검사 모두 실제 앱을 교체하지 않습니다.
- `.\build\Interaction.exe --associations`는 임시 설정과 모의 HTTP로 업데이트 화면·저장·취소·초기화·재실행·수동 요청과 연결 설정을 확인하며 `build\updates212-light.png`와 `build\updates212-dark.png`에 화면을 남깁니다.
- 도우미 격리 검사는 `.\tests\UpdateHost.ps1 -Package dist\MoaZip-2.15.3-win-x64.zip`으로 실행합니다. 임시 폴더에서만 테스트용 3.0.0과 3.0.1 실행 파일을 사용합니다.

## 구성과 기능 테스트

- src\SevenZip.cs는 7z.dll과 연결하는 x64 COM 인터페이스입니다. Archive.cs와 Volumes.cs가 파일 처리를, Main.xaml, App.cs, Dialogs.cs가 화면과 작업 흐름을 담당합니다.
- tests\Smoke.cs는 파일 비교, 비밀번호, 외부 7-Zip 호환성, 분할 파일 누락, 취소, 인터넷 출처 표시 및 손상된 파일 처리를 시험합니다. 출처 표시 시험에는 NTFS가 필요합니다. makecab.exe가 있으면 CAB 시험도 수행합니다.
- RAR 시험은 선택 사항입니다. [SharpCompress 공개 테스트 자료](https://github.com/adamhathcock/sharpcompress/tree/master/tests/TestArchives/Archives) 중 Rar.comment.rar와 Rar5.rar를 각각 build\sample.rar, build\sample5.rar로 저장한 경우 실행합니다. 자료는 재배포 ZIP에서 제외했습니다. 기본 시험은 텍스트 항목을 풀어 크기를 확인하며, 다시 압축 시험은 전체 항목을 임시 폴더에 풀어 ZIP으로 변환합니다.
- `src\ArchiveLaunch.cs`는 원본 파일 식별 정보, 일반 파일 여부, 경로 중복, 크기, 다운로드 출처를 검사합니다. 실행 준비는 기존 전체 압축 해제 경로를 사용합니다. Rust 작업 5는 전체 선택과 일반 파일 여부를 확인해 임시 폴더에 풀며, 작업 4는 64 MiB 이하 미리보기 전용입니다. 7-Zip도 전체 목록의 특수 항목과 변경 여부를 확인합니다. 파일마다 출처 스트림과 크기를 대조하고 SHA-256을 기록합니다. `src\Launch.cs`는 확인창과 Windows 기본 실행, 자식 종료 후 정리를 담당합니다.
- `-Test`의 `tests\LaunchTest.cs`는 실행하지 않는 시험용 헤더로 전체 구조, 출처 보존, 암호, 큰 파일, 이름 위장, 원본 교체, 추가·교체·변경·잠금 파일 보존과 정리를 검사합니다. `.\build\Interaction.exe --associations`는 모의 실행으로 확인창과 취소, 창 닫기, 중복 방지, Windows 요청 옵션과 종료 정리를 검사합니다. 시험 화면은 `build\launch2141.png`입니다.
- `src\ArchiveRepack.cs`는 원본을 읽기 잠금하고 고유 임시 폴더에 풀어 파일별 SHA-256을 기록합니다. 저장 폴더에 임시로 만든 결과를 다시 열어 항목별 경로·종류·크기와 스트리밍 SHA-256을 대조하고 기존 파일을 덮어쓰지 않는 이동으로 확정합니다. `src\Repack.cs`가 설정·진행·완료 화면을 담당합니다.
- `src\ArchiveCover.cs`는 새 압축에서 선택한 이미지를 읽기 잠금하고 확장자, 파일 식별자 및 이미지 경계를 확인합니다. Rust 작업 6은 `engine/src/cover.rs`에서 zune-jpeg, png, image-webp로 원본을 디코딩합니다. 이미지 파일과 프레임 출력은 각각 256 MiB 이하, 프레임당 최대 67,108,864픽셀입니다. 디코딩은 새로 붙일 이미지에만 수행합니다. 결합 후 이미지 바이트와 ZIP 경계, 항목별 경로·크기·SHA-256을 비교하고 출처 표시를 보존한 뒤 같은 폴더에서 덮어쓰기 없이 이동합니다.
- 7-Zip 리더는 JPEG 표식과 세그먼트, PNG 청크, WebP RIFF 크기와 청크를 확인해 이미지 직후의 ZIP부터 읽습니다. 이미지 안의 PK 문자열은 건너뜁니다. 단일 ZIP에 한해 실제 시작점과 7-Zip의 Offset·PhySize로 앞뒤 부가 데이터의 경계를 구합니다. 헤더·볼륨·스텁·항목 검사를 거친 동일한 리더로 ZIP 영역의 항목만 풉니다.
- Rust 작업 7은 같은 디코더로 선택한 이미지의 첫 화면을 읽고 EXIF 방향과 투명도를 반영합니다. 긴 변이 최대 512픽셀인 BGRA 미리보기만 파이프로 전달하며 임시 파일은 만들지 않습니다. 이미지 교체·해제나 창 종료 시 요청을 취소합니다. 저장 시에는 미리보기를 사용하지 않고 작업 6으로 원본을 다시 검사합니다.
- `tests\RepackTest.cs`는 새 압축의 JPG·JPEG·PNG·WebP 양쪽 확장자 저장, 확장자 변경 후 추출, 암호, 출처, 취소, 변조와 형식 불일치 거부를 검사합니다. `tests\Render.cs`는 투명도·비율·교체·해제·오류와 두 테마의 일반 창 및 최소 창 배치를 확인하고 화면을 `build\cover2151-*.png`에 기록합니다.
- `tests\RepackSample.cs`와 `tests\RepackTest.cs`는 74,625바이트 JPG 및 후행 데이터가 있는 PNG·WebP의 보존·제외, 이미지 변조, 손상, 취소, 다중 ZIP 거부를 검사합니다. `.\build\Interaction.exe --associations`는 이미지 선택과 ZIP 고정, 부가 데이터 안내를 확인하며 결과 화면을 `build\repack2142-*.png`에 기록합니다.
- `-Test`의 `tests\RepackTest.cs`는 ZIP·7Z 왕복, TAR 변환, 한글·빈 폴더·출처 유지, 단계별 취소·충돌·같은 길이의 변조·누락·암호·분할·중복·링크 거부와 원본 보존을 검사합니다. `tests\Render.cs`는 최소 폭의 두 레이아웃을 밝은 테마와 어두운 테마로 확인합니다. `.\build\Interaction.exe --associations`로 하위 폴더에서 전체 다시 압축, 형식과 수준 변경, 취소, 결과 열기를 확인합니다.
- tests\Render.cs는 첫 화면, 새 압축, 파일 목록을 build 폴더에 PNG로 렌더링하고 검색을 확인합니다. 일반 ZIP을 만든 후 화면에 Rust 엔진 표시가 나오는지 확인합니다.
- 대화상자 테스트는 데스크톱 세션에서 .\build\Interaction.exe로 따로 실행하세요. 도움말과 비밀번호 입력, 선택 풀기 위치 대화상자를 자동으로 열고 닫습니다.

## 2.11 시작 경로 및 측정

- .NET Framework의 MSBuild와 src\Markup.proj가 Main.xaml을 BAML로 변환합니다. 실행 파일마다 어셈블리 이름에 맞춘 리소스를 포함합니다. UI 스레드가 화면을 구성하는 동안 별도 작업이 기본 글꼴과 압축 목록을 준비합니다. 창이 열릴 때 목록이 준비되지 않았거나 비밀번호가 필요하면 같은 작업을 기존 진행 화면으로 넘깁니다.
- 배포본 두 개를 dist\2.10.1\MoaZip과 dist\2.11\MoaZip에 두고 아래 명령을 실행하세요. 각 시나리오에서 양쪽의 첫 실행(0회차)을 제외하고 회차마다 순서를 바꿉니다. 시작 화면과 루트에 고정 시드 난수 데이터 1 KiB씩 담은 파일 100개 및 5,000개의 ZIP을 비교합니다. 각 실행은 새 프로세스이며 ZIP은 `--explorer open`을 사용합니다.

~~~powershell
.\build\Startup.exe 8 | Tee-Object build\startup211.csv
~~~

- window_ms는 Process.Start 직전부터 해당 PID에 속한 표시 창의 제목(압축 파일명 또는 모아집), 입력 대기, WM_NULL 응답을 확인할 때까지입니다. verified_ms는 같은 시작점에서 UI Automation으로 시작 화면의 열기 버튼 또는 목록 행 수, 첫 셀 표시와 첫 행 선택 기능까지 확인한 시간입니다. 이 지표에는 자동화 호출 비용도 들어갑니다. 이어서 첫 행을 실제로 선택해 성공한 경우만 행을 기록합니다. 선택 명령의 반환 대기와 창 닫기는 두 시간에 포함하지 않습니다. 오류 발생 시 종료 코드 1로 중단합니다.

## 2.15.3 이미지 붙이기와 탐색기 연동

- 일반 파일·폴더 단일 선택은 `--explorer cover`로 ZIP 작성 화면에 항목을 넣은 뒤 이미지 선택 창을 한 번 엽니다. 7Z로 전환해도 이미지를 유지하고 분할은 해제합니다. 기존 ZIP·7Z 단일 선택은 `--explorer attach`로 목록을 열고 앱 목록 우클릭과 같은 `src/Attach.cs`의 저장 창을 사용합니다. 기존 메뉴 번호 01~16을 유지하며 새 항목은 17과 18입니다. 그룹형은 ZIP·7Z 전용 하위 메뉴와 그 밖의 압축 형식에 서로 겹치지 않는 필터를 적용합니다.
- `src/ArchiveCover.cs`의 AttachCover는 파일 식별자, 읽기 잠금, JPG·PNG·WebP 경계와 실제 디코딩, ZIP·7Z 시작 서명과 7-Zip의 Offset·PhySize 및 항목 정보를 검사합니다. 기존 이미지가 있으면 해당 부분만 교체합니다. 임시 출력과 원본 이미지·압축 영역을 스트리밍으로 대조하고 출처 표시를 보존한 뒤 새 이름으로 이동합니다. 내부 항목을 풀거나 다시 압축하지 않으므로 원본 내용의 손상 여부를 따로 검사하려면 무결성 검사를 실행하세요.
- `build.ps1 -Test`의 RepackTest는 신규·기존 ZIP/7Z, 두 출력 확장자, 암호, 이미지 교체, 원본 바이트와 출처 보존, 다시 열기, 풀기, 취소, 충돌, 변조와 부가 데이터 거부를 검사합니다. Render는 ZIP/7Z 전환, 분할 해제와 최소 창 배치를 검사합니다. 아래 두 격리 검사 중 ExplorerTest는 파일·폴더별 등록 명령, 세 배치 방식, 이전 선택과 기본 앱 보존을 검사합니다. Interaction은 이미지 선택 창의 반환값을 대체해 한 번 호출되는지 확인하고 취소, 원본 목록 유지, 7Z 저장과 교체 안내를 검증합니다. 저장 화면은 `build\cover2153-attach.png`입니다.

## 기본 앱과 더블클릭

- 표시 버전은 2.15.3, 어셈블리는 2.15.3.0, Rust 패키지는 2.15.3입니다. 배포용 실행 파일만 MOAZIP_RELEASE를 정의합니다. 테스트 빌드는 기본적으로 파일 연결과 탐색기 메뉴 모두 build 아래의 [독립적인 임시 레지스트리 하이브](https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regloadappkeyw)만 허용합니다. Windows 설정 실행과 기본 앱 조회는 테스트용 함수로 대체합니다.
- src\Associations.cs에서 선택한 확장자의 ProgID와 OpenWithProgids, Capabilities를 등록합니다. 기본 앱은 설정용 파일 속성에서 사용자가 변경합니다. 보조 버튼을 누르면 [Windows 설정](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-default-apps-settings)을 엽니다. Windows 10은 기본 앱 페이지, Windows 11은 registeredAppUser를 사용합니다. 창 복귀와 새로 고침 시 AssocQueryString으로 실제 연결과 실행 경로를 다시 확인합니다.
- Windows 10에서 보조 버튼을 누르면 src\DefaultNavigation.cs가 백그라운드 스레드에서 UI Automation으로 파일 형식별 목록을 탐색합니다. 설정 창의 포커스와 프로세스, 정확한 확장자와 해당 행의 버튼을 확인합니다. 최대 9초 동안만 새 동작을 요청하며 앱 선택과 확정은 사용자가 합니다. 자동 이동은 Windows가 제공하는 접근성 정보에 따라 제한될 수 있습니다.
- tests\Icon.cs가 Formats.Extensions의 18개 형식에 맞춰 테스트 및 배포 폴더에 Associations\MoaZip-Default.*를 만듭니다. 배포 검사에서는 2.11.1부터 이 경로의 파일만 크기가 0이어야 합니다. 기존 배포본의 파일 목록과 새 배포본의 파일 목록을 따로 검사합니다.
- 기본 앱 변경 버튼은 현재 실행 파일 기준으로 설정용 파일의 위치와 크기, 경로 내 재분석 지점을 검사하고 [SHObjectProperties](https://learn.microsoft.com/ko-kr/windows/win32/api/shlobj_core/nf-shlobj_core-shobjectproperties)를 SHOP_FILEPATH로 호출합니다. 파일을 선택하거나 실행하지 않습니다. 테스트 빌드에서는 속성 호출을 대체하고 설정 창 자동화 코드를 제외합니다. ExplorerTest의 --associations는 18종 설정 경로, 누락과 오염, 단일 후보 등록, 잘못된 확장자, 다른 행의 버튼, 포커스 이탈, 시간 제한과 경로 변경 거절을 검사합니다.
- 빌드 후 프로젝트 폴더에서 아래 두 명령을 실행하세요. ExplorerTest는 형식별 등록과 보존, 이전 경로 변경·취소, 해제 보호, 우클릭을 검사합니다. Interaction은 ZIP 우선 선택, RAR 파일 속성 및 Windows 설정 버튼 분리, 기본 앱 다시 확인, ZIP·7Z의 직접 전달과 --explorer open 및 compose, 일반 파일 압축 동작을 검사합니다. 화면은 build\defaults2111-light.png와 build\defaults2111-dark.png에 저장됩니다.

~~~powershell
.\build\ExplorerTest.exe
.\build\Interaction.exe
~~~

- 파일 연결 관련 검사만 실행하려면 두 명령 각각에 --associations를 붙입니다. 전체 Interaction 검사의 비밀번호 저장에는 Windows 사용자 프로필과 DPAPI가 필요합니다.
- 일반 PC에서 이전 메뉴 검사 환경을 재현하려면 ExplorerTest.exe --temporary-key를 사용합니다. 이 옵션만 독립 하이브 대신 HKCU\Software\MoaZipTest- 뒤에 새 GUID를 붙인 임시 키를 만들고 종료 시 삭제합니다. 테스트 빌드는 실제 계정의 연결이나 메뉴 등록 위치를 사용할 수 없습니다.

## 2.9.1 다중 선택 메뉴 표시 시점

- 여러 항목용 명령 세 개에만 CommandStateSync를 등록합니다. 탐색기에서 CMF_ASYNCVERBSTATE로 메뉴를 요청할 때도 GetState에서 선택 개수와 형식을 확인한 뒤 항목을 표시합니다.
- tests\ExplorerTest.cs는 단일 선택 명령과 다중 선택 명령의 등록 값을 구분하고, 선택 없음과 단일 파일·폴더, 여러 일반 파일과 압축 파일의 표시 조건을 확인합니다.

## 2.9 다중 선택 압축과 폴더별 해제

- src\Explorer.cs는 여러 항목용 명령을 AllFilesystemObjects\shell에 [Player 선택 모델](https://learn.microsoft.com/en-us/windows/win32/shell/how-to-employ-the-verb-selection-model)로 등록합니다. src\ExplorerCommand.cpp의 GetState가 선택 개수와 종류를 확인합니다. 지원 확장자가 바뀌면 archiveName과 Archive.Filter를 함께 확인하세요.
- 모아집 프로세스 한 개에 선택 경로를 UTF-16으로 전달합니다. 이름 없는 메모리 매핑과 상속할 핸들 목록을 사용합니다. 경로 목록은 최대 32 MiB이며 디스크에 저장하지 않습니다.
- src\Batch.cs에서 파일별 작업을 순서대로 수행합니다. tests\ExplorerTest.cs에서 명령 표시 조건과 등록·해제를 확인합니다. tests\Render.cs에서 개별 압축과 풀기, 중복 이름 처리, 폴더와 파일을 섞은 입력을 확인합니다.

## 2.8 탐색기 우클릭 메뉴에 압축 파일명 표시

- Visual Studio Installer의 vswhere로 x64 C++ 빌드 도구를 찾고 src\ExplorerCommand.cpp를 MoaZipMenu.dll로 빌드합니다. 실행 파일과 같은 폴더에 배포합니다.
- ZIP·7Z 바로 압축의 파일명 표시를 켜고 적용하면 선택한 명령에 대해서만 현재 사용자의 Software\Classes\CLSID 아래에 Apartment 방식의 [IExplorerCommand](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-iexplorercommand)를 등록합니다. 끄면 해당 등록을 제거합니다. 다른 동작은 기존 정적 메뉴를 사용합니다.
- GetTitle은 선택 항목의 파일명과 폴더 속성으로 기본 출력 이름을 만들고, Invoke는 DLL과 같은 폴더의 MoaZip.exe를 실행합니다. 압축 위치 설정과 이름 충돌은 앱에서 처리합니다.
- 빌드 후 .\build\ExplorerTest.exe에서 테스트 전용 매니페스트로 DLL을 불러와 실제 셸 항목의 표시 이름을 검사합니다. 등록과 해제는 임시 키에서 검사합니다. tests\QuickTest.cs는 1.txt의 ZIP·7Z 보관 이름과 중복 처리를 확인합니다.

## ZIP·7Z 편집

- 2.15.2부터 이미지가 붙은 ZIP도 편집합니다. 이미지 경계와 7-Zip의 실제 영역이 일치해야 하며 빈 ZIP도 허용합니다. 원본을 읽기 잠금한 상태에서 임시 파일에 이미지 부분만 복사해 Rust 작업 6으로 검사합니다. 7-Zip 입력과 출력은 이미지 뒤를 위치 0으로 사용합니다.
- 원본과 추가 파일을 SHA-256으로 읽어 둡니다. 결과물에서 이미지 바이트, ZIP 경계, 목록과 파일별 SHA-256을 대조하고 원본 식별자를 다시 확인한 뒤 교체합니다. `tests\EditTest.cs`에서 양쪽 확장자, 연속 편집, 전체 삭제와 재추가, 다중 ZIP과 변조 거부를 확인합니다. `tests\RepackTest.cs`는 큰 이미지 내부의 ZIP 신호를 무시하는지 확인하며 `tests\Interaction.cs`는 추가 버튼, 폴더 끌어 놓기와 삭제를 검사합니다.

- src\Editing.cs에서 추가·삭제 명령과 확인 창, 외부에서 놓은 파일의 목적지를 처리합니다. src\ArchiveEdit.cs에서 경로와 항목을 검사하고 IOutArchive.UpdateItems에 유지할 항목의 기존 인덱스를 전달합니다. 7Z의 솔리드 블록은 일부 항목 변경 시 다시 압축할 수 있습니다.
- 같은 디렉터리에 새 파일을 만들고 다시 열어 보존 대상의 이름·크기·CRC와 전체 무결성을 확인합니다. 원본 크기와 수정 시각을 다시 비교한 뒤 File.Replace로 교체합니다.
- -Test에 포함된 tests\EditTest.cs에서 압축 데이터 유지, 이름 충돌, 폴더 삭제, 빈 파일, 취소, 입력 변경, 암호화 제한을 확인합니다. 빌드 후 .\build\Interaction.exe를 별도로 실행하면 임시 파일로 확인 창 취소, 중복 추가, 다중 삭제와 화면 갱신을 확인합니다.

## 2.6 드래그한 대상 폴더에 직접 풀기

- src\DragOut.cs는 드래그 중 이름만 전달합니다. 마우스를 놓았을 때 복사 가능한 위치이면 OLE 복사를 종료하고 모아집의 압축 해제 작업을 시작합니다.
- src\DropLocation.cs는 마우스를 놓은 지점에서 폴더 보기를 식별합니다. 별도 STA에서 탐색기의 실제 보기 창과 활성 탭을 대조하고 바탕 화면 및 하위 폴더 아이콘을 확인합니다. 위치가 불분명하거나 3초 안에 응답하지 않으면 폴더를 직접 선택합니다.
- src\Archive.cs와 src\OutputPlan.cs는 대상 디렉터리에 작업 폴더를 만들고 검증된 항목만 같은 볼륨에서 이동합니다. tests\ShellDrop.cs에서 ZIP과 암호화된 7Z의 기록 위치, 내용, 중복 처리 및 작업 중 취소를 확인합니다.
- 탐색기에 폴더 두 개를 각각 탭으로 열고 활성 탭의 빈 곳과 그 안의 하위 폴더 아이콘에 파일을 따로 놓아 경로를 확인할 수 있습니다. 이후 다른 탭으로 바꿔서 같은 시험을 반복합니다.

## 2.5 탐색기형 화면과 다중 선택

- src\ArchiveBar.cs는 탐색기형 전용 메뉴, 도구 모음, 열 설정과 검색을 담당합니다. src\DragOut.cs는 빈 곳에서 시작하는 사각형 선택, 세로 방향 범위 선택, 선택한 항목 끌기를 구분합니다.
- tests\Render.cs에서 격리된 설정으로 도구 모음, 열 숨김, 검색, 범위 축소, Ctrl 추가 선택과 선택한 파일 꺼내기를 확인합니다.
- tests\Interaction.cs는 기본 앱 설정 화면을 확인합니다. tests\ExplorerTest.cs는 임시 키 아래에만 등록하여 Windows 설정 주소와 파일 연결 경로를 검사합니다. 실제 기본 앱이나 기본 설정 앱 화면은 변경하지 않습니다.

## 2.4 파일 목록 설정과 끌어 놓기

- src\FileView.cs는 기존 ArchiveFolder 자료에서 펼쳐진 폴더만 목록에 추가합니다. Windows 아이콘은 SHGetFileInfo에 임의의 이름과 확장자, 파일 특성을 전달해 읽습니다. 네이티브 아이콘은 이미지로 복사한 뒤 해제하고 최대 512개 종류를 재사용합니다.
- src\Theme.cs에서 예전 appearance.txt의 세 항목을 그대로 읽습니다. 2.4에서 저장하면 화면 구성 번호와 Windows 아이콘 사용 여부가 추가됩니다.
- tests\Render.cs는 파일 종류별 아이콘, 보기 변경, 폴더 펼치기와 접기, 빈 폴더, 검색 결과, 다중 선택과 작은 창을 확인합니다. tests\Interaction.cs는 설정 저장·취소·페이지 초기화를 검사합니다.

## 2.3 미리보기와 내부 압축 파일

- src\Preview.cs에서 미리보기 형식과 크기를 확인합니다. src\Archive.cs의 PreviewBytes는 항목 한 개만 메모리로 읽습니다. Rust 작업 4는 선택 한 개와 빈 출력 경로만 허용합니다. 응답 8은 길이와 파일 조각이며 성공 응답 3이 오기 전에는 표시하지 않습니다. 앱과 엔진을 함께 교체하세요.
- 내부 압축 파일은 7-Zip으로 메모리에서 엽니다. 저장 위치를 제안할 때는 내부 이름을 사용하고 인터넷 출처 표시와 원본 보호에는 실제 바깥 파일 경로를 사용합니다.
- QuickTest는 ZIP, 7Z, TAR, AES, TAR.ZST, TAR.LZ4, 빈 항목, 한글과 내부 선택 풀기를 확인합니다. Render는 더블클릭 이벤트, 이미지 배율, 텍스트 영역, 검색 복귀를 검사합니다. Interaction은 내부 7Z 비밀번호 입력, 문서 보기, 저장 대화상자 취소를 확인합니다.

## 2.2 폴더 탐색

- src\Navigation.cs에서 압축 파일 목록을 읽은 뒤 작업 스레드에서 폴더별로 항목을 분류합니다. 원래 항목 순서와 번호는 유지합니다. 경로에만 등장하는 폴더는 표시용으로 생성하며 해제할 때는 실제 하위 항목 번호만 사용합니다.
- tests\Render.cs에서 상위 경로와 최상위 이동, 빈 폴더, 경로에만 존재하는 폴더만 골라 압축 풀기, 검색 결과에서 위치 찾기, 전체 목록과 폴더 보기 전환, 인코딩 변경과 선택 유지를 검사합니다. 결과 화면은 build 아래 root22.png, folders22.png, folders22-dark.png, deep22.png, search22.png에 저장됩니다.

## 2.1 압축 기본값과 중복 파일 처리

- src\OperationDefaults.cs와 src\Preferences.xaml에서 기본 압축 형식, 압축 수준, 저장 폴더, 풀기 방식, 중복 처리, 완료 후 폴더 열기를 관리합니다. 설정이 없거나 읽을 수 없으면 자동 이름 변경으로 시작합니다.
- src\OutputPlan.cs가 검사를 마친 임시 폴더의 결과를 옮깁니다. 파일별 처리에서는 기존 폴더를 재귀적으로 확인하며 링크와 입력 압축 파일 교체를 방지합니다. 덮어쓰기는 같은 볼륨에서 MoveFileEx를 사용합니다. 여러 파일을 옮기는 도중에 중단하면 이미 옮긴 항목은 복원하지 않습니다.
- tests\QuickTest.cs에서 폴더 병합, 파일 충돌, 원본 및 분할 조각 보존, 취소와 읽기 전용 파일을 검사합니다. tests\Interaction.cs에서는 임시 설정 폴더와 테스트용 압축 파일만 사용해 설정 저장, 취소, 초기화 및 중복 대화상자를 확인합니다.

## 2.0 화면 꾸미기

- src\Theme.cs에서 Windows 앱 테마를 읽어 WPF 동적 리소스를 구성합니다. 색상 설정은 기존 로컬 설정 저장 방식을 사용합니다. 지원되는 Windows에서는 [창 제목 표시줄](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/ui/apply-windows-themes)에도 테마를 적용합니다.
- src\Preferences.xaml과 src\Preferences.cs가 화면 미리보기, 저장, 취소와 복원을 처리합니다. Windows 색상 선택기는 .NET Framework의 System.Windows.Forms와 System.Drawing을 사용합니다.
- Render.exe에서 기본 강조색 8종과 흰색, 검정 등 사용자 지정 색의 명암 대비, 잘못된 설정 파일, 재시작 시 적용, 목록 높이를 확인합니다. Interaction.exe는 임시 폴더를 사용해 설정 미리보기, 취소, 저장, 복원, 하위 대화상자 및 드롭다운을 확인합니다.

## 1.9 일괄 풀기와 파일 연결

- src\Batch.cs가 파일 단위로 기존 작업 처리기를 호출하고 완료, 실패, 건너뜀 및 취소를 기록합니다. 작업 방식과 저장 위치가 유지되면 완료된 행을 다시 처리하지 않습니다. 파일 내부 병렬 처리는 기존 설정을 따릅니다.
- src\Formats.cs와 tests\Icon.cs에서 18종의 아이콘을 생성합니다. 각 ICO에는 16, 24, 32, 48, 64, 128, 256픽셀 이미지가 포함됩니다. 배포 폴더에 icons를 함께 두세요.
- src\Associations.cs는 HKCU\Software 아래 RegisteredApplications, MoaZip\Capabilities, Classes의 전용 ProgID와 OpenWithProgids에 선택한 형식만 등록합니다. [Windows 설정](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-default-apps-settings)에서 사용자가 직접 선택합니다. UserChoice를 수정하지 않습니다.
- Render.exe가 일괄 처리 네 방식과 손상 후 재시도, 취소, 화면 전환을 검사합니다. 별도 실행하는 ExplorerTest.exe는 임시 키에서 연결 등록, 이동, 해제 및 다른 앱 설정 보존을 검증합니다. Interaction.exe는 저장된 비밀번호 적용, 개별 건너뛰기 및 전체 취소를 확인합니다.

## 1.8 탐색기 연동과 빠른 작업

- src\Explorer.cs가 현재 계정의 HKCU\Software\Classes 아래 *\shell 및 Directory\shell에 선택한 모아집 동사만 등록합니다. [Windows 정적 메뉴](https://learn.microsoft.com/en-us/windows/win32/shell/context-menu-handlers)와 [단일 선택 모델](https://learn.microsoft.com/en-us/windows/win32/shell/how-to-employ-the-verb-selection-model)을 사용합니다. 기본 앱 연결은 유지됩니다. 2.8부터 ZIP·7Z의 파일명 표시를 켜면 해당 항목만 동적으로 표시됩니다. 프로그램 경로와 파일 경로는 각각 따옴표로 묶고, 인수는 --explorer, 허용된 작업 ID, 경로 순서입니다. 비밀번호는 인수로 전달하지 않습니다.
- src\ExplorerDialog.cs에서 메뉴를 설정합니다. 1.8의 Publish는 검사가 끝난 임시 폴더에서 실제로 생성된 최상위 항목 수를 확인합니다. 2.1부터 src\OutputPlan.cs에서 사용자가 선택한 방식으로 중복 항목을 처리합니다.
- -Test로 tests\QuickTest.cs의 자동 분류, 이름 충돌, 취소, 암시적 폴더 검사를 실행합니다. 빌드 후 .\build\ExplorerTest.exe를 따로 실행하면 격리된 시험용 하이브에서 [SHCreateDefaultContextMenu](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shcreatedefaultcontextmenu)로 메뉴와 하위 항목을 확인한 뒤 시험용 키를 삭제합니다. 실제 탐색기 메뉴를 등록하지 않습니다. Interaction.exe에서는 설정 창을 열고 적용 없이 취소하며 암호화한 파일의 알아서 풀기도 확인합니다.

## ZIP 파일명 인코딩

- engine/src/names.rs는 명시된 유니코드 및 ASCII를 건너뛰고 나머지 이름의 바이트를 모아 자동 감지합니다. 표본이 64 KiB를 채운 뒤에는 다음 파일명을 읽지 않습니다. 유효한 UTF-8을 먼저 확인한 뒤 chardetng와 encoding_rs로 판별합니다. 짧은 한자 이름 일부에 Shift-JIS 보정 규칙을 적용합니다.
- 목록 요청에는 희망 코드페이지(0은 자동)를 보내며, 응답 태그 5로 감지값, 적용값과 미리보기를 받습니다. 추출 요청은 적용값을 전달해 경로 일치 여부를 다시 확인합니다. 지원하지 않는 압축 방식 및 암호화된 ZIP은 7-Zip의 cp 옵션으로 같은 코드페이지를 지정합니다.
- tests/EncodingTest.cs는 8가지 인코딩의 목록과 해제 결과, 원본 유지, 부분 해제, 일본어 AES ZIP, 문자 끝 0x5c, 상위 경로 거부를 검사합니다. tests/Render.cs는 화면에서 언어 전환, 자동 감지 복귀, 선택 유지를 검사합니다.

## 보관함 테스트

Windows 계정 프로필을 사용할 수 있는 로컬 데스크톱에서 빌드 후 다음 두 프로그램을 별도로 실행합니다.

~~~powershell
.\build\VaultTest.exe
.\build\Interaction.exe
~~~

두 테스트는 build 아래에 임시 보관함과 테스트 자료를 만들며 개인 보관함에 접근하지 않습니다. VaultTest는 DPAPI, 별도 프로세스 읽기, 설정 변경, 동시 쓰기 충돌, 마스터 설정과 변경 및 손상된 파일 처리를 확인합니다. Interaction은 입력창, 실패한 암호 재입력, 저장, 자동 적용, 보관함 목록 및 잠금을 시험합니다. 클립보드 복사는 테스트에서 실행하지 않습니다.

- src\Vault.cs는 보관함을 DPAPI CurrentUser로 보호합니다. 선택형 마스터 비밀번호는 Windows CNG의 PBKDF2-HMAC-SHA256으로 처리합니다. 임의의 16바이트 솔트, 600,000회, 출력 32바이트를 DPAPI 추가 엔트로피로 사용합니다. 파일에는 형식, 개정 식별자, 솔트와 DPAPI 암호문만 기록합니다. 암호화된 임시 파일을 같은 폴더에서 교체하며 개정이 충돌하면 작업을 거절합니다.
- src\VaultDialogs.cs와 App.cs가 입력창과 보관함을 연결합니다. 단일 기본값 또는 기존 파일 연결만 자동 적용합니다. 엔진이 실제로 비밀번호를 요청한 뒤 작업이 성공한 경우에만 입력창에서 선택한 저장을 수행합니다.

## 엔진 연결

- src\RustZip.cs는 새 프로세스의 표준 입력과 출력에 길이가 포함된 이진 메시지를 씁니다. 버전 식별자 0x36414F4D와 작업 번호(1 생성, 2 목록, 3 검사 또는 해제)를 전송합니다. 취소할 때는 해당 작업 프로세스만 중지합니다.
- engine\src\main.rs는 ZIP 목록 조회와 검사, 압축 및 해제를 구현합니다. 일반 ZIP 압축은 파일당 최대 16 MiB, 한 묶음당 최대 1,024개를 병렬 처리합니다. 메모리 예산과 스레드 수로 묶음 크기를 제한합니다. 나머지는 스트리밍으로 처리합니다. 최종 파일 이름 변경은 C# 측에서 수행합니다.
- Rust 엔진은 목록을 읽는 중 지원하지 않는 압축 방식이나 암호화를 발견한 경우에만 상태 4를 반환합니다. 이 경우 C#은 읽은 목록을 버리고 7-Zip으로 다시 엽니다. 무결성 오류와 경로 거부는 재시도하지 않습니다.
- Cargo 패키지 고지는 빌드 시 Windows x64 의존성 정보를 바탕으로 생성합니다. 실행용 ZIP에는 Rust 컴파일러나 개발용 테스트 도구가 필요하지 않습니다.

## 엔진 출처

[7-Zip 공식 26.06 릴리스](https://github.com/ip7z/7zip/releases/tag/26.06)의 7z2606-x64.exe에서 7z.dll, 7z.exe, License.txt를 추출했습니다. 설치 프로그램의 SHA-256은 9b697f65ecc2d9b0152f5ee96d72dde522a7827690349d9307935dacf40f42ec입니다. 7z.exe는 테스트 전용입니다. 엔진 소스 7z2606-src.tar.xz와 그 안의 DOC/copying.txt도 포함합니다. 적용 조건은 vendor\License.txt, vendor\copying.txt에 있습니다.

## 1.7 진행 창과 처음 화면

- 작업 중에는 552 단위의 진행 창에서 기본 정보와 선택형 상세 정보를 표시합니다. 처리 엔진, 성능 모드, 저장장치 경로를 별도로 전달합니다. 같은 위치는 한 번만 표시합니다. 기본값은 접힘이며 설정 파일에는 0 또는 1만 저장합니다.
- Rust의 응답 태그 7은 원본 처리량과 기록한 압축 크기를 u64 두 개로 전달합니다. 병렬 ZIP은 묶음 기록이 끝났을 때 입력량과 출력량을 맞추고 헤더를 다시 쓰는 위치도 반영합니다. 7-Zip은 입력 스트림의 누적 바이트와 출력 스트림 위치로 추정하고 완료 시 실제 길이를 사용합니다.
- tests\Render.cs는 처음 화면으로 돌아가기, 좁은 창에서의 상단 메뉴, 긴 경로와 확장자 보존, 상세 정보 접기·펼치기와 설정 유지 여부를 확인합니다. tests\Interaction.cs는 테스트 작업에서 상세 정보를 펼치고 취소 버튼을 누릅니다. tests\Smoke.cs와 tests\Streams.cs는 완료 압축률을 실제 결과 크기와 대조합니다.

## 1.6 Zstandard와 LZ4

- engine\src\streams.rs에서 zstd와 lz4의 Rust 바인딩을 통해 각각 libzstd와 liblz4를 사용합니다. 배포용 코어에 정적으로 연결하며 별도 명령줄 프로그램은 필요 없습니다. tar 크레이트는 TAR 작성과 헤더 해석에 사용합니다. 파일 쓰기는 ZIP과 같은 경로 검사와 임시 폴더를 사용합니다.
- 요청 경로 뒤에 압축 형식(u32)을 보냅니다. 0은 ZIP, 1은 Zstandard, 2는 LZ4이며 4를 더하면 TAR 묶음입니다. 스트림 모드에서 목록 응답 1은 파일명, 폴더 여부, 원본 크기, Unix 수정 시각을 전달합니다. 진행 태그 6은 압축 파일에서 읽은 누적 바이트와 처리한 항목 수입니다. 이전 버전의 코어와 교체해서 쓸 수 없습니다.
- Zstandard의 빠르게·표준·최대는 레벨 1, 3, 12이고 LZ4는 0, 3, 9입니다. 각 코덱은 한 스트림을 한 작업 스레드로 처리합니다. LZ4의 기본값은 빠르게, Zstandard의 기본값은 표준입니다.
- tests\Streams.cs는 두 형식의 압축 수준 3개, 빈 파일, 한글 긴 경로, 빈 폴더, 선택 해제, 작업 취소, 손상·잘림, 비밀번호 및 분할 거부, 외부 TAR 입력을 확인합니다. 7-Zip으로 Zstandard와 TAR를 검사합니다. build\lzcli\lz4.exe가 있으면 LZ4의 독립 명령줄 도구로 양방향 호환성도 확인합니다. 테스트용 LZ4 CLI는 lz4-sys에 포함된 LZ4 1.10.0의 lib와 programs 소스를 MSVC로 빌드했으며 배포본에는 포함하지 않았습니다.
- 테스트를 포함해 빌드한 뒤 .\build\Streams.exe --bench로 측정합니다. 아래는 이 PC에서 14,409,772바이트의 합성 로그 한 파일을 넣고 준비 1회 후 3회 중앙값을 구한 결과입니다. 프로세스 시작, 목록 읽기와 실제 출력이 포함되고 마지막 회차에 풀린 파일을 원본과 대조합니다.

| 형식과 수준 | 출력 바이트 | 압축 ms | 열기와 풀기 ms |
| --- | ---: | ---: | ---: |
| ZIP 표준 | 2,281,110 | 134.0 | 70.0 |
| Zstandard 표준 | 2,341,302 | 79.0 | 80.6 |
| LZ4 빠르게 | 3,881,366 | 44.6 | 61.8 |
| Zstandard 최대 | 2,015,934 | 711.1 | 89.1 |
| LZ4 최대 | 2,921,018 | 334.8 | 61.7 |

텍스트 로그 하나에 대한 결과이며 사진, 동영상, 다수의 작은 파일에서는 차이가 달라질 수 있습니다.

## 1.5 저장장치 감지와 진행 표시

- src\Storage.cs는 작업마다 입력과 출력의 볼륨 경로를 확인합니다. 원격 드라이브와 UNC 경로는 네트워크로 분류하고 로컬 볼륨은 Windows의 IOCTL_STORAGE_QUERY_PROPERTY로 버스 종류와 탐색 지연 여부를 확인합니다. 볼륨에서 확인되지 않으면 한 개의 디스크 영역으로 구성된 경우에만 해당 디스크의 속성을 조회합니다. 메타데이터 조회에는 읽기·쓰기 권한을 요청하지 않습니다. 장치별 보수적인 상한은 README.md에 정리했습니다.
- 작업 1과 3은 압축 형식 다음에 스레드 수, 메모리 예산(MiB), 버퍼 크기(KiB)를 u32 세 개로 전송합니다. 진행 태그 2 뒤에는 항목 인덱스(u32), 누적 처리량(u64), 처리한 항목 수(u32)가 옵니다. 병렬 처리 순서와 항목 수는 다를 수 있습니다. 이전 버전의 작업 프로그램과 섞어 쓰지 마세요.
- src\Transfer.cs는 작업마다 별도 카운터와 단조 시계를 사용합니다. 화면은 약 180ms 간격으로 표시하고 새 데이터가 쌓인 구간의 속도에 지수 평활을 적용합니다. 초기 0.5초 동안은 추정치를 보류합니다. 진행량 보고가 끊기면 3초 후 속도와 예상 시간을 숨깁니다.
- tests\Smoke.cs는 장치 종류 판별, 혼합 장치 우선순위, 수동 모드 유지, 순차 처리, 진행률, 남은 시간과 정체 처리를 검사합니다. tests\Render.cs는 화면 갱신과 작업 종료 시 초기화를 검사합니다. 추가로 .\build\Render.exe --live를 실행하면 2 MiB 파일 96개를 생성해 실제 압축 화면을 build\live17.png로 저장하고 무결성을 검사합니다. 임시 공간이 약 400 MiB 필요합니다.
- 개발 PC의 작업 볼륨은 SSD로 감지되었습니다. HDD와 NVMe 정책은 모의 장치 정보로 검사했습니다. HDD용 순차 처리도 SSD에서 강제로 실행해 원본과 비교했습니다. 장치별 상한은 실제 장치 전반에서 최적값을 입증한 수치가 아닙니다.
- 같은 6코어 PC의 1.5 자동 모드 측정에서 압축과 열기·풀기 중앙값은 4 KiB 파일 1,000개에서 각각 122.6ms와 264.7ms, 1 MiB 파일 48개에서 69.8ms와 71.5ms, 16 MiB 단일 파일에서 90.9ms와 61.3ms였습니다. 이전 버전과 측정 시점 및 CPU 부하가 달라 버전 간 차이를 직접 비교하기 어렵습니다.

## 1.4 성능 설정과 측정

- src\Performance.cs에서 Windows CPU 토폴로지, 프로세스 선호도, 시스템 사용률과 물리 메모리를 조회합니다. 여러 프로세서 그룹이 있거나 코어 정보를 얻지 못하면 .NET이 제공하는 논리 프로세서 수를 사용합니다. Rust도 사용 가능한 병렬도를 확인합니다. CPU를 특정 코어에 고정하지 않습니다.
- 자동 모드는 작업 시작 전에 최근 부하를 확인합니다. 작업을 마치면 측정 기준 시각을 갱신해 앱의 이전 작업을 배경 부하로 오인하지 않도록 합니다. 250ms 미만인 표본은 건너뜁니다. 첫 표본이 없으면 사용률에 따른 감축을 생략합니다.
- 압축은 처리한 결과를 원래 순서대로 기록합니다. 해제는 ZIP의 중앙 디렉터리를 공유하고 각 스레드는 별도 파일 핸들과 버퍼를 사용합니다. 진행률은 단일 수신부에서 집계합니다.
- tests\Smoke.cs는 모드별 스레드 수, 예상 가용 메모리, 동시 폴더 생성, 부분 선택, 취소, 메타데이터 불일치, 진행률을 검사합니다. tests\Interaction.cs는 별도 임시 설정으로 모드 전환, 저장과 취소를 검사합니다.
- 빌드 후 아래 명령으로 자동 모드를 측정합니다. 최고 성능 모드를 비교하려면 실행 전 환경 변수 MOA_BENCH_FAST를 1로 지정합니다.

~~~powershell
.\build\ZipBenchmark.exe
~~~

6코어 6스레드, RAM 15.9 GiB인 PC에서 1.3과 1.4 기본 설정을 연속 측정했습니다. 레벨 5로 동일한 난수 시드와 반복 패턴을 사용했습니다. 준비 1회를 제외한 5회의 중앙값이며 마지막 회차에는 모든 파일을 원본과 대조했습니다. 두 버전의 압축 결과 크기는 각 입력별로 같았습니다.

| 입력 | 버전 | 압축 ms | 열기 + 풀기 ms | Rust CPU ms (압축 / 열기와 풀기) | Rust 메모리 MiB (압축 / 풀기) |
| --- | --- | ---: | ---: | ---: | ---: |
| 4 KiB × 1,000 | 1.3 | 146.8 | 435.1 | 390.6 / 265.6 | 6.6 / 3.8 |
| 4 KiB × 1,000 | 1.4 자동 | 153.7 | 317.7 | 375.0 / 312.5 | 6.4 / 5.3 |
| 1 MiB × 48 | 1.3 | 95.8 | 116.8 | 265.6 / 78.1 | 7.7 / 3.5 |
| 1 MiB × 48 | 1.4 자동 | 75.6 | 66.7 | 265.6 / 78.1 | 12.3 / 5.3 |
| 16 MiB × 1 | 1.3 | 98.0 | 64.3 | 78.1 / 31.3 | 3.8 / 3.5 |
| 16 MiB × 1 | 1.4 자동 | 94.4 | 62.1 | 78.1 / 31.3 | 3.8 / 3.6 |

경과 시간은 화면을 제외한 작업 전체입니다. CPU는 작업 프로세스의 누적 시간이며 메모리는 진행률 수신 시점에 확인한 최대 작업 집합입니다. 시스템 부하와 캐시 상태에 따라 달라질 수 있습니다. 작은 파일 1,000개를 압축할 때 자동 모드는 3~6개 스레드를 배정했고 기존 6개 고정 방식보다 중앙값이 약 5% 늘었습니다. 여러 파일을 풀 때에는 메모리를 더 사용해 경과 시간을 줄였습니다.

## ZIP 압축 성능 측정 (1.0.1과 1.1의 이전 결과)

논리 프로세서 6개인 이 PC에서 표준 ZIP으로 반복 패턴과 난수를 섞은 데이터를 측정했습니다. 준비 실행 1회를 제외한 5회의 중앙값입니다. 화면을 띄우는 시간은 제외하고 Rust 프로세스 시작 시간은 포함했습니다. 각 버전이 만든 압축 파일을 다시 열고 풀었으며 마지막 회차에 모든 원본과 내용을 비교했습니다.

| 입력 | 버전 | 압축 | 열기 + 전체 풀기 | ZIP 크기 |
| --- | --- | --- | --- | --- |
| 4 KiB × 1,000 | 1.0.1 | 159.4 ms | 472.6 ms | 779,688 B |
| 4 KiB × 1,000 | 1.1 | 143.2 ms | 463.8 ms | 705,379 B |
| 16 MiB × 1 | 1.0.1 | 842.8 ms | 44.1 ms | 2,098,923 B |
| 16 MiB × 1 | 1.1 | 99.4 ms | 67.5 ms | 2,089,917 B |

두 버전의 표준 설정은 각각 7-Zip과 zlib-rs의 레벨 5를 사용합니다. 압축 구현과 파일 정보 수집 방식도 변경되어 언어만의 성능 차이를 측정한 실험으로 볼 수 없습니다. 작은 파일의 차이는 실행 환경에 따라 바뀔 수 있습니다.
