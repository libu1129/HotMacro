# HotMacro 빌드·시험·내보내기
#   pwsh -File build.ps1            빌드 → 시험(핵심+화면) → dist\HotMacro.exe
#   pwsh -File build.ps1 -SkipTests 시험 없이 빌드만
param([switch]$SkipTests)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

dotnet build "$root\src\HotMacro\HotMacro.csproj" -c Release -nologo
if ($LASTEXITCODE -ne 0) { throw "빌드 실패" }

if (-not $SkipTests) {
    dotnet build "$root\tests\HotMacro.Tests\HotMacro.Tests.csproj" -c Release -nologo
    if ($LASTEXITCODE -ne 0) { throw "시험 빌드 실패" }
    # 화면 그림은 tests\HotMacro.Tests\bin\shots 에 남는다(윈도우 10·11 기본 테마로 그림).
    & "$root\tests\HotMacro.Tests\bin\Release\net48\HotMacro.Tests.exe" "$root\tests\HotMacro.Tests\bin\shots" --aero2
    if ($LASTEXITCODE -ne 0) { throw "시험 실패" }
}

New-Item -ItemType Directory -Force "$root\dist" | Out-Null
Copy-Item "$root\src\HotMacro\bin\Release\net48\HotMacro.exe" "$root\dist\HotMacro.exe" -Force
$hash = Get-FileHash "$root\dist\HotMacro.exe" -Algorithm SHA256
"dist\HotMacro.exe  $((Get-Item "$root\dist\HotMacro.exe").Length) bytes  SHA256 $($hash.Hash)"
