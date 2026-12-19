$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$releaseDir = Join-Path $repoRoot "bin\Release"
$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("StockAdvisorTests_" + [Guid]::NewGuid().ToString("N"))

New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
try {
    Copy-Item (Join-Path $releaseDir "StockAdvisor.exe") $tempDir -Force
    Copy-Item (Join-Path $releaseDir "Newtonsoft.Json.dll") $tempDir -Force

    $csc = "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe"
    $testExe = Join-Path $tempDir "StockAdvisorVerificationTests.exe"
    $srcFile = Join-Path $PSScriptRoot "StockAdvisorVerificationTests.cs"

    & $csc /nologo /target:exe /out:$testExe /r:"$tempDir\StockAdvisor.exe" /r:"$tempDir\Newtonsoft.Json.dll" /r:System.Drawing.dll $srcFile
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $testExe
    exit $LASTEXITCODE
}
finally {
    if (Test-Path $tempDir) { Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue }
}
