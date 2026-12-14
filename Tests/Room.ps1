#requires -Version 7.2
# Run after building the Beacon host (Debug) and server (Release).
param([Parameter(Mandatory)][string]$Godot, [switch]$Udp)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/..").Path
$game = Join-Path $root Examples/Beacon
$server = dotnet msbuild "$game/Server" -p:Configuration=Release -getProperty:TargetPath
if ($LASTEXITCODE -or !(Test-Path $server)) { throw "Build the Beacon server in Release first." }
$folder = (New-Item -ItemType Directory -Force "$root/.out/rooms/$([guid]::NewGuid().ToString('N'))").FullName
$rules = Join-Path $folder rules.json
$match = Join-Path $folder match.uni
'{"Duration":256,"SpawnInterval":18,"Integrity":12,"Seed":731}' | Set-Content $rules
$flags = @('--rules', $rules)
if ($Udp) { $flags += '--udp' }
$jobs = [ordered]@{}

function Start-RoomPeer([string]$name, [string]$file, [string[]]$arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new($file)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $info.RedirectStandardError = $true
    foreach ($arg in $arguments) { $info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($info)
    $jobs[$name] = @{ Process = $process; Errors = $process.StandardError.ReadToEndAsync() }
    if ($name -eq 'server') {
        $line = $process.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        if ($line -notmatch 'listening on 127\.0\.0\.1:(\d+)') { throw "Cannot start room. $line" }
        $line | Write-Host
        $matches[1]
    }
    $jobs[$name].Output = $process.StandardOutput.ReadToEndAsync()
}

try {
    $port = Start-RoomPeer server dotnet (@($server, 'serve', $match, '0') + $flags)
    $play = @('--headless', '--audio-driver', 'Dummy', '--path', $game)
    foreach ($peer in 'first', 'second', 'watch') {
        $mode = if ($peer -eq 'watch') { '--watch' } else { '--join' }
        $options = @('--log-file', "$folder/$peer.log", '--', '--bot', $mode, $port) + $flags
        if ($peer -eq 'second') { $options += '--drop' }
        Start-RoomPeer $peer $Godot ($play + $options)
    }

    $expected = $null
    foreach ($name in 'server', 'first', 'second', 'watch', 'replay') {
        if ($name -eq 'replay') { Start-RoomPeer replay dotnet (@($server, 'replay', $match) + $flags) }
        $job = $jobs[$name]
        if (!$job.Process.WaitForExit(20000)) { throw "$name timed out. Check $folder" }
        $log = $job.Output.Result + $job.Errors.Result
        $log | Set-Content "$folder/$name.txt"
        if ($job.Process.ExitCode -or $log -match 'ERROR:' -or $log -notmatch 'tick=256 .*digest=([0-9a-f]{16})') {
            throw "$name failed. $log"
        }
        $digest = $matches[1]
        if ($name -eq 'server') {
            if ($log -notmatch '(?s)2/2 players connected.*1/2 players connected.*2/2 players connected') {
                throw "Missing reconnect. $log"
            }
            $expected = $digest
        }
        if ($expected -ne $digest) { throw "$name disagrees with referee. $log" }
        "$name verified tick 256, digest $digest"
    }
    "Room passed. Replay and logs in $folder"
} finally {
    foreach ($job in $jobs.Values) {
        if (!$job.Process.HasExited) { $job.Process.Kill($true) }
        $job.Process.Dispose()
    }
}
