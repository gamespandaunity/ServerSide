using System;
using System.Collections.Generic;
using System.IO;
using Mirror;
using UnityEngine;

namespace GamesPanda.MiniGames
{
    /// <summary>
    /// The network side of the four new games. The match server spawns one in the game's scene and runs the match
    /// (<see cref="OnlineMatch"/>); a phone sends what its player did and plays the entries the server sends. The same
    /// file is in the app and in the match server (Mirror matches Commands and Rpcs by their full signature): change both
    /// together. What only the server does is in its MiniGameNet.Server.cs.
    /// </summary>
    public partial class MiniGameNet : NetworkBehaviour, IMultiSeatTable
    {
        /// <summary>The match as a phone gets it when it joins, or comes back.</summary>
        public sealed class Joined
        {
            public int kind, seat, seed, option0, option1;
            public float clock, turnLeft;
            public List<byte[]> log = new List<byte[]>();
        }

        /// <summary>A seat of a table of more than 2 (Card Clash, Indian Rummy).</summary>
        public struct TableSeat
        {
            public const byte Playing = 0, Left = 1, Abandoned = 2, Kicked = 3;
            public string id, name;
            public byte state;
            public bool here;
        }

        public static MiniGameNet Live;
        /// <summary>More than 2 seats: who sits where; null in a match of 2.</summary>
        public TableSeat[] table;
        public Action OnTable;

        /// <summary>The match stands still: a player is away.</summary>
        [SyncVar] public bool held;

        // ── the phone ───────────────────────────────────────────────────────────────────────────
        public Action<Joined> OnJoined;
        public Action<byte[], float> OnSaid;            // an entry, and the match clock when it happened
        public Action<int, int, int, string> OnOver;    // winner's seat or -1, both scores, why
        int next = -1;                                  // the entry expected next; -1 before the log is here

        public override void OnStartClient() { Live = this; MultiSeatTable.Register(this); }
        public override void OnStopClient() { if (Live == this) Live = null; }
        void OnDestroy() { if (Live == this) Live = null; MultiSeatTable.Unregister(this); }

        // The shared networking tells the active game what its seats do.
        bool IMultiSeatTable.IsMultiSeat => table != null && table.Length > 2;
        void IMultiSeatTable.ServerSeatConnected(int seat) => ServerSeatHere(seat);
        void IMultiSeatTable.ServerSeatDisconnected(int seat) => ServerSeatAway(seat);
        void IMultiSeatTable.ServerSeatLeft(int seat, string why) => ServerSeatOut(seat, TableSeat.Left, why);

        /// <summary>The scene is ready to play. Also asks for the whole match again.</summary>
        public void Join(byte option)
        {
            next = -1;
#if UNITY_EDITOR
            if (FakeJoin != null) { FakeJoin(option); return; }
#endif
            CmdJoin(option);
        }

        public void Send(params byte[] data)
        {
#if UNITY_EDITOR
            if (FakeSend != null) { FakeSend(data); return; }
#endif
            if (NetworkClient.ready) CmdInput(data);
        }

#if UNITY_EDITOR
        /// <summary>Editor check only: the match runs in the same editor, without a server.</summary>
        public Action<byte> FakeJoin;
        public Action<byte[]> FakeSend;
        public bool Connected => FakeJoin != null || NetworkClient.isConnected;
#else
        public bool Connected => NetworkClient.isConnected;
#endif

        [ClientRpc]
        void RpcSaid(int index, float clock, byte[] entry) => Said(index, clock, entry);

        /// <summary>A card game: what this seat alone may know.</summary>
        [TargetRpc]
        void TargetSaid(NetworkConnectionToClient target, int index, float clock, byte[] entry) => Said(index, clock, entry);

        public void Said(int index, float clock, byte[] entry)
        {
            if (next < 0 || index < next) return;       // before the log, or already in it
            if (index > next) { Debug.LogWarning($"[MiniGameNet] entry {index} came, {next} was expected - asking for the match again"); Join(0); return; }
            next++;
            OnSaid?.Invoke(entry, clock);
        }

