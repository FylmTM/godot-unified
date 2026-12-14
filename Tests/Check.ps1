#requires -Version 7.2
# Run from any directory. Supply the Godot .NET console path for the game checks.
param([string]$Godot, [switch]$Physics, [switch]$Bench)

$ErrorActionPreference = 'Stop'
$previous = $env:DOTNET_EnableHWIntrinsic
if ($Godot) {
    $Godot = (Get-Command $Godot -CommandType Application).Source
}

function Invoke-UnifiedDotnet {
    & dotnet @args
    if ($LASTEXITCODE) { throw "dotnet $args failed ($LASTEXITCODE)" }
}

function Test-UnifiedTrace([string]$project) {
    $assembly = Invoke-UnifiedDotnet msbuild $project '-p:Configuration=Release' '-getProperty:TargetPath'
    $env:DOTNET_EnableHWIntrinsic = '1'
    $normal = Invoke-UnifiedDotnet $assembly
    $normal
    $env:DOTNET_EnableHWIntrinsic = '0'
    $scalar = Invoke-UnifiedDotnet $assembly
    $env:DOTNET_EnableHWIntrinsic = $previous
    if (($normal -join "`n") -cne ($scalar -join "`n")) {
        $scalar
        throw "$project produced different output with hardware intrinsics disabled"
    }
}

Push-Location "$PSScriptRoot/.."
try {
    Invoke-UnifiedDotnet build -c Release -warnaserror --verbosity quiet
    Invoke-UnifiedDotnet build Examples/Beacon/Server -c Release -warnaserror --verbosity quiet
    Invoke-UnifiedDotnet run --project Tests/Analyzers -c Release --no-build
    Test-UnifiedTrace Tests/Toy
    Test-UnifiedTrace Examples/Beacon/Server
    $games = [ordered]@{
        Minimal = '^Shard Race passed\.'
        Deckbuilder = '^Emberwatch passed\.'
        Horde = '^Chase passed\.'
        Beacon = '^Beacon tick=\d+ .*digest=[0-9a-f]{16}'
    }
    if ($Physics) {
        Invoke-UnifiedDotnet build Tests/Physics -c Release -warnaserror --verbosity quiet
        Invoke-UnifiedDotnet build Examples/Playground/Server -c Release -warnaserror --verbosity quiet
        Test-UnifiedTrace Tests/Physics
        $games.Playground = '^Playground controls passed\.'
        $games.Survivor = '^Survivor checks passed'
    }
    if ($Godot) {
        foreach ($game in $games.Keys) {
            $path = "Examples/$game"
            Invoke-UnifiedDotnet build $path -warnaserror --verbosity quiet
            $log = & $Godot --headless --audio-driver Dummy --path $path -- --check 2>&1
            $log
            if ($LASTEXITCODE -or $log -match 'ERROR:' -or !($log -match $games[$game])) {
                throw "$game failed its headless check"
            }
        }
        & "$PSScriptRoot/Room.ps1" -Godot $Godot
        & "$PSScriptRoot/Room.ps1" -Godot $Godot -Udp
    }
    if ($Bench) {
        Invoke-UnifiedDotnet run --project Tests/Benchmarks -c Release --no-build
        Invoke-UnifiedDotnet run --project Examples/Beacon/Server -c Release --no-build -- bench
        if ($Physics) {
            Invoke-UnifiedDotnet run --project Tests/Physics -c Release --no-build -- --bench
        }
    }
} finally {
    $env:DOTNET_EnableHWIntrinsic = $previous
    Pop-Location
}
