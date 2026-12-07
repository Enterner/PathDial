param([string]$Dotnet = 'dotnet')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$project = Join-Path $root 'PathDial.Desktop/PathDial.Desktop.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^[0-9]+[0-9A-Za-z.-]*$') { throw 'PathDial version is missing or invalid.' }
$name = "PathDial-${version}-win-x64"
$output = Join-Path $artifacts $name
$zip = Join-Path $artifacts "$name.zip"

& $Dotnet publish $project -c Release -r win-x64 --self-contained true -o $output `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw 'PathDial build failed.' }

$exe = Join-Path $output 'PathDial.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'PathDial.exe was not produced.' }
if (Get-ChildItem -LiteralPath $output -Recurse -Filter '*.sys' -File) { throw 'The preview package must exclude driver images.' }

$licenses = Join-Path $output 'licenses'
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
    $version = $dependency.version.TrimStart('[').Split(',')[0]
    $runtime = Join-Path (Join-Path $packages $entry.Id.ToLowerInvariant()) $version
    $notices = @('LICENSE', 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT', 'ThirdPartyNotices.txt')
    foreach ($name in $notices) {
        $source = Join-Path $runtime $name
        if (Test-Path -LiteralPath $source) {
            Copy-Item -LiteralPath $source -Destination (Join-Path $licenses ($entry.Prefix + '-' + $name))
        }
    }
}
& (Join-Path $PSScriptRoot 'stage-dependencies.ps1') -Output $output
Copy-Item -LiteralPath (Join-Path $root 'README.md'), (Join-Path $root 'PREREQUISITES.md'), `
    (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Destination $output
Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zip -CompressionLevel Optimal -Force
Get-Item -LiteralPath $exe, $zip
