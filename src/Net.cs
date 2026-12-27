using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace ParalivesOnline
{
    public enum Msg : byte { Hello, World, Ready, Snapshot, Order, Cancel, Dropped, Data, Edit, Item, ItemGone, Lot, Trade, Package, Notify, Outcome, Card, Inject, Speed, Loaded, Proxy, Welcome, Birth, Check, Report, Pick, Picked, View, Travel, Who, Chat }

    public interface IPipe
    {
        int Backlog { get; }
        void Send(byte type, byte[] body);
        void Close();
    }

    // One connected machine. Everything the game does with messages happens on the main thread, through Inbox.
    public class Peer
    {
        public const int MaxFrame = 512 * 1024 * 1024;         // a whole save
        public const int MaxClientFrame = 32 * 1024 * 1024;    // a house or a family of characters

        public readonly ConcurrentQueue<(Msg type, byte[] body)> Inbox = new ConcurrentQueue<(Msg, byte[])>();
        public string Name = "player";
        public bool FromSteam => !(_pipe is TcpPipe);   // then Name is verified, not an address
        public string Nick;
        public ulong Looking;   // the Para this player has selected
        private readonly IPipe _pipe;
        private int _closed;

        // Host side bookkeeping, main thread only.
        public ulong Household;
        public bool Ready;
        public UnityEngine.Vector3? View;   // where this player is looking, null in the town map
        public int StoryDay, MailDay;
        public System.Action<List<ulong>> Picking;   // waiting for this player to choose characters
        public List<ulong> Selected = new List<ulong>();
        public List<AssetLot> Lots = new List<AssetLot>();
        public List<ulong> LotGuids = new List<ulong>();
        public HashSet<ulong> Known = new HashSet<ulong>();
        public readonly List<(ulong lot, int id)> GoneItems = new List<(ulong, int)>();
        public Dictionary<(ulong lot, int id), int> SentItems = new Dictionary<(ulong, int), int>();
        public readonly Dictionary<(Kind, ulong), Dictionary<string, string>> SentData = new Dictionary<(Kind, ulong), Dictionary<string, string>>();
        public readonly Dictionary<ulong, string> SentQueues = new Dictionary<ulong, string>();

        public Peer(IPipe pipe) { _pipe = pipe; }

        public static Peer OverTcp(TcpClient tcp, bool remoteIsClient)
        {
            var pipe = new TcpPipe(tcp, remoteIsClient ? MaxClientFrame : MaxFrame);
            var peer = new Peer(pipe) { Name = (tcp.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() };
            pipe.Start(peer);
            return peer;
        }

        public int Backlog => _pipe.Backlog;

        public static long BytesSent;

        public void Send(Msg type, byte[] body) { if (_closed != 0) return; BytesSent += body.Length; _pipe.Send((byte)type, body); }

        public void Send(Msg type, Action<BinaryWriter> write)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            write(w);
            w.Flush();
            Send(type, type == Msg.Snapshot ? Wire.Pack(ms.ToArray()) : ms.ToArray());
        }

        // Changes to the world while this player is still receiving or loading it. Null until their copy is taken.
        public List<(Msg, byte[])> Held;
        public bool HasWorld;

        public void SendChange(Msg type, Action<BinaryWriter> write)
        {
            if (HasWorld) { Send(type, write); return; }
            if (Held == null) return;   // the copy will already include it
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            write(w);
            w.Flush();
            Held.Add((type, ms.ToArray()));
        }

        public void SendWorld(byte[] world)
        {
            Send(Msg.World, world);
            HasWorld = true;
            foreach (var (type, body) in Held) Send(type, body);
            Held.Clear();
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            _pipe.Close();
            Inbox.Enqueue((Msg.Dropped, new byte[0]));
        }

        public bool Closed => _closed != 0;
    }

    // Length-prefixed frames over TCP, for the local network and for tests on one PC.
    public class TcpPipe : IPipe
    {
        private readonly BlockingCollection<(byte, byte[])> _outbox = new BlockingCollection<(byte, byte[])>();
        private readonly TcpClient _tcp;
        private readonly int _maxIn;
        private Peer _peer;

        public TcpPipe(TcpClient tcp, int maxIn) { _tcp = tcp; _tcp.NoDelay = true; _maxIn = maxIn; }

        public void Start(Peer peer)
        {
            _peer = peer;
            new Thread(ReadLoop) { IsBackground = true }.Start();
            new Thread(WriteLoop) { IsBackground = true }.Start();
        }

        public int Backlog => _outbox.Count;
        public void Send(byte type, byte[] body) => _outbox.Add((type, body));

        public void Close()
        {
            _outbox.Add((0, null));   // unblocks the writer
            _tcp.Close();
        }

        private void ReadLoop()
        {
            try
            {
                using var r = new BinaryReader(_tcp.GetStream());
                while (true)
                {
                    int len = r.ReadInt32();
                    if (len < 0 || len > _maxIn) throw new InvalidDataException("frame size " + len);
                    var type = (Msg)r.ReadByte();
                    byte[] body = r.ReadBytes(len);
                    if (body.Length != len) throw new EndOfStreamException();
                    _peer.Inbox.Enqueue((type, body));
                }
            }
            catch (Exception e)
            {
                if (!_peer.Closed) Plugin.Log.LogWarning("connection lost: " + e.Message);
                _peer.Close();
            }
        }

        private void WriteLoop()
        {
            try
            {
                using var w = new BinaryWriter(_tcp.GetStream());
                while (!_peer.Closed)
                {
                    var (type, body) = _outbox.Take();
                    if (body == null) return;
                    w.Write(body.Length);
                    w.Write(type);
                    w.Write(body);
                    w.Flush();
                }
            }
            catch (Exception)
            {
                _peer.Close();
            }
        }
    }
}
