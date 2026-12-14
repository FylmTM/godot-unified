using Unified;
using Unified.Net;

namespace Beacon;

public static class Network {
    public const int Port = 32717;

    public static Protocol<Controls> Protocol(Rules rules) {
        rules.Validate();
        const int version = 1;
        StateHash key = default;
        key.Add(version);
        key.Add(rules.Duration);
        key.Add(rules.Integrity);
        key.Add(rules.SpawnInterval);
        key.Add(rules.Seed);
        return new Protocol<Controls>(key.Value, Battle.Hz, 2, Digest);
    }

    public static ulong Digest(ReadOnlyFrame frame) {
        ref readonly var state = ref frame.State<BattleState>();
        var heroes = frame.Read(state.Heroes);
        var wisps = frame.Read(state.Wisps);
        var bolts = frame.Read(state.Bolts);
        StateHash hash = default;
        hash.Add(frame.Tick);
        hash.Add(state.Integrity);
        hash.Add(state.Defeated);
        hash.Add(state.FinishedAt);
        hash.Add(state.Wave);
        heroes.AppendLayout(ref hash);
        foreach (var id in heroes) {
            ref readonly var hero = ref heroes.Read(id);
            hash.Add(id);
            hash.Add(hero.Player.Id);
            hash.Add(hero.Position.X.Raw);
            hash.Add(hero.Position.Y.Raw);
            hash.Add(hero.Heading.X.Raw);
            hash.Add(hero.Heading.Y.Raw);
            hash.Add(hero.Dash);
            hash.Add(hero.Recovery);
            hash.Add(hero.Pulse);
            hash.Add(hero.Shot);
            hash.Add(hero.Moving ? 1 : 0);
        }
        wisps.AppendLayout(ref hash);
        foreach (var id in wisps) {
            ref readonly var enemy = ref wisps.Read(id);
            hash.Add(id);
            hash.Add(enemy.Position.X.Raw);
            hash.Add(enemy.Position.Y.Raw);
            hash.Add(enemy.Health);
            hash.Add(enemy.Burning);
            hash.Add(enemy.LastHit.Id);
        }
        bolts.AppendLayout(ref hash);
        foreach (var id in bolts) {
            ref readonly var bolt = ref bolts.Read(id);
            hash.Add(id);
            hash.Add(bolt.Position.X.Raw);
            hash.Add(bolt.Position.Y.Raw);
            hash.Add(bolt.Target);
            hash.Add(bolt.Owner.Id);
        }
        return hash.Value;
    }
}
