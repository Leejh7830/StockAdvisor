param(
    [switch]$NoBuild
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$releaseDir = Join-Path $repoRoot "bin\Release"
$exePath = Join-Path $releaseDir "StockAdvisor.exe"
$csprojPath = Join-Path $repoRoot "StockAdvisor.csproj"

function Resolve-VsTool {
    param([string]$RelativePath)
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $installPath = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath 2>$null
        if ($installPath) {
            $candidate = Join-Path $installPath $RelativePath
            if (Test-Path $candidate) { return $candidate }
        }
    }
    foreach ($edition in @("Community", "Professional", "Enterprise", "BuildTools")) {
        foreach ($ver in @("2022", "2019")) {
            $cand = "C:\Program Files\Microsoft Visual Studio\$ver\$edition\$RelativePath"
            if (Test-Path $cand) { return $cand }
            $cand86 = "C:\Program Files (x86)\Microsoft Visual Studio\$ver\$edition\$RelativePath"
            if (Test-Path $cand86) { return $cand86 }
        }
    }
    throw "Could not locate $RelativePath via vswhere or standard Visual Studio paths."
}

$msbuild = Resolve-VsTool "MSBuild\Current\Bin\MSBuild.exe"
$csc = Resolve-VsTool "MSBuild\Current\Bin\Roslyn\csc.exe"

# [Muse D·I] 실행 파일이 없거나 프로젝트 소스(.cs / .csproj — 루트·Modules·StockAdvisor·Utils·Shared 포함)보다 오래됐으면 자동 빌드(또는 -NoBuild 시 즉시 실패)
$srcCandidates = @()
$srcCandidates += Get-ChildItem -Path $repoRoot -Filter "*.cs" -ErrorAction SilentlyContinue
$srcCandidates += Get-ChildItem -Path $repoRoot -Filter "*.csproj" -ErrorAction SilentlyContinue
foreach ($sub in @("Modules", "StockAdvisor", "Utils", "Shared")) {
    $subPath = Join-Path $repoRoot $sub
    if (Test-Path $subPath) {
        $srcCandidates += Get-ChildItem -Path $subPath -Recurse -Filter "*.cs" -ErrorAction SilentlyContinue
    }
}
$latestSrc = $srcCandidates | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1

$needsBuild = -not (Test-Path $exePath)
if (-not $needsBuild -and $latestSrc) {
    $exeTime = (Get-Item $exePath).LastWriteTimeUtc
    if ($latestSrc.LastWriteTimeUtc -gt $exeTime) {
        $needsBuild = $true
    }
}

if ($needsBuild) {
    if ($NoBuild) {
        Write-Error "StockAdvisor.exe is missing or older than source file '$($latestSrc.FullName)'. Rebuild first or omit -NoBuild."
        exit 1
    }
    Write-Host "[run_tests] Binary is missing or older than sources -> running Release Build..."
    & $msbuild $csprojPath /p:Configuration=Release /t:Build /v:minimal
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("StockAdvisorTests_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
try {
    Copy-Item $exePath $tempDir -Force
    Copy-Item (Join-Path $releaseDir "Newtonsoft.Json.dll") $tempDir -Force
    $materialSkinDll = Join-Path $releaseDir "MaterialSkin.dll"
    if (Test-Path $materialSkinDll) {
        Copy-Item $materialSkinDll $tempDir -Force
    }

    $testExe = Join-Path $tempDir "StockAdvisorVerificationTests.exe"
    $srcFile = Join-Path $PSScriptRoot "StockAdvisorVerificationTests.cs"

    & $csc /nologo /target:exe /out:$testExe /r:"$tempDir\StockAdvisor.exe" /r:"$tempDir\Newtonsoft.Json.dll" /r:"$tempDir\MaterialSkin.dll" /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Net.Http.dll $srcFile
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $testExe
    exit $LASTEXITCODE
}
finally {
    if (Test-Path $tempDir) { Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue }
}
