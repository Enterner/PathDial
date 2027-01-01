param([Parameter(Mandatory)][string]$Output, [Parameter(Mandatory)][string]$Materials)

$ErrorActionPreference = 'Stop'
$manifestPath = Join-Path $PSScriptRoot 'release-dependencies.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
$cache = Join-Path ([IO.Path]::GetTempPath()) 'pathdial-dependencies'
$thirdParty = Join-Path $Materials 'third-party'
$sources = Join-Path $thirdParty 'sources'
$prerequisites = Join-Path $Output 'prerequisites'
$licenses = Join-Path $Materials 'licenses'
New-Item -ItemType Directory -Force -Path $cache, $sources, $prerequisites, $licenses | Out-Null

function Get-ReleaseAsset($Asset) {
    $cached = Join-Path $cache $Asset.file
    if ((Test-Path -LiteralPath $cached) -and (Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -eq $Asset.sha256) {
        return $cached
    }

    $pending = "$cached.$([Guid]::NewGuid().ToString('N')).download"
    try {
        Write-Host "Downloading $($Asset.file)"
        Invoke-WebRequest -Uri $Asset.url -UseBasicParsing -OutFile $pending -TimeoutSec 120
        if ((Get-FileHash -LiteralPath $pending -Algorithm SHA256).Hash -ne $Asset.sha256) {
            throw "SHA-256 verification failed for $($Asset.file)."
        }
        Move-Item -LiteralPath $pending -Destination $cached -Force
        return $cached
    }
    finally {
        if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$cachedKernel = Join-Path $cache 'mihomo.exe'
if (!(Test-Path -LiteralPath $cachedKernel) -or (Get-FileHash -LiteralPath $cachedKernel).Hash -ne $manifest.mihomo.exeSha256) {
    $kernelArchive = [IO.Compression.ZipFile]::OpenRead((Get-ReleaseAsset $manifest.mihomo))
    try {
        $kernel = @($kernelArchive.Entries | Where-Object { $_.Name -match '^mihomo.*\.exe$' })
        if ($kernel.Count -ne 1) { throw 'The Mihomo archive must contain one executable.' }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($kernel[0], $cachedKernel, $true)
    }
    finally { $kernelArchive.Dispose() }
}
if ((Get-FileHash -LiteralPath $cachedKernel).Hash -ne $manifest.mihomo.exeSha256) { throw 'Mihomo hash mismatch.' }
Copy-Item -LiteralPath $cachedKernel -Destination $Output

$setup = Get-ReleaseAsset $manifest.proxifyre
Copy-Item -LiteralPath $setup -Destination $prerequisites
$setupHash = "$($manifest.proxifyre.sha256.ToLowerInvariant())  $($manifest.proxifyre.file)"
Set-Content -LiteralPath (Join-Path $prerequisites "$($manifest.proxifyre.file).sha256") -Value $setupHash -Encoding ASCII

foreach ($asset in $manifest.sources) {
    $source = Get-ReleaseAsset $asset
    Copy-Item -LiteralPath $source -Destination $sources
    $members = @(& tar.exe -tf $source)
    if ($LASTEXITCODE -ne 0) { throw "Cannot list $($asset.file)." }
    $license = @($members | Where-Object { $_ -match '^[^/]+/LICENSE(\.(txt|md))?$' })
    if ($license.Count -ne 1) { throw "Cannot locate the license in $($asset.file)." }
    $contents = @(& tar.exe -xOf $source $license[0])
    if ($LASTEXITCODE -ne 0 -or !$contents.Count) { throw "Cannot read the license in $($asset.file)." }
    [IO.File]::WriteAllLines((Join-Path $licenses $asset.license), [string[]]$contents)
}
Copy-Item -LiteralPath $manifestPath -Destination $thirdParty

# Export the exact bundled rule sets as editable text in the source archive.
foreach ($rule in @{'cn-domain'='domain'; 'cn-ip'='ipcidr'}.GetEnumerator()) {
    $name = $rule.Key
    & $cachedKernel convert-ruleset $rule.Value mrs "$PSScriptRoot/../rules/$name.mrs" "$sources/$name.txt"
    if ($LASTEXITCODE -ne 0 -or !(Get-Item "$sources/$name.txt").Length) { throw "Cannot export $name." }
}
Copy-Item "$PSScriptRoot/../PathDial.Android/licenses/MetaRules.txt" -Destination $licenses
