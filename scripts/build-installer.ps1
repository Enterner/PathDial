param(
    [Parameter(Mandatory)][string]$Payload,
    [Parameter(Mandatory)][string]$Destination,
    [switch]$SmokeTest
)
$ErrorActionPreference = 'Stop'
$compiler = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
if (!$compiler) { throw 'Install Inno Setup 6.5 or later to build the Windows installer.' }
$translation = Join-Path $env:TEMP 'pd-inno-ChineseSimplified.isl'
$expected = 'E0B0B350E2245F3C5E65586DFE43D574F6E7F06F2261149ABA284954B3FC9A8D'
if (!(Test-Path -LiteralPath $translation) -or (Get-FileHash $translation).Hash -ne $expected) {
    Invoke-WebRequest 'https://raw.githubusercontent.com/jrsoftware/issrc/6ef32198ef1f7b7b375cd4b6b90896c2a58eb4c2/Files/Languages/ChineseSimplified.isl' -OutFile $translation -TimeoutSec 60 -UseBasicParsing
}
if ((Get-FileHash $translation).Hash -ne $expected) { throw 'Inno Setup translation checksum mismatch.' }
$payloadPath = (Resolve-Path -LiteralPath $Payload).Path
$info = (Get-Item -LiteralPath (Join-Path $payloadPath 'PathDial.exe')).VersionInfo
$version = "$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)"
$driver = (Get-Content "$PSScriptRoot/release-dependencies.json" -Raw | ConvertFrom-Json).proxifyre.file
$destinationPath = (New-Item -ItemType Directory -Force -Path $Destination).FullName
$options = @('/Q', "/O$destinationPath", "/DTranslation=$translation", "/DPayload=$payloadPath", "/DReleaseVersion=$version", "/DDriverSetup=$driver")
if ($SmokeTest) { $options += @('/DSmokeTest', '/FPathDial-Smoke') }
& $compiler @options "$PSScriptRoot\PathDial.iss"
if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }
