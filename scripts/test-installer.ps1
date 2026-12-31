param([Parameter(Mandatory)][string]$Payload)
$ErrorActionPreference = 'Stop'
# Compile an isolated, non-elevated variant with the same payload. Never touch the live tray, tasks or shortcuts.
$work = Join-Path ([IO.Path]::GetTempPath()) ("PathDial-Smoke-" + [guid]::NewGuid().ToString('N'))
$target = Join-Path $work '测试 安装'
& (Join-Path $PSScriptRoot 'build-installer.ps1') -Payload $Payload -Destination $work -SmokeTest
$setup = Join-Path $work 'PathDial-Smoke.exe'
foreach ($pass in 1,2) {
    $argsList = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/LANG=zh',"/DIR=""$target""","/LOG=""$work\setup-$pass.log""")
    $process = Start-Process -FilePath $setup -ArgumentList $argsList -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Setup failed. See $work\setup-$pass.log" }
    foreach ($file in Get-ChildItem -LiteralPath $Payload -Recurse -File) {
        $relative = $file.FullName.Substring((Resolve-Path -LiteralPath $Payload).Path.Length + 1)
        if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath (Join-Path $target $relative)).Hash) {
            throw "Installed file mismatch: $relative"
        }
    }
    if (!(Test-Path -LiteralPath "$target\PathDial.install")) { throw 'Missing installer marker.' }
    if ($pass -eq 1) {
        Set-Content -LiteralPath "$target\user-data.txt" -Value 'preserve me'
        Set-Content -LiteralPath "$target\Documentation.zip" -Value 'repair me'
    }
    Write-Host "Install pass $pass verified."
}
$remove = Join-Path $target 'unins000.exe'
$process = Start-Process -FilePath $remove -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -WindowStyle Hidden -Wait -PassThru
if ($process.ExitCode -ne 0 -or (Test-Path -LiteralPath "$target\PathDial.exe") -or
    (Test-Path -LiteralPath "$target\PathDial.install") -or (Test-Path -LiteralPath "$target\mihomo.exe") -or
    (Get-Content -LiteralPath "$target\user-data.txt") -ne 'preserve me') { throw "Uninstall check failed in $target" }
Write-Host "Uninstall preserved unrelated files. Logs in $work"
