param([string]$Dotnet = 'dotnet', [string]$ArtifactsDirectory, [string[]]$DeltaBase)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = if ($ArtifactsDirectory) { $ArtifactsDirectory } else { Join-Path $root 'artifacts' }
$project = Join-Path $root 'PathDial.Desktop/PathDial.Desktop.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^[0-9]+[0-9A-Za-z.-]*$') { throw 'PathDial version is missing or invalid.' }
$name = "PathDial-${version}-win-x64"
$output = Join-Path $artifacts $name
if (Test-Path -LiteralPath $output) { $output = Join-Path $artifacts "$name-$(Get-Date -Format yyyyMMddHHmmss)" }
$materials = Join-Path $artifacts "$name-materials"
$sourceZip = Join-Path $artifacts "PathDial-$version-third-party-sources.zip"

& $Dotnet publish $project -c Release -r win-x64 --self-contained true -o $output `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw 'PathDial build failed.' }

$exe = Join-Path $output 'PathDial.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'PathDial.exe was not produced.' }
if (Get-ChildItem -LiteralPath $output -Recurse -Filter '*.sys' -File) { throw 'The preview package must exclude driver images.' }

$licenses = Join-Path $materials 'licenses'
New-Item -ItemType Directory -Path $licenses -Force | Out-Null

$assets = Get-Content -LiteralPath (Join-Path $root 'PathDial.Desktop/obj/project.assets.json') -Raw | ConvertFrom-Json
$packages = $assets.project.restore.packagesPath
$dependencies = $assets.project.frameworks.PSObject.Properties.Value | ForEach-Object { $_.downloadDependencies }
Copy-Item -LiteralPath (Join-Path $packages 'wpf-ui/4.3.0/LICENSE.md') -Destination (Join-Path $licenses 'WPF-UI-LICENSE.md')
Copy-Item -LiteralPath (Join-Path $packages 'wpf-ui/4.3.0/ThirdPartyNotices.txt') -Destination (Join-Path $licenses 'WPF-UI-NOTICES.txt')
Copy-Item -LiteralPath (Join-Path $packages 'system.security.cryptography.protecteddata/10.0.0/THIRD-PARTY-NOTICES.TXT') `
    -Destination (Join-Path $licenses 'ProtectedData-NOTICES.txt')
Copy-Item -LiteralPath (Join-Path $root 'licenses/YamlDotNet-LICENSE.txt') -Destination $licenses
foreach ($entry in @(
    @{ Prefix = 'WindowsDesktop'; Id = 'Microsoft.WindowsDesktop.App.Runtime.win-x64' },
    @{ Prefix = 'NET'; Id = 'Microsoft.NETCore.App.Runtime.win-x64' }
)) {
    $dependency = $dependencies | Where-Object { $_.name -eq $entry.Id } | Select-Object -First 1
    if (-not $dependency) { throw "Runtime pack missing for $($entry.Id)." }
    $runtimeVersion = $dependency.version.TrimStart('[').Split(',')[0]
    $runtime = Join-Path (Join-Path $packages $entry.Id.ToLowerInvariant()) $runtimeVersion
    $notices = @('LICENSE', 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT', 'ThirdPartyNotices.txt')
    foreach ($name in $notices) {
        $source = Join-Path $runtime $name
        if (Test-Path -LiteralPath $source) {
            Copy-Item -LiteralPath $source -Destination (Join-Path $licenses ($entry.Prefix + '-' + $name))
        }
    }
}
& (Join-Path $PSScriptRoot 'stage-dependencies.ps1') -Output $output -Materials $materials
Copy-Item -LiteralPath (Join-Path $root 'README.md'), (Join-Path $root 'PREREQUISITES.md'), `
    (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Destination $materials
$thirdParty = Join-Path $materials 'third-party'
Compress-Archive -LiteralPath $thirdParty, (Join-Path $materials 'THIRD-PARTY-NOTICES.md'), $licenses -DestinationPath $sourceZip -Force
$documents = @($licenses, (Join-Path $materials 'README.md'), (Join-Path $materials 'PREREQUISITES.md'),
    (Join-Path $materials 'THIRD-PARTY-NOTICES.md'))
Compress-Archive -LiteralPath $documents -DestinationPath (Join-Path $output 'Documentation.zip') -Force
& (Join-Path $PSScriptRoot 'build-installer.ps1') -Payload $output -Destination $artifacts
$setup = Join-Path $artifacts "PathDial-$version-win-x64-setup.exe"
# Windows 0.1.4 introduced the patch reader. Earlier versions remain test fixtures only.
$baseRoot = Join-Path $root 'artifacts/delta-bases'
$firstDeltaVersion = [version]'0.1.4'
$targetVersion = [version]$version
if (!$DeltaBase -and (Test-Path -LiteralPath $baseRoot)) {
    $DeltaBase = @(Get-ChildItem -Path (Join-Path $baseRoot 'v*/PathDial.exe') -File |
        Where-Object {
            if ($_.Directory.Name -notmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') { return $false }
            $candidate = [version]$_.Directory.Name.Substring(1)
            $candidate -ge $firstDeltaVersion -and $candidate -lt $targetVersion
        } |
        Sort-Object { [version]$_.Directory.Name.Substring(1) } -Descending |
        Select-Object -First 4 -ExpandProperty FullName)
}
$patches = @()
if ($DeltaBase.Count) {
    $patches = @(& $Dotnet run --project (Join-Path $PSScriptRoot 'Delta/Delta.csproj') -c Release -- $output $setup @DeltaBase |
        ForEach-Object {
            Write-Host $_
            if ($_ -match ' -> (PathDial-[^ ]+\.pdelta) ') { Join-Path $artifacts $Matches[1] }
        })
    if ($LASTEXITCODE -ne 0) { throw 'Incremental update generation failed.' }
}
$cache = New-Item -ItemType Directory -Path (Join-Path $baseRoot "v$version") -Force
Copy-Item -LiteralPath $exe -Destination $cache.FullName -Force
function Get-ReleaseFileRecord([string]$Path) {
    $file = Get-Item -LiteralPath $Path
    return [ordered]@{
        name = $file.Name
        url = "https://github.com/Enterner/PathDial/releases/download/v$version/$($file.Name)"
        sha256 = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
        size = $file.Length
    }
}
$files = [ordered]@{}
$outputRoot = $output.TrimEnd('\', '/')
foreach ($file in Get-ChildItem -LiteralPath $output -File -Recurse | Sort-Object FullName) {
    $relative = $file.FullName.Substring($outputRoot.Length + 1).Replace('\','/')
    $files[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}
$manifest = Join-Path $artifacts 'update.json'
$metadata = [ordered]@{
    version = $version
    installer = Get-ReleaseFileRecord $setup
    files = $files
    patches = @($patches | ForEach-Object { Get-ReleaseFileRecord $_ })
    sources = Get-ReleaseFileRecord $sourceZip
} | ConvertTo-Json -Depth 5
[IO.File]::WriteAllText($manifest, $metadata.Replace("`r`n", "`n") + "`n")
Get-Item -LiteralPath $setup, $sourceZip, $manifest
