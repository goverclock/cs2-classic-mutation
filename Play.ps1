param([switch]$ServerOnly)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$steamDir=if ($env:STEAM_DIR) { $env:STEAM_DIR } else {Join-Path ${env:ProgramFiles(x86)} 'Steam'}
$source=if ($env:CS2_GAME_DIR) { $env:CS2_GAME_DIR } else {Join-Path $steamDir 'steamapps\common\Counter-Strike Global Offensive\game'}
if (!(Test-Path (Join-Path $source 'csgo\gameinfo.gi'))) {throw 'Set CS2_GAME_DIR to the CS2 game directory. See README.md.'}
if (!(Test-Path 'framework\addons\counterstrikesharp\api\CounterStrikeSharp.API.dll')) {throw 'Run Setup.ps1 first.'}
$root=Join-Path $PSScriptRoot 'local\game'
if ([IO.Path]::GetPathRoot((Resolve-Path $source).Path) -ne [IO.Path]::GetPathRoot($root)) {
    throw 'Put the repository on the same drive as CS2 to support VPK hard links.'
}
$mod=Join-Path $root 'csgo'
$exe=Join-Path $root 'bin\win64\cs2.exe'
if (!(Test-Path 'Mutation\bin\Release\net10.0\Mutation.dll')) {throw 'Build Mutation first.'}
$running = Get-Process cs2 -ErrorAction SilentlyContinue
function Test-ServerPort([int]$owner=0) {
    foreach ($line in (netstat.exe -ano -p UDP)) {
        if ($line -match '^\s*UDP\s+\S+:27025\s+\S+\s+(\d+)\s*$' -and (!$owner -or [int]$Matches[1] -eq $owner)) {return $true}
    }
    return $false
}
if ($ServerOnly) {
    if (($running | Where-Object { $_.Path -eq $exe }) -or
        (Test-ServerPort)) {
        throw 'Server already running or UDP port 27025 is in use. Check the existing server window.'
    }
} else {
    if (!(Get-Process steam -ErrorAction SilentlyContinue)) {throw 'Please start Steam first.'}
    if ($running) {throw 'Close CS2 before launching Mutation.'}
}
function Sync-GameFiles($from,$to) {
    New-Item -ItemType Directory -Path $to -Force | Out-Null
    foreach ($item in Get-ChildItem -LiteralPath $from) {
        $dest=Join-Path $to $item.Name
        if ($item.PSIsContainer) {
            if ($item.Name -notin @('addons','workshop','save','replays','logs','rpt','_iconcache')) { Sync-GameFiles $item.FullName $dest }
        } elseif ($item.Extension -eq '.vpk') {
            if (Test-Path -LiteralPath $dest) {Remove-Item -LiteralPath $dest}
            New-Item -ItemType HardLink -Path $dest -Target $item.FullName | Out-Null
        } elseif ($item.Extension -notin @('.log','.dem') -and $item.Name -ne 'autoexec.cfg') {
            if (!(Test-Path -LiteralPath $dest) -or (Get-Item -LiteralPath $dest).LastWriteTimeUtc -ne $item.LastWriteTimeUtc) {
                Copy-Item -LiteralPath $item.FullName -Destination $dest -Force
            }
        }
    }
}
Write-Host 'Preparing private Dust II server...'
foreach ($dir in 'bin','core','csgo','csgo_lv','csgo_community_addons') {
    Sync-GameFiles (Join-Path $source $dir) (Join-Path $root $dir)
}
Copy-Item .\framework\* $mod -Recurse -Force
$plugins=Join-Path $mod 'addons\counterstrikesharp\plugins\Mutation'
New-Item -ItemType Directory -Force $plugins | Out-Null
Copy-Item .\Mutation\bin\Release\net10.0\Mutation.dll $plugins -Force
Copy-Item .\mutation.cfg "$mod\cfg" -Force
Set-Content "$mod\cfg\gamemode_casual_server.cfg" 'exec mutation.cfg' -Encoding ASCII
$gi=Join-Path $mod 'gameinfo.gi'
$data=[IO.File]::ReadAllText("$source\csgo\gameinfo.gi")
$edited=$data -replace '(?m)^([ \t]*Game[ \t]+csgo[ \t]*\r?$)',"            Game csgo/addons/metamod`n`$1"
if ($edited -eq $data) {throw 'Cannot locate Game csgo in gameinfo.gi.'}
[IO.File]::WriteAllText($gi,$edited)
Set-Content "$root\bin\win64\steam_appid.txt" '730' -Encoding ASCII
$sessionKey=[guid]::NewGuid().ToString('N').Substring(0,20)
$options=@{}
if ($ServerOnly) { $options.WindowStyle="Hidden" }
$server=Start-Process @options $exe -WorkingDirectory "$root\bin\win64" -ArgumentList "-dedicated -insecure -console -condebug -conclearlog -ip 127.0.0.1 -port 27025 -maxplayers 20 +sv_lan 1 +sv_password $sessionKey +game_type 0 +game_mode 0 +map de_dust2" -PassThru
Write-Host 'Waiting for Dust II...'
for ($i=0;$i -lt 90;$i++) {
    if ($ServerOnly -and $panel) { [Windows.Forms.Application]::DoEvents() }
    Start-Sleep -Seconds 1
    if ($server.HasExited) {throw 'Server exited. Check local\game\csgo\addons\counterstrikesharp\logs.'}
    if (Test-ServerPort $server.Id) {break}
}
if ($i -ge 90) {throw 'Dust II server startup timed out. See local\game\csgo\console.log'}
Start-Sleep -Seconds 4
if ($server.HasExited) {throw 'Server exited before connection.'}
if ($ServerOnly) {
    Write-Host "password $sessionKey; connect 127.0.0.1:27025"
    return
}
Start-Process (Join-Path $steamDir 'steam.exe') -ArgumentList "-applaunch 730 -worldwide -insecure +password $sessionKey +connect 127.0.0.1:27025"
