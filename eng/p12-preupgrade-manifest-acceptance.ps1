param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Exercise the exact production function, without invoking the live server, SQL, or maintenance mode.
$source = Join-Path $PSScriptRoot '..\deploy\setup\Prepare-MamServerUpgrade.ps1'
$tokens = $null
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path $source).Path, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count -gt 0) { throw 'Pre-upgrade PowerShell failed to parse.' }
$functionAst = $ast.Find({ param($node)
    $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
    $node.Name -eq 'Get-VerifiedServerInstallerHash'
}, $true)
if ($null -eq $functionAst) { throw 'Production installer manifest verifier is missing.' }
. ([scriptblock]::Create($functionAst.Extent.Text))

$work = Join-Path ([IO.Path]::GetTempPath()) ('mam-preupgrade-manifest-test-' + [guid]::NewGuid().ToString('N'))
$version = '0.12.19-p12.54'
$commit = '1234567890abcdef1234567890abcdef12345678'
$canonicalName = "DiwanMAM-Server-Setup-$version-x64.exe"
$canonical = Join-Path $work $canonicalName
$renamed = Join-Path $work "DiwanMAM-Server-Setup-$version-x64 (1).exe"
$manifestPath = Join-Path $work 'setup-manifest.json'
New-Item -ItemType Directory -Force -Path $work | Out-Null

function Write-FixtureManifest {
    $json = $script:manifest | ConvertTo-Json -Depth 5
    Set-Content -LiteralPath $script:manifestPath -Value $json -Encoding UTF8
}
function Assert-Pass([string]$Label,[string]$Path) {
    $actual = Get-VerifiedServerInstallerHash -Path $Path -ExpectedVersion $script:version -ExpectedCommit $script:commit
    if ($actual -ne $script:goodHash) { throw "$Label returned an invalid hash." }
    Write-Host "PASS $Label"
}
function Assert-Fails([string]$Label,[string]$ExpectedMessage) {
    $failed = $false
    try { $null = Get-VerifiedServerInstallerHash -Path $script:renamed -ExpectedVersion $script:version -ExpectedCommit $script:commit }
    catch {
        if ($_.Exception.Message -notlike "*$ExpectedMessage*") { throw "$Label produced unexpected exception: $($_.Exception.Message)" }
        $failed = $true
    }
    if (-not $failed) { throw "$Label was not rejected." }
    Write-Host "PASS rejected $Label"
}

try {
    Set-Content -LiteralPath $canonical -Value 'fixture-setup-binary' -Encoding ASCII -NoNewline
    $script:goodHash = (Get-FileHash -LiteralPath $canonical -Algorithm SHA256).Hash.ToLowerInvariant()
    $script:goodBytes = (Get-Item -LiteralPath $canonical).Length
    $script:manifest = [ordered]@{
        version = $version
        commit = $commit
        artifacts = @(
            [ordered]@{ file = $canonicalName; bytes = $goodBytes; sha256 = $goodHash },
            [ordered]@{ file = "DiwanMAM-Desktop-Setup-$version-x64.exe"; bytes = 42; sha256 = ('0' * 64) }
        )
    }

    Write-FixtureManifest
    Assert-Pass 'canonical setup filename' $canonical
    Move-Item -LiteralPath $canonical -Destination $renamed
    Assert-Pass 'browser-renamed setup (1) with identical SHA-256' $renamed

    $manifest.version = '0.12.19-p12.53'
    Write-FixtureManifest
    Assert-Fails 'stale-version manifest' 'manifest version'
    $manifest.version = $version

    $manifest.commit = 'ffffffffffffffffffffffffffffffffffffffff'
    Write-FixtureManifest
    Assert-Fails 'mismatched commit' 'manifest commit'
    $manifest.commit = $commit

    $manifest.artifacts[0].sha256 = ('f' * 64)
    Write-FixtureManifest
    Assert-Fails 'tampered SHA-256' 'SHA256'
    $manifest.artifacts[0].sha256 = $goodHash

    $manifest.artifacts[0].bytes = $goodBytes + 1
    Write-FixtureManifest
    Assert-Fails 'mismatched package length' 'length'
    $manifest.artifacts[0].bytes = $goodBytes

    $manifest.artifacts += [ordered]@{ file = $canonicalName; bytes = $goodBytes; sha256 = $goodHash }
    Write-FixtureManifest
    Assert-Fails 'ambiguous duplicate artifact' 'exactly once'
    $manifest.artifacts = @($manifest.artifacts | Select-Object -First 2)

    $manifest.artifacts[0].file = 'DiwanMAM-Server-Setup-0.12.19-p12.53-x64.exe'
    Write-FixtureManifest
    Assert-Fails 'wrong official artifact identity' 'exactly once'

    Write-Host 'P12 manifest rename/tamper acceptance: SUCCESS'
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
