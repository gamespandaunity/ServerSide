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
    public partial class MiniGameNet : NetworkBehaviour
    {
        /// <summary>The match as a phone gets it when it joins, or comes back.</summary>
        public sealed class Joined
        {
            public int kind, seat, seed, option0, option1;
            public float clock, turnLeft;
            public List<byte[]> log = new List<byte[]>();
        }

        public static MiniGameNet Live;

        /// <summary>The match stands still: a player is away.</summary>
        [SyncVar] public bool held;

        // ── the phone ───────────────────────────────────────────────────────────────────────────
        public Action<Joined> OnJoined;
        public Action<byte[], float> OnSaid;            // an entry, and the match clock when it happened
        public Action<int, int, int, string> OnOver;    // winner's seat or -1, both scores, why
        int next = -1;                                  // the entry expected next; -1 before the log is here

        public override void OnStartClient() { Live = this; }
        public override void OnStopClient() { if (Live == this) Live = null; }
        void OnDestroy() { if (Live == this) Live = null; }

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
                w.Write((byte)match.kind); w.Write((byte)seat); w.Write(match.seed); w.Write(option0); w.Write(option1);
                w.Write(match.log.Count);
                foreach (byte[] e in match.log) { w.Write((byte)e.Length); w.Write(e); }
                w.Flush();
                return m.ToArray();
            }
        }

        public void GotMatch(byte[] what, float clock, float turnLeft)
        {
            var r = new BinaryReader(new MemoryStream(what));
            var j = new Joined { kind = r.ReadByte(), seat = r.ReadByte(), seed = r.ReadInt32(), option0 = r.ReadByte(), option1 = r.ReadByte(), clock = clock, turnLeft = turnLeft };
            for (int n = r.ReadInt32(); n > 0; n--) j.log.Add(r.ReadBytes(r.ReadByte()));
            next = j.log.Count;
            OnJoined?.Invoke(j);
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

        partial void ServerJoin(NetworkConnectionToClient sender, byte option);
        partial void ServerInput(NetworkConnectionToClient sender, byte[] data);
        partial void ServerClaim(NetworkConnectionToClient sender, string playerId);
    }
}
