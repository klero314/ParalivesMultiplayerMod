using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Steamworks;
using Steamworks.Data;

namespace ParalivesOnline
{
    // Play over the internet through Steam's relay: no open ports, and friends join from the Steam overlay.
    public static class Steam
    {
        private const string LobbyKey = "ParalivesOnline";
        private static Listener _listener;
        private static Lobby? _lobby;
        public static bool Available => SteamClient.IsValid && SteamClient.IsLoggedOn;
        public static bool Hosting => _listener != null;

        // Steam limits a message to 512 KB, so frames are cut into pieces: [last?][data].
        public class Pipe : IPipe
        {
            private const int Piece = 256 * 1024;
            private readonly Connection _connection;
            private readonly Action _onClose;
            private readonly MemoryStream _partial = new MemoryStream();
            private readonly ConcurrentQueue<byte[]> _pieces = new ConcurrentQueue<byte[]>();   // waiting for room in Steam's send buffer
            public Peer Peer;

            public Pipe(Connection connection, Action onClose = null) { _connection = connection; _onClose = onClose; }

            public int Backlog => _pieces.Count;

            public void Send(byte type, byte[] body)
            {
                for (int at = 0; at == 0 || at < body.Length + 1; at += Piece)
                {
                    int size = Math.Min(Piece, body.Length + 1 - at);
                    var piece = new byte[size + 1];
                    piece[0] = (byte)(at + size == body.Length + 1 ? 1 : 0);
                    int skip = at == 0 ? 1 : 0;
                    if (at == 0) piece[1] = type;
                    Buffer.BlockCopy(body, at - 1 + skip, piece, 1 + skip, size - skip);
                    _pieces.Enqueue(piece);
                }
                Flush();
            }

            public void Flush()
            {
                while (_pieces.TryPeek(out var piece))
                {
                    var result = _connection.SendMessage(piece);
                    if (result == Steamworks.Result.LimitExceeded) return;   // full, retry next frame
                    _pieces.TryDequeue(out _);
                    if (result != Steamworks.Result.OK) { Peer?.Close(); return; }
                }
            }

            public void Receive(IntPtr data, int size, int max)
            {
                if (size < 1 || _partial.Length + size > max) { Peer.Close(); return; }
                var piece = new byte[size];
                Marshal.Copy(data, piece, 0, size);
                _partial.Write(piece, 1, size - 1);
                if (piece[0] == 0) return;
                byte[] frame = _partial.ToArray();
                _partial.SetLength(0);
                if (frame.Length > 0) Peer.Inbox.Enqueue(((Msg)frame[0], frame.Skip(1).ToArray()));
            }

            public void Close() { _connection.Close(true); _onClose?.Invoke(); }
        }

        private class Listener : SocketManager
        {
            public readonly Dictionary<uint, Pipe> Pipes = new Dictionary<uint, Pipe>();

            public override void OnConnecting(Connection connection, ConnectionInfo info)
            {
                // Only people in the lobby get in, that is, friends of the host.
                bool invited = _lobby.HasValue && _lobby.Value.Members.Any(m => m.Id == info.Identity.SteamId);
                if (invited) connection.Accept(); else connection.Close();
            }

            public override void OnConnected(Connection connection, ConnectionInfo info)
            {
                base.OnConnected(connection, info);
                var pipe = new Pipe(connection, () => Pipes.Remove(connection.Id));
                pipe.Peer = new Peer(pipe) { Name = new Friend(info.Identity.SteamId).Name };
                Pipes[connection.Id] = pipe;
                Session.Instance.Peers.Add(pipe.Peer);
            }

            public override void OnDisconnected(Connection connection, ConnectionInfo info)
            {
                base.OnDisconnected(connection, info);
                if (Pipes.TryGetValue(connection.Id, out var pipe)) pipe.Peer.Close();
            }

            public override void OnMessage(Connection connection, NetIdentity identity, IntPtr data, int size, long messageNum, long recvTime, int channel)
            {
                if (Pipes.TryGetValue(connection.Id, out var pipe)) pipe.Receive(data, size, Peer.MaxClientFrame);
            }
        }

