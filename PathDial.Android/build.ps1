param(
    [string] $Sdk = $env:ANDROID_HOME,
    [string] $Ndk = $env:ANDROID_NDK_HOME,
    [string] $Keystore,
    [switch] $RebuildNative,
    [switch] $Preview
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$tools = [IO.Path]::GetFullPath("$PSScriptRoot/../toolchain/android-tools")
$keys = [IO.Path]::GetFullPath("$PSScriptRoot/../toolchain/keys")
$artifacts = [IO.Path]::GetFullPath("$PSScriptRoot/../artifacts")
$out = "$artifacts/android-build"
$bt = "$tools/android-15"
$platform = "$tools/android-35/android.jar"
if ($Sdk) {
    $bt = "$Sdk/build-tools/35.0.0"
    $platform = "$Sdk/platforms/android-35/android.jar"
}
if (!$Ndk) { $Ndk = "$tools/android-ndk-r27c" }
if ($env:JAVA_HOME) { $env:Path = "$env:JAVA_HOME/bin;$env:Path" }

function Invoke-BuildTool($tool, [string[]]$arguments) {
    & $tool @arguments
    if ($LASTEXITCODE -ne 0) { throw "$tool failed ($LASTEXITCODE)" }
}

function Get-Dependency($path, $hash) {
    New-Item -Force -ItemType Directory $tools | Out-Null
    $file = "$tools/$([IO.Path]::GetFileName($path))"
    if (!(Test-Path $file)) {
        Invoke-WebRequest "https://github.com/$path" -OutFile "$file.partial"
        Move-Item -LiteralPath "$file.partial" -Destination $file
    }
    if ((Get-FileHash $file).Hash -ne $hash) { throw "SHA256 mismatch: $file" }
    return $file
}

if (Test-Path $out) { Remove-Item -LiteralPath $out -Force -Recurse }
New-Item -Force -ItemType Directory $artifacts,"$out/dex","$out/gen","$out/classes","$out/assets/licenses" | Out-Null
$cores = @{
    'arm64-v8a' = Get-Dependency 'MetaCubeX/mihomo/releases/download/v1.19.34/mihomo-android-arm64-v8-v1.19.34.gz' '48a71fc6a68e2909587176e0ab7185d8f2fac298fa96ccdacf30ea86ab2359b5'
    'x86_64' = Get-Dependency 'MetaCubeX/mihomo/releases/download/v1.19.34/mihomo-android-amd64-v1.19.34.gz' '99ce9a0226e12c718e749436d7ae0f35300b6e19f757edd09994efd1eab5d2ff'
}
$src = Get-Dependency 'heiher/hev-socks5-tunnel/releases/download/2.21.0/hev-socks5-tunnel-2.21.0.tar.xz' 'c44024187f71ddcda046e719aae4176db53838601c0b76e92457046ef56c59fc'
$hev = "$tools/hev-app-routes"
if ($RebuildNative -or !(Test-Path "$hev/route.hash") -or (Get-Content "$hev/route.hash") -ne ((Get-FileHash "$PSScriptRoot/native.ps1").Hash + (Get-FileHash "$PSScriptRoot/route.h").Hash) -or !(Test-Path "$hev/libs/arm64-v8a/libhev-socks5-tunnel.so") -or !(Test-Path "$hev/libs/x86_64/libhev-socks5-tunnel.so")) {
    New-Item -Force -ItemType Directory $hev | Out-Null
    Invoke-BuildTool tar.exe @('-xf',$src,'-C',$hev,'--strip-components','1')
    & "$PSScriptRoot/native.ps1" -Hev $hev
    Invoke-BuildTool "$Ndk/ndk-build.cmd" @('-C',$hev,'-j6','NDK_PROJECT_PATH=.','APP_BUILD_SCRIPT=Android.mk',
        'NDK_APPLICATION_MK=Application.mk','APP_ABI=arm64-v8a x86_64','APP_MODULES=hev-socks5-tunnel',
        'APP_SUPPORT_FLEXIBLE_PAGE_SIZES=true','REV_ID=2.21.0')
    Set-Content "$hev/route.hash" ((Get-FileHash "$PSScriptRoot/native.ps1").Hash + (Get-FileHash "$PSScriptRoot/route.h").Hash)
}
Copy-Item "$hev/LICENSE" "$out/assets/licenses/hev.txt"
foreach ($component in 'hev-task-system','lwip','yaml') {
    Copy-Item "$hev/third-part/$component/LICENSE" "$out/assets/licenses/$component.txt"
}
Copy-Item "$PSScriptRoot/../rules/*.mrs","$PSScriptRoot/../rules/*.rule" "$out/assets/"
Copy-Item "$PSScriptRoot/licenses/*" "$out/assets/licenses/"
Invoke-BuildTool "$bt/aapt2.exe" @('compile','--dir',"$PSScriptRoot/res",'-o',"$out/resources.zip")
$linkOptions = if ($Preview) { @('--rename-manifest-package','io.pathdial.preview') } else { @() }
Invoke-BuildTool "$bt/aapt2.exe" (@('link','-I',$platform,'-A',"$out/assets",'--manifest',"$PSScriptRoot/AndroidManifest.xml",
    '--java',"$out/gen",'-o',"$out/raw.apk","$out/resources.zip") + $linkOptions)
$sources = (Get-ChildItem "$PSScriptRoot/src","$out/gen","$hev/android/hev" -Filter *.java -Recurse).FullName
Invoke-BuildTool javac (@('-encoding','UTF-8','-source','8','-target','8','-bootclasspath',
    "$platform;$bt/core-lambda-stubs.jar",'-d',"$out/classes") + $sources)
[IO.Compression.ZipFile]::CreateFromDirectory("$out/classes","$out/app.jar")
Invoke-BuildTool java @('-cp',"$bt/lib/d8.jar",'com.android.tools.r8.D8','--min-api','29','--lib',$platform,
    '--output',"$out/dex","$out/app.jar")
$zip = [IO.Compression.ZipFile]::Open("$out/raw.apk",'Update')
try {
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,"$out/dex/classes.dex",'classes.dex') | Out-Null
    foreach ($abi in $cores.Keys) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,"$hev/libs/$abi/libhev-socks5-tunnel.so","lib/$abi/libhev-socks5-tunnel.so") | Out-Null
        $stream = [IO.Compression.GZipStream]::new([IO.File]::OpenRead($cores[$abi]),[IO.Compression.CompressionMode]::Decompress)
        $entry = $zip.CreateEntry("lib/$abi/libmihomo.so",'Fastest').Open()
        try { $stream.CopyTo($entry) } finally { $entry.Dispose(); $stream.Dispose() }
    }
} finally { $zip.Dispose() }
Invoke-BuildTool "$bt/zipalign.exe" @('-f','-P','16','4',"$out/raw.apk","$out/aligned.apk")
New-Item -Force -ItemType Directory $keys | Out-Null
$key = if ($Keystore) { $Keystore } else { "$keys/local-test.jks" }
if (!(Test-Path $key)) {
    Invoke-BuildTool keytool @('-genkeypair','-keystore',$key,'-storepass','android','-keypass','android',
        '-alias','androiddebugkey','-keyalg','RSA','-keysize','2048','-validity','10000','-dname','CN=PathDial Local Test')
}
$version = ([xml](Get-Content "$PSScriptRoot/AndroidManifest.xml" -Raw)).manifest.versionName
if ($version -notmatch '^[0-9]+[0-9A-Za-z.-]*$') { throw 'Missing or invalid versionName.' }
$releaseDir = [IO.Path]::GetFullPath("$PSScriptRoot/../packages/v$version")
if (!$Preview) { New-Item -Force -ItemType Directory $releaseDir | Out-Null }
$apk = if ($Preview) { "$artifacts/preview.apk" } else { "$releaseDir/PathDial-$version-android.apk" }
Invoke-BuildTool java @('-jar',"$bt/lib/apksigner.jar",'sign','--v4-signing-enabled','false','--ks',$key,'--ks-pass','pass:android','--out',$apk,"$out/aligned.apk")
Invoke-BuildTool java @('-jar',"$bt/lib/apksigner.jar",'verify','--verbose',$apk)
Get-FileHash $apk | Format-List
