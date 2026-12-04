# projects.ps1: a GlazeLauncher plugin over stdio (protocol 1). One JSON message per line.
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::InputEncoding = $utf8; [Console]::OutputEncoding = $utf8

function Send($message) {
    $message.jsonrpc = '2.0'
    [Console]::Out.WriteLine(($message | ConvertTo-Json -Compress -Depth 20))
    [Console]::Out.Flush()
}

function Push-Projects {
    $items = foreach ($root in ($env:PROJECT_ROOTS -split ';' | Where-Object { $_ -and (Test-Path -LiteralPath $_) })) {
        foreach ($dir in Get-ChildItem -LiteralPath $root -Directory) {
            @{ id = $dir.FullName.ToLowerInvariant(); type = 'project'; title = $dir.Name; subtitle = $root
               path = $dir.FullName; isFolder = $true; keywords = @($dir.FullName) }
        }
    }
    Send @{ method = 'results/set'; params = @{ search = 'projects'; items = @($items) } }
}

Send @{ id = 1; method = 'initialize'; params = @{ protocolVersion = 1; plugin = @{ id = 'projects'; name = 'Projects' } } }

while ($null -ne ($line = [Console]::In.ReadLine())) {
    if (-not $line.Trim()) { continue }
    $message = $line | ConvertFrom-Json
    switch ($message.method) {
        $null      { if ($message.id -eq 1 -and $message.result.enabled) { Push-Projects } }  # initialize's reply
        'refresh'  { Push-Projects }
        'setEnabled' { if ($message.params.enabled) { Push-Projects } }
        'invoke'   {
            if ($message.params.action -eq 'code') {
                Start-Process -FilePath 'code' -ArgumentList "`"$($message.params.item.path)`"" -WindowStyle Hidden
                Send @{ id = $message.id; result = @{} }
            } else {
                Send @{ id = $message.id; error = @{ code = -32602; message = "Unknown action $($message.params.action)" } }
            }
        }
        'shutdown' { Send @{ id = $message.id; result = @{} } }
        'exit'     { exit 0 }
        default    { if ($null -ne $message.id) { Send @{ id = $message.id; error = @{ code = -32601; message = 'Method not found' } } } }
    }
}
