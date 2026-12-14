# Drift

Race three laps around Glass Bay. Run `dotnet build Examples/Drift`, then
open the project in Godot 4.8 .NET. Press **Enter** for solo against two
rivals or **Tab** for a couch duel with one rival.

| Local driver | Steer | Hold to drift |
|---|---|---|
| First | A and D | Space |
| Second | Left and Right | Shift |
| Gamepad | Left stick or D-pad | A |

One pad in a duel controls the second driver. Two pads control one each.
**Start** begins solo with one pad or a duel with two. **R** restarts a
local race, **Esc** returns to the local menu and **F1** inspects a Debug
match.

The car accelerates automatically. Steer right toward the infield on
both bends and ease off before the inside rail. Drift through a turn,
then release when the meter says **RELEASE**. Inside lanes charge faster.
Skimming a rail costs speed and charge. The aqua ramps give a full boost.

## Two connections, three drivers

From the repository root, run one command per terminal. Use the Godot
.NET executable for `godot`.

```sh
godot --path Examples/Drift -- --listen 32718
godot --path Examples/Drift -- --join 32718
```

By default the host samples two drivers and the guest one. To switch,
append `--drivers 1` to the host and `--drivers 2` to the guest.
The race starts when all three seats are filled. Spectators can use
`--watch 32718`. Press **R** to reconnect after a dropped connection.
After the race press **R** on the host first, then on the guest.

These commands use loopback and TCP. For a trusted LAN specify the
host's private IP address with `--host` on both machines. To try
datagrams append `--udp` to both. See [Networking](../../Docs/Networking.md)
for connection limits.

## Check a race

```sh
godot --headless --audio-driver Dummy --path Examples/Drift -- --check
```

[Check](Checks/Check.cs) runs the same inputs directly, with delayed steering,
with the pair hosting over TCP and with the pair joining over UDP. It checks
the verified digest against playback of each recording.

For a hands-free run add `--bot` to both commands. Use `--record <new-file>`
on the host or in local play. Local recording skips the menu, so include
`--drivers 2` to record a duel. Play a recording with `--replay <file>`.
Use absolute paths.

[Main](View/Main.cs) maps each player to a controller by its index in
`LocalPlayers`. [Race](Simulation/Race.cs) uses fixed-point distance,
lane and speed. Only [the view](View/Track.cs) bends the road into an oval.
The cars show predicted motion. The lap counters and winner wait for
verification.
