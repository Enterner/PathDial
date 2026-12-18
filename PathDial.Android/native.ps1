param([string]$Hev)
$ErrorActionPreference = 'Stop'
function Set-TunnelSource([string]$Name, [string]$Find, [string]$Replacement) {
    $file = Join-Path $Hev "src/$Name"
    $source = [IO.File]::ReadAllText($file)
    if (!$source.Contains($Find)) { throw "Cannot patch $Name" }
    [IO.File]::WriteAllText($file,$source.Replace($Find,$Replacement))
}
Copy-Item "$PSScriptRoot/route.h" "$Hev/src/pathdial-route.h" -Force
Set-TunnelSource 'hev-socks5-tunnel.c' 'static int run;' "#include `"pathdial-route.h`"`nstatic int run;"
Set-TunnelSource 'hev-socks5-session.h' 'HevListNode node;' "HevListNode node;`n    int app_port;"
foreach ($proto in 'tcp','udp') {
    $number = if ($proto -eq 'tcp') {6} else {17}
    $dest = if ($proto -eq 'tcp') {'&pcb->local_ip, pcb->local_port'} else {'addr, port'}
    $line = "node = hev_socks5_session_get_node (HEV_SOCKS5_SESSION ($proto));"
    Set-TunnelSource 'hev-socks5-tunnel.c' $line "$line`n    container_of(node, HevSocks5SessionData, node)->app_port = app_port($number, &pcb->remote_ip, pcb->remote_port, $dest);"
}
Set-TunnelSource 'hev-socks5-session.c' '#include <errno.h>' "#include <errno.h>`n#include `"hev-compiler.h`""
Set-TunnelSource 'hev-socks5-session.c' 'res = hev_socks5_client_connect (' "int route = container_of(hev_socks5_session_get_node(self), HevSocks5SessionData, node)->app_port;`n    if (route < 0) return;`n    res = hev_socks5_client_connect ("
Set-TunnelSource 'hev-socks5-session.c' 'srv->port);' 'route ? route : srv->port);'
