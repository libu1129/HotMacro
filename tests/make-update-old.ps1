# 사용자 화면 업데이트 시험(HotMacro.Tests.exe --interactive)에 쓰는 '옛 판'을 만든다.
#   pwsh -File tests\make-update-old.ps1
# 지금 소스를 버전 1.0.0으로, 새 버전 확인 주소를 시험이 띄우는 가짜 서버(127.0.0.1:18765)로 바꿔 빌드해
# tests\HotMacro.Tests\bin\Release\net48\update-old\HotMacro.exe 에 둔다. 저장소의 소스는 바꾸지 않는다(임시 폴더에 복사해 고침).
param([int]$Port = 18765)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) ("HotMacroUpdateOld-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$out = Join-Path $root 'tests\HotMacro.Tests\bin\Release\net48\update-old'
try {
    Copy-Item (Join-Path $root 'src\HotMacro') $work -Recurse
    foreach ($d in 'bin', 'obj') { Remove-Item (Join-Path $work $d) -Recurse -Force -ErrorAction SilentlyContinue }

    $svc = Join-Path $work 'Services\UpdateService.cs'
    $text = [IO.File]::ReadAllText($svc)
    $base = "http://127.0.0.1:$Port"
    $swaps = [ordered]@{
        '"https://api.github.com/repos/libu1129/HotMacro/releases/latest"' = "`"$base/api/latest`""
        '"https://github.com/libu1129/HotMacro/releases/download/"'        = "`"$base/dl/`""
        '"https://github.com/libu1129/HotMacro/releases/latest"'           = "`"$base/page`""
    }
    foreach ($k in $swaps.Keys) {
        $n = ([regex]::Matches($text, [regex]::Escape($k))).Count
        if ($n -ne 1) { throw "UpdateService.cs에서 $k 가 $n 번 나옴(1번이어야 함). 주소가 바뀌었으면 이 스크립트를 고친다." }
        $text = $text.Replace($k, $swaps[$k])
    }
    [IO.File]::WriteAllText($svc, $text, (New-Object Text.UTF8Encoding $true))

    dotnet build (Join-Path $work 'HotMacro.csproj') -c Release -nologo -p:Version=1.0.0 | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "옛 판 빌드 실패" }

    New-Item -ItemType Directory -Force $out | Out-Null
    Copy-Item (Join-Path $work 'bin\Release\net48\HotMacro.exe') (Join-Path $out 'HotMacro.exe') -Force
    $exe = Get-Item (Join-Path $out 'HotMacro.exe')
    $ver = [Reflection.AssemblyName]::GetAssemblyName($exe.FullName).Version
    "update-old\HotMacro.exe  버전 $ver  $($exe.Length) bytes  SHA256 $((Get-FileHash $exe.FullName -Algorithm SHA256).Hash)  확인 주소 $base"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
