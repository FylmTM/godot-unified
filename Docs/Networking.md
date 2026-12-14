# Play, correct and replay a match

[Beacon](../Examples/Beacon) uses one simulation project in a Godot game
and a .NET console server. Run from the repository root with .NET 11.
Use the Godot 4.8 .NET console executable for `godot`.

## Try it

```powershell
dotnet run --project Examples/Beacon/Server -c Release -- check
dotnet build Examples/Beacon
godot --path Examples/Beacon
```

Defend the crystal for 45 seconds. Walk with WASD, dash with Space and
press E to burn nearby wisps. Both heroes shoot automatically. Press R to
restart. In solo play the second hero patrols automatically. The 3D models
and animations come from [KayKit Adventurers](../Examples/Beacon/Assets/License.txt).

To play a network match, start the following in three terminals. Choose a
new recording name each run. Create `.out` first if needed. Omit `--bot` to
control the second player too.

```powershell
dotnet run --project Examples/Beacon/Server -c Release -- serve .out/battle.uni
godot --path Examples/Beacon -- --join 32717
godot --path Examples/Beacon -- --join 32717 --bot --drop
```

The room pauses when a player disconnects. The bot disconnects two seconds
in, then rejoins. After a lost connection press R in the same client to
retry. Keep both game instances processing when unfocused. The server
stops when the verified battle ends.

```powershell
dotnet run --project Examples/Beacon/Server -c Release -- replay .out/battle.uni
godot --path Examples/Beacon -- --replay (Resolve-Path .out/battle.uni).Path
```

The server and replay print the last tick and state digest. The game prints
the same information to the console. The server uses `Rules.Standard`.
Changing the [Inspector resource](../Examples/Beacon/View/Encounter.cs)
is useful for solo iteration. The server and all clients must agree on those
rules to play together.

## What the game supplies

1. [Controls](../Examples/Beacon/Simulation/Controls.cs) implements
   `IGameInput<Controls>`. Encode fields explicitly and throw
   `InvalidDataException` on invalid values. A dash is a button press.
   The [predictor](../Examples/Beacon/Simulation/Battle.cs) repeats the
   last heading and clears presses.
2. [Network](../Examples/Beacon/Simulation/Network.cs) identifies the rules,
   tick rate, number of players and input format. Increment the game version
   when a rule, schema or encoding changes. Use [StateHash.Match](State.md#finding-disagreements)
   for games using integer-backed state and components. Games using physics
   need a custom digest. A missing field can hide a disagreement.
3. [The host](../Examples/Beacon/View/Main.cs) owns the clock. Call
   `client.Pump()` to receive and reconcile. Call `client.Advance(input)`
   once per requested tick. Keep pending buttons if it returns false.
   A full prediction window stops advancement until final input arrives.
   Draw the [views](Views.md) separately.
4. [The server](../Examples/Beacon/Server/Program.cs) pumps connections and
   calls `server.Step()` at 64 Hz. Each step needs one input per player.
   The server runs the rules, then sends the inputs, player IDs and state
   digest for the tick. A mismatch stops the client before that tick's
   effects are published. Earlier speculative effects can already be visible.

## Record any session

```csharp
using (var recording = new Recording<Controls>(stream, protocol)) {
    session.Finalized += recording.Append;
    try {
        RunMatch(session);
    } finally {
        session.Finalized -= recording.Append;
    }
}
```

Start at tick zero. Each verified tick contributes one row even if a single
reconciliation finalizes several ticks. The callback borrows the frame and
input span for that call only. Disposal writes the end marker and leaves
the stream open. Play from the beginning with a new session.

```csharp
var playback = new Playback<Controls>(stream, protocol);
while (playback.Step(session)) {
    Inspect(session.Verified);
}
```

Seek a reused stream to zero first. Playback checks the header, tick order,
roster, input encoding, game digest and end marker. The digest checks state.
It cannot detect every possible input edit or authenticate the sender.

## Limits

This is a trusted TCP loopback room. Two to 32 seats start occupied,
assigned in connection order. Reconnection needs the existing client,
session and in-memory ticket. It replays missed rows and resends pending
inputs inside the prediction window. A lost process can leave the room
waiting indefinitely. Recording supports changing membership, while the
room keeps its original roster. Internet transport, matchmaking, admission
control, new players joining mid-game and portable snapshots remain open.

[Network checks](../Tests/Toy/NetworkChecks.cs) cover reconnecting with both
missing and outstanding inputs, rejecting replacement clients, changing
members in a recording, truncated streams and invalid digests. The
[game checks](../Examples/Beacon/Server/Verification.cs) compare every
finalized frame and ordered event against an uninterrupted run.
