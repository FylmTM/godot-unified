# Play, correct and replay a match

[Beacon](../Examples/Beacon) runs the same 64 Hz rules in a Godot game and a
.NET console server. Run from the repository root with .NET 11. Use the
Godot 4.8 .NET console executable for `godot`.

## Play with a friend

Build once with `dotnet build Examples/Beacon`. Run the game to start
solo, then press **F2** or click **Room**. On one PC, keep
`127.0.0.1` and the default port. Select **Host** in one instance and
**Join** in another. A third player can choose **Watch**. On a trusted
LAN enter the host's private IPv4 address in both games. Match the port
and UDP setting. The menu leaves gameplay running with neutral local
controls. Press Escape to return.

After a disconnect, choose **Reconnect** or press R in the same game
to reclaim your seat. If verified progress stops, the game shows a
waiting message. After the match the host can choose **Host again**
and the other player can join the new game. **Start solo** leaves
the current match and starts a fresh game with a companion. During live
play, Join and Watch cannot replace a player. Leaving deliberately drops
your ticket. For a fresh two-player match, restart the host too.

For a scripted game, start two terminals.

```powershell
godot --path Examples/Beacon -- --listen 32717
godot --path Examples/Beacon -- --join 32717 --bot
```

Defend the crystal for 45 seconds. Walk with WASD, dash with Space and
press E to burn nearby wisps. Both heroes shoot automatically. Omit
`--bot` to play the second hero. Use `--watch 32717` in a third process to
spectate. With no arguments the second player is a local companion.

Use matching builds throughout a room. TCP is the default. Add `--udp` to **every** process to try reliable
ordered datagrams. To use a trusted LAN, pass `--host` and the host's LAN
IP to each game, including the listener. The default binds to loopback.
Anyone who can reach the room can request a vacant seat or spectate.
Traffic and bearer tickets are unencrypted. Keep rooms on a trusted network.
There is no matchmaking, account authentication, NAT traversal or host migration.

A listening game runs a second simulation for the referee. Add
`--record <new-file>` to the listener to capture its verified rows. Closing that
game ends the room. To keep it running independently and record a match,
use a dedicated server instead of the listener. Use a new recording path.

```powershell
New-Item -ItemType Directory -Force .out
dotnet run --project Examples/Beacon/Server -c Release -- serve .out/battle.uni 32717 127.0.0.1
godot --path Examples/Beacon -- --join 32717
godot --path Examples/Beacon -- --join 32717 --bot --drop
```

The last command disconnects and reconnects once. R retries a lost
connection in a human-controlled game. To resume after a process restart,
pass the original private `--ticket <guid>` to both launches. Two attempts
on one machine use a monotonic timestamp to reject a delayed older hello.
A ticket is a credential, keep it out of scenes, logs and recordings.

After the match compare the last tick, integrity, defeats and digest with
the server report. The Godot replay also draws the game.
Press **P** to pause or resume, **Left** to rewind one second and
pause, **period** to step while paused, and **R** to restart.

```powershell
dotnet run --project Examples/Beacon/Server -c Release -- replay .out/battle.uni
godot --path Examples/Beacon -- --replay (Resolve-Path .out/battle.uni).Path
```

The server uses `Rules.Standard` by default. To share Inspector edits,
run the game once with `--save-rules <new-json-path>`. Pass the same
`--rules <json-path>` to the server, clients and replays. Use absolute paths.

## What happens to a dash?

1. [Controls](../Examples/Beacon/Simulation/Controls.cs) is a `[GameInput]`:
   Unified generates its encoding, and decoding rejects an out-of-range
   heading or an unknown press. A game's inputs must have a canonical
   encoding of 1–256 bytes. The predictor repeats heading and clears the
   one-shot presses. `new Protocol<Controls>(game, version, tickRate, slots, state: typeof(Battle))`
   fingerprints the game name, version, input format and the fields of the
   state and its table rows, so a changed row refuses an old build even
   when the version string stayed the same. [Network](../Examples/Beacon/Simulation/Network.cs)
   fingerprints the rules and version. Change the version for incompatible
   schema, code or input changes.
2. The host samples only when `client.CanAdvance`. It submits the press for
   `client.InputTick + 1`. Clear it only after `Advance` accepts it. The
   Godot host exposes this as `Accepted`. The client retains that sample
   through retransmission. An action can still fail a gameplay cooldown.
