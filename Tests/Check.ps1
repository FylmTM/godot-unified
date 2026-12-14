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

function Test-UnifiedTrace([string]$project, [string[]]$expected) {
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
    # Two local runs can agree on the same platform-specific result.
    foreach ($digest in $expected) {
        if (!($normal -cmatch "\b$digest\b")) {
            throw "$project disagrees with reference digest $digest. Check the first changed workload above."
        }
    }
}

Push-Location "$PSScriptRoot/.."
try {
    Invoke-UnifiedDotnet build -c Release -warnaserror --verbosity quiet
    Invoke-UnifiedDotnet build Examples/Beacon/Server -c Release -warnaserror --verbosity quiet
    Test-UnifiedTrace Tests/Toy b356a6d11fd5b465
    Test-UnifiedTrace Examples/Beacon/Server '7bae2a058fe474f9'
    $games = [ordered]@{
        Minimal = '^Shard Race passed\.'
        Drift = '^Drift passed\.'
        Deckbuilder = '^Emberwatch passed\.'
        Horde = '^Chase passed\.'
        Beacon = '^Beacon tick=\d+ .*digest=[0-9a-f]{16}'
    }
    if ($Physics) {
        Invoke-UnifiedDotnet build Tests/Physics -c Release -warnaserror --verbosity quiet
        Invoke-UnifiedDotnet build Examples/Playground/Server -c Release -warnaserror --verbosity quiet
        Test-UnifiedTrace Tests/Physics @(
            '2f35e2b2c0274245', '7628e7e2788ea492' # level and its replay
            '1f9c635609bccbc7', '81bf1ba6c89c8076' # fast and slow stair replays
            '60cfed531abe8dd3' # character
            '24fd57ba88387b1c' # dynamic hull
            'ff1c4304ae881932' # moving platform
            'cb33a17e5782c553' # articulation
            'ab685b13eaf7bb96', '39d386ba08210c9a' # mixed events and state
            '7022a755fd1e3ca1' # room
        )
        $games.Playground = '^Playground controls passed\.'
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
