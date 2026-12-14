using System.Net;
using System.Net.Sockets;
using Unified;
using Unified.Net;
using static Unified.Tests.Assertions;

namespace Toy;

internal static partial class NetworkChecks {
    private static void ImpairedRoom() {
        static Match<Inventory, Tap> Loaded() => new([First, Second], frame => {
            ref var bag = ref frame.State;
            bag.Items = frame.CreateTable<Loot>(4096);
            var items = frame.Edit(bag.Items);
            for (int i = 0; i < 3000; i++) {
                bag.Last = items.Add(new Loot(First, i, new Fix2(i, -i)));
            }
        }, frame => {
            ref var bag = ref frame.State;
            bag.Draw += frame.Input(First).Power;
            frame.Emit((int)bag.Draw);
        });

        const RoomTransport udp = RoomTransport.Datagram;
        using var host = Loaded();
        using var server = new LocalServer<Tap>(host.Session, Rules, options: new() { MinimumPlayers = 1, Transport = udp, LateInput = Timeout.InfiniteTimeSpan });
        using var route = new ImpairedLink(server.Port);
        using var game = Loaded();
        using var client = new LocalClient<Tap>(game.Session, Rules, transport: udp) { Entry = new Tap(3) };
        client.Connect(route.Port);
        int awards = 0;
        game.Session.Events<int>().Confirmed += _ => awards++;
        void Pump() {
            route.Pump();
            server.Pump();
            server.Step();
            client.Pump();
            Thread.Sleep(1);
        }
        Until(() => client.Connected, Pump);
        const int ticks = 65;
        Until(() => game.Session.Verified.Tick == ticks, () => {
            if (game.Session.Predicted.Tick < ticks) {
                client.Advance(new Tap(3));
            }
            Pump();
        });
        Check(game.Verified.Draw == 3 * ticks && awards == ticks && route.Reordered && route.Duplicated);
        Check(Digest(game.Session.Verified) == Digest(host.Session.Verified));

        // Resume with a fresh process before the server observes a disconnect. The save spans several UDP windows.
        using var next = Loaded();
        using var nextRoute = new ImpairedLink(server.Port);
        using var resumed = new LocalClient<Tap>(next.Session, Rules, client.Ticket, udp);
        resumed.Connect(nextRoute.Port);
        next.Session.Events<int>().Confirmed += _ => awards++;
        void Resume() {
            nextRoute.Pump();
            server.Pump();
            server.Step();
            resumed.Pump();
            Thread.Sleep(1);
        }
        Until(() => resumed.Connected, Resume);
        Check(server.Connected == 1 && resumed.Player == First && awards == ticks);
        Check(Digest(next.Session.Verified) == Digest(host.Session.Verified));
        route.RepeatHello();
        Check(resumed.Advance(new Tap(1)));
        Until(() => next.Session.Verified.Tick == ticks + 1, Resume);
        Check(awards == ticks + 1 && next.Verified.Draw == 3 * ticks + 1);
        Until(() => server.Drain(TimeSpan.Zero), Resume);
    }

    private sealed class ImpairedLink : IDisposable {
        private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        private readonly IPEndPoint _server;
        private EndPoint? _player;
        private readonly byte[] _packet = new byte[1500];
        private byte[]? _hello;
        private int _sent;
        internal bool Duplicated { get; private set; }
        internal bool Reordered { get; private set; }
        internal int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;

        internal ImpairedLink(int port) {
            _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            _server = new IPEndPoint(IPAddress.Loopback, port);
        }

        internal void RepeatHello() => _socket.SendTo(_hello!, _server);

        internal void Pump() {
            (byte[] Bytes, EndPoint Destination)? held = null;
            while (_socket.Poll(0, SelectMode.SelectRead)) {
                EndPoint source = new IPEndPoint(IPAddress.Any, 0);
                int length = _socket.ReceiveFrom(_packet, ref source);
                _player ??= source;
                _hello ??= _packet[..length];
                var destination = source.Equals(_server) ? _player : _server;
                if (++_sent == 1 || _sent % 17 == 0) {
                    continue;
                }
                if (_sent % 5 == 0 && held == null) {
                    held = (_packet[..length], destination);
                    continue;
                }
                _socket.SendTo(_packet, length, SocketFlags.None, destination);
                if (_sent % 7 == 0) {
                    _socket.SendTo(_packet, length, SocketFlags.None, destination);
                    Duplicated = true;
                }
                if (held is { } queued) {
                    _socket.SendTo(queued.Bytes, queued.Destination);
                    held = null;
                    Reordered = true;
                }
            }
            if (held is { } last) {
                _socket.SendTo(last.Bytes, last.Destination);
            }
        }

        public void Dispose() => _socket.Dispose();
    }
}