        private class Dialer : ConnectionManager
        {
            public Pipe Pipe;
            public override void OnConnected(ConnectionInfo info)
            {
                base.OnConnected(info);
                Pipe = new Pipe(Connection);
                Pipe.Peer = new Peer(Pipe) { Name = "host" };
                Session.Instance.JoinThrough(Pipe.Peer);
            }
            public override void OnDisconnected(ConnectionInfo info)
            {
                base.OnDisconnected(info);
                if (Pipe != null) Pipe.Peer.Close(); else Session.Instance.Status = "could not reach the host";
            }
            public override void OnMessage(IntPtr data, int size, long messageNum, long recvTime, int channel) => Pipe?.Receive(data, size, Peer.MaxFrame);
        }

        private static Dialer _dialer;
        private static bool _sameHousehold;

        public static async void Host()
        {
            try
            {
                SteamNetworkingUtils.InitRelayNetworkAccess();
                _listener = SteamNetworkingSockets.CreateRelaySocket<Listener>();
                _lobby = await SteamMatchmaking.CreateLobbyAsync(Session.MaxPlayers);
                if (!_lobby.HasValue) { Plugin.Log.LogWarning("Steam lobby not created"); return; }
                if (_listener == null) { _lobby.Value.Leave(); _lobby = null; return; }   // left meanwhile
                _lobby.Value.SetData(LobbyKey, Session.Protocol.ToString());
                _lobby.Value.SetFriendsOnly();
                _lobby.Value.SetJoinable(true);
                Plugin.Log.LogInfo("Steam lobby open");
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        public static void Invite() { if (_lobby.HasValue) SteamFriends.OpenGameInviteOverlay(_lobby.Value.Id); }

        // Steam sends at 256 KB/s unless told otherwise: over a minute for a world.
        // shortcut: fixed 1 MB/s, make it adapt if hosts with less than 10 Mbit/s of upload report cuts while someone joins
        public static void Tune()
        {
            SteamNetworkingUtils.SendRateMin = SteamNetworkingUtils.SendRateMax = 1024 * 1024;
            SteamNetworkingUtils.SendBufferSize = 2 * 1024 * 1024;
        }

        private static bool _listening;
        public static ulong PendingInvite;   // accepted in the overlay, joined when the player picks how to live

        public static void Listen()
        {
            if (_listening || !Available) return;
            _listening = true;
            Tune();
            SteamFriends.OnGameLobbyJoinRequested += (lobby, friend) => PendingInvite = lobby.Id;
            var args = Environment.GetCommandLineArgs();   // started from an invitation: +connect_lobby <id>
            int at = Array.IndexOf(args, "+connect_lobby");
            if (at >= 0 && at + 1 < args.Length && ulong.TryParse(args[at + 1], out ulong id)) PendingInvite = id;
        }

        public static async void JoinInvite(bool sameHousehold)
        {
            try
            {
                Session.Instance.Status = "joining through Steam";
                var lobby = await SteamMatchmaking.JoinLobbyAsync(PendingInvite);
                PendingInvite = 0;
                if (!lobby.HasValue) { Session.Instance.Status = "the lobby is closed"; return; }
                _lobby = lobby;
                if (lobby.Value.GetData(LobbyKey) != Session.Protocol.ToString()) { Session.Instance.Status = "the host has another mod version"; Stop(); return; }
                Connect(lobby.Value.Owner.Id, sameHousehold);
            }
            catch (Exception e) { Plugin.Log.LogError(e); Session.Instance.Status = e.Message; }
        }

        private static void Connect(SteamId host, bool sameHousehold)
        {
            Session.Instance.SameHousehold = sameHousehold;
            _dialer = SteamNetworkingSockets.ConnectRelay<Dialer>(host);
        }

        public static void Update()
        {
            Listen();
            _listener?.Receive(64);
            if (_listener != null) foreach (var p in _listener.Pipes.Values.ToList()) p.Flush();
            _dialer?.Receive(64);
            _dialer?.Pipe?.Flush();
        }

        public static void Stop()
        {
            _lobby?.Leave();
            _lobby = null;
            _listener?.Close();
            _listener = null;
            _dialer?.Close();
            _dialer = null;
        }
    }
}