3. The server pumps connections and calls `Step` on its clock. A step
   waits for every connected player's input for at most
   `RoomOptions.LateInput`, 100 ms by default. It then plays the input that
   player's own client would predict, so one slow or loading player never
   pauses the group. Their client accepts the replacement and skips ahead.
   `Replaced` counts these on both ends. When the replaced input arrives,
   its one-shot presses and commands fold into the player's next played
   input, so a pick on a slow connection lands a few ticks late rather than
   never. Commands keep their order and wait while a batch is full. A press
   already held that tick counts once, and two different one-shot values
   take separate ticks. `Carried` counts the folded inputs. A join tick
   plays the entry, so its input is not owed. Use an infinite span to wait
   instead of replacing. A player who goes silent is replaced every
   tick and catches up from the journal if they return.
   `RoomOptions.IdleTimeout` drops a silent connection. UDP waits for a
   measured round trip and deviation before resending and doubles the wait
   while packets go unanswered. Inputs arrive in order, so one lost packet
   delays the inputs behind it until it is resent, and the room replaces
   any that pass `LateInput`.
   When finishing, call `Drain` or pump until `Drained` with a deadline.
   TCP confirms a local write. UDP waits for peer acknowledgements.
4. The server runs the rules. It sends a final row containing member IDs,
   controls and a state digest. The client batches available rows, rolls
   back once to the first changed tick and checks every digest before
   publishing rewards. Spectators only step verified rows.
5. The client first retries a bad prediction from its last verified
   checkpoint. On persistent disagreement it requests one fresh base
   from the referee. A second persistent disagreement ends the connection.
   Inspect `LastMismatch` even after recovery. Clear speculative effects on
   `Resynchronized`. A restored snapshot skips historical rewards.

A client holds up to 16 accepted future inputs beyond the prediction
window when a round trip exceeds it. With a smaller `inputBuffer` the
client stops sampling at that limit, and the room replaces its inputs
once the round trip outlasts the window and `LateInput`. This costs local input latency while keeping the checkpoint
ring small. The server reports queue depth to help the client reduce lag
after a stall. A stalled start accepts at most one prediction window.
The Debug panel shows how many accepted samples still await prediction.

## Seats and recovery

A room has 2–32 slots. By default all must connect. For a changing roster,
initialize the match with empty `PlayerRef` entries and configure the server.

```csharp
var options = new RoomOptions {
    MinimumPlayers = 1,
    OnDisconnect = Disconnected.Leave,
    Transport = RoomTransport.Datagram
};
using var room = new LocalServer<Controls>(match.Session, protocol, port: 32717, options: options);
```

Unclaimed slots get neutral controls. A disconnected member keeps their
identity and seat. With `Disconnected.Leave` the update sees them in
`Left` and, when they return with their ticket, in `Joined` as the same
player, so [kept member data](Gameplay.md#let-players-come-and-go)
comes back. `Disconnected.Continue` keeps them present with neutral
controls, and the default waits. Continuing requires the minimum number of connections.
`room.Release(member)` retires the identity permanently, so the next
occupant gets a new one. Close admission with `room.Open = false` while
allowing existing players to return. `RoomRejectedException.Reason` explains
a failed handshake. The Godot host surfaces it as `DisconnectReason`.

A warm reconnect resends unsent controls and receives missing rows.
A cold join loads a [verified snapshot](State.md) of the whole world,
including entities, tables and physics, into a scratch game, so joining ten
minutes in costs the same as joining after ten seconds. Native pointers
never cross processes. Transfers are checked against the referee's digest
before replacement and are capped at 32 MiB. `RoomOptions.HistoryBytes`
keeps final inputs from the start so a recording can begin mid-match. The
same journal sends a joiner the rows played during a long download, and
replays a world too large to send to a joiner with the same setup, so a
room with large worlds or slow joiners keeps the default.
Check `CanJoin` and `CanWatch` before offering the actions.

## Recording and diagnosis

A dedicated server can use `using var capture = room.Record(stream)` to
reuse the exact rows already encoded for its players. If all rows are
still in memory, recording can start mid-match and include earlier ticks.

For an offline session, subscribe before tick one. The callback borrows the frame and input span for its call.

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

Disposal writes an end marker and leaves the stream open. Seek to zero
before playback. Compare two runs at the same verified tick. A difference
can name a table row and field, for example `Loot#1[0].Value 17 vs 18`.
Hidden native solver differences are reported at the extension level.

```csharp
var playback = new Playback<Controls>(stream, protocol);
while (playback.Step(session)) {
    Inspect(session.Verified);
}
```

For a seekable recording, `playback.Seek(session, 128)` rebuilds tick
128 in a spare session, validates each digest and silently replaces the
displayed state. The next step plays tick 129. Seeking runs from tick
zero, so long recordings take more time. The Godot replay host exposes
`game.Seek(128)` and raises `Resynchronized` to clear effects.

[Recovery checks](../Tests/Toy/NetworkRecovery.cs) exercise a wrong digest,
expired identity, closed admission, cold recovery and buffered rejoin.
[The UDP test](../Tests/Toy/ImpairedRoom.cs) drops, duplicates and reorders
packets through a real loopback socket. It also transfers a snapshot larger
than the packet window. These tests complement cross-machine playtests.