        [TargetRpc]
        void TargetJoined(NetworkConnectionToClient target, byte[] what, float clock, float turnLeft) => GotMatch(what, clock, turnLeft);

        public static byte[] Pack(OnlineMatch match, int seat, byte option0, byte option1)
        {
            using (var m = new MemoryStream())
            {
                var w = new BinaryWriter(m);
                bool secret = OnlineMatch.Secret(match.kind);
                w.Write((byte)match.kind); w.Write((byte)seat); w.Write(secret ? 0 : match.seed); w.Write(option0); w.Write(option1);
                w.Write(match.log.Count);
                if (secret) { byte[] now = ((OnlineCards)match).Now(seat); w.Write((ushort)now.Length); w.Write(now); }
                else foreach (byte[] e in match.log) { w.Write((byte)e.Length); w.Write(e); }
                w.Flush();
                return m.ToArray();
            }
        }

        public void GotMatch(byte[] what, float clock, float turnLeft)
        {
            var r = new BinaryReader(new MemoryStream(what));
            var j = new Joined { kind = r.ReadByte(), seat = r.ReadByte(), seed = r.ReadInt32(), option0 = r.ReadByte(), option1 = r.ReadByte(), clock = clock, turnLeft = turnLeft };
            next = r.ReadInt32();
            // A card game sends the table as it is now; the others everything that happened.
            if (OnlineMatch.Secret(j.kind)) j.log.Add(r.ReadBytes(r.ReadUInt16()));
            else for (int n = 0; n < next; n++) j.log.Add(r.ReadBytes(r.ReadByte()));
            OnJoined?.Invoke(j);
        }

        [ClientRpc]
        void RpcTable(byte[] what) => GotTable(what);

        public static byte[] PackTable(TableSeat[] table)
        {
            using (var m = new MemoryStream())
            {
                var w = new BinaryWriter(m);
                w.Write((byte)table.Length);
                foreach (var t in table) { w.Write(t.id ?? ""); w.Write(t.name ?? ""); w.Write(t.state); w.Write(t.here); }
                w.Flush();
                return m.ToArray();
            }
        }

        public void GotTable(byte[] what)
        {
            var r = new BinaryReader(new MemoryStream(what));
            var seats = new TableSeat[r.ReadByte()];
            for (int i = 0; i < seats.Length; i++) seats[i] = new TableSeat { id = r.ReadString(), name = r.ReadString(), state = r.ReadByte(), here = r.ReadBoolean() };
            table = seats;
            OnTable?.Invoke();
        }

        [ClientRpc]
        void RpcOver(int winner, int score0, int score1, string why) => OnOver?.Invoke(winner, score0, score1, why);

        [TargetRpc]
        void TargetOver(NetworkConnectionToClient target, int winner, int score0, int score1, string why) => OnOver?.Invoke(winner, score0, score1, why);

        // ── to the server ───────────────────────────────────────────────────────────────────────
        [Command(requiresAuthority = false)]
        void CmdJoin(byte option, NetworkConnectionToClient sender = null) => ServerJoin(sender, option);

        [Command(requiresAuthority = false)]
        void CmdInput(byte[] data, NetworkConnectionToClient sender = null) => ServerInput(sender, data);

        /// <summary>This phone's waiting panel ran out without a result from the server.</summary>
        [Command(requiresAuthority = false)]
        public void CmdClaimWin(string playerId, NetworkConnectionToClient sender = null) => ServerClaim(sender, playerId);

        partial void ServerSeatHere(int seat);
        partial void ServerSeatAway(int seat);
        partial void ServerSeatOut(int seat, byte state, string why);
        partial void ServerJoin(NetworkConnectionToClient sender, byte option);
        partial void ServerInput(NetworkConnectionToClient sender, byte[] data);
        partial void ServerClaim(NetworkConnectionToClient sender, string playerId);
    }
}
