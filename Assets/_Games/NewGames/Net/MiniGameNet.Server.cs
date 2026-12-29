using System;
using Mirror;
using UnityEngine;

namespace GamesPanda.MiniGames
{
    /// <summary>
    /// The server's half of <see cref="MiniGameNet"/>: starts the match once both phones have their scene, runs it, holds it
    /// while a player is away and reports the result. Leaving and staying away are settled by the shared code
    /// (NetworkGameManager), as for every other 2-player game; this only stops then.
    /// </summary>
    public partial class MiniGameNet
    {
        // A phone that never says it is ready: the other one must not wait for good.
        const float LongestLoading = 120f;

        OnlineMatch match;
        // More than 2 seats (MatchSeats): the match starts with whoever is there after this, and a seat that dropped is kept so long.
        const float LongestJoining = 45f, SeatKept = 30f;
        bool[] here = new bool[2];
        readonly byte[] options = new byte[2];
        NetworkConnectionToClient[] phones = new NetworkConnectionToClient[2];
        int[] drops;
        float[] awaySince;      // -1: the seat is here
        int Seats => phones.Length;
        bool Many => table != null;
        float firstAt = -1f;
        bool reported, stopped;
        int kind;
        static readonly string[] Names = { "Dots", "Soccer", "Bubble", "Bomb", "Clash", "Rummy", "Gem", "Tank" };      // OnlineMatch's kinds
        string KindName => Names[kind];

        public void ServerSetUp(int kind)
        {
            this.kind = kind;
            if (MatchSeats.Active && OnlineMatch.Secret(kind))
            {
                var t = MatchSeats.Current;
                here = new bool[t.Count]; phones = new NetworkConnectionToClient[t.Count]; drops = new int[t.Count]; awaySince = new float[t.Count];
                table = new TableSeat[t.Count];
                for (int s = 0; s < t.Count; s++) { awaySince[s] = -1; table[s] = new TableSeat { id = t.IdOf(s), name = t.NameOf(s), here = t.IsConnected(s) }; }
                MatchFlow.Log(KindName, $"{t.Count}-player table");
            }
            MultiSeatTable.Register(this);
            MatchFlow.Begin(KindName, "game scene open, waiting for the phones");
        }

        static string PlayerOf(int seat)
        {
            if (MatchSeats.Active) return MatchSeats.Current.IdOf(seat);
            var ngm = NetworkGameManager.Instance;
            var data = ngm == null ? null : seat == 0 ? ngm.creatorData : ngm.joinerData;
            return data != null ? data.playerId : null;
        }

        /// <summary>0 the creator, 1 the joiner, -1 not known (yet).</summary>
        static int SeatOf(NetworkConnectionToClient conn)
        {
            var ngm = NetworkGameManager.Instance;
            if (conn == null || ngm == null) return -1;
            if (MatchSeats.Active) return MatchSeats.Current.SeatOfConnection(conn.connectionId);
            if (ngm.CreatorRef != null && ngm.CreatorRef.connectionId == conn.connectionId) return 0;
            if (ngm.JoinerRef != null && ngm.JoinerRef.connectionId == conn.connectionId) return 1;
            return -1;
        }

        partial void ServerJoin(NetworkConnectionToClient sender, byte option) => StartCoroutine(JoinWhenKnown(sender, option));

        // The player data of a phone that comes back can arrive after its scene is ready.
        System.Collections.IEnumerator JoinWhenKnown(NetworkConnectionToClient conn, byte option)
        {
            for (float t = 0; SeatOf(conn) < 0 && t < 20f; t += .1f) yield return new WaitForSecondsRealtime(.1f);
            int seat = SeatOf(conn);
            if (seat < 0) { Debug.LogWarning($"[{KindName}] connection {conn?.connectionId} joined without a seat"); yield break; }
            phones[seat] = conn;
            if (firstAt < 0) firstAt = Time.realtimeSinceStartup;
            if (!here[seat]) MatchFlow.Log(KindName, $"seat {seat} ({MatchFlow.Who(PlayerOf(seat))}) is ready");
            here[seat] = true;
            if (Many) ShowTable();
            if (match == null) { if (seat < 2) options[seat] = option; yield break; }
            match.Joined(seat);
            SendMatch(seat);
            if (match.over) TargetOver(conn, match.winner, match.score[0], match.score[1], match.why);
        }

        // ── more than 2 seats: a player who is away is played for by the clock, one who is gone is out, the others play on ──
        void ShowTable()
        {
            for (int s = 0; s < Seats; s++) { string name = MatchSeats.Current.NameOf(s); if (!string.IsNullOrEmpty(name)) table[s].name = name; }
            RpcTable(PackTable(table));
        }

        partial void ServerSeatHere(int seat)
        {
            if (!Many || seat < 0 || seat >= Seats) return;
            table[seat].here = true;
            if (awaySince[seat] >= 0) MatchFlow.Log(KindName, $"{MatchFlow.Who(PlayerOf(seat))} is back");
            awaySince[seat] = -1;
            ShowTable();
        }

        partial void ServerSeatAway(int seat)
        {
            if (!Many || stopped || seat < 0 || seat >= Seats || table[seat].state != TableSeat.Playing || awaySince[seat] >= 0) return;
            table[seat].here = false;
            awaySince[seat] = Time.realtimeSinceStartup;
            if (match != null && ++drops[seat] >= LudoNetworkManager.SeatDisconnectLimit) { ServerSeatOut(seat, TableSeat.Kicked, $"disconnection {drops[seat]}: too many"); return; }
            MatchFlow.Log(KindName, $"{MatchFlow.Who(PlayerOf(seat))} dropped, the seat is kept for {SeatKept:0} s");
            ShowTable();
        }

        partial void ServerSeatOut(int seat, byte state, string why)
        {
            if (!Many || stopped || seat < 0 || seat >= Seats || table[seat].state != TableSeat.Playing) return;
            table[seat].state = state;
            table[seat].here = false;
            awaySince[seat] = -1;
            MatchFlow.Log(KindName, $"{MatchFlow.Who(PlayerOf(seat))} is out: {why}");
            ShowTable();
            if (match != null && !match.over) match.Left(seat);
        }

        void RunMany()
        {
            float now = Time.realtimeSinceStartup;
            if (match == null)
            {
                int ready = 0, playing = 0;
                for (int s = 0; s < Seats; s++) { if (table[s].state != TableSeat.Playing) continue; playing++; if (here[s]) ready++; }
                bool all = ready == playing && playing >= 2, late = firstAt > 0 && now - firstAt > LongestJoining && ready >= 2;
                if (!all && !late) return;
                Begin();
                for (int s = 0; s < Seats && !match.over; s++)
                    if (table[s].state != TableSeat.Playing) match.Left(s);         // left before the start
                    else if (!here[s]) ServerSeatOut(s, TableSeat.Abandoned, "never came");
                return;
            }
            for (int s = 0; s < Seats; s++) if (awaySince[s] >= 0 && now - awaySince[s] > SeatKept) ServerSeatOut(s, TableSeat.Abandoned, $"did not come back within {SeatKept:0} s");
            match.Advance(Mathf.Min(Time.unscaledDeltaTime, .25f));
            if (MatchLifetime.SecondsLeft <= 0) match.TimeUp();
            if (match.over) Over();
        }

        void SendMatch(int seat)
        {
            if (phones[seat] == null || !phones[seat].isReady) return;
            TargetJoined(phones[seat], MiniGameNet.Pack(match, seat, options[0], options[1]), match.clock, match.TurnLeft);
        }

        partial void ServerInput(NetworkConnectionToClient sender, byte[] data)
        {
            if (match == null || stopped || held) return;
            match.Input(SeatOf(sender), data);
        }

        partial void ServerClaim(NetworkConnectionToClient sender, string playerId)
        {
            string claimed = PlayerId.Normalize(playerId);
            if (claimed.Length == 0) return;
            ClaimedWinGuard.Accept(claimed, KindName, "opponent disconnected", () =>
                NetworkGameManager.Instance.SetDisconnectWinner(claimed, null, NetworkGameManager.DISCONNECT_WIN_ABANDONED));
        }

        void Update()
        {
            if (!isServer || stopped) return;
            var ngm = NetworkGameManager.Instance;
            if (ngm == null) return;
            if (ngm.ServerMatchAlreadySettled || ngm.ServerDisconnectWinnerId != null)
            {
                stopped = true;
                MatchFlow.Log(KindName, "the match has a result (a player left or stayed away) - the game stops");
                return;
            }
            if (Many) { RunMany(); return; }
            if (match == null)
            {
                bool late = firstAt > 0 && Time.realtimeSinceStartup - firstAt > LongestLoading;
                if (here[0] && here[1] || late && ngm.currentPlayerCount >= 2) Begin();
                return;
            }
            bool away = ngm.IsPaused || ngm.currentPlayerCount < 2 || AwayClock.Running;
            if (away != held)
            {
                held = away;
                MatchFlow.Log(KindName, away ? $"held at {match.clock:0.0} s: a player is away" : "goes on");
            }
            if (!held) match.Advance(Mathf.Min(Time.unscaledDeltaTime, .25f));
            if (MatchLifetime.SecondsLeft <= 0) match.TimeUp();
            if (match.over) Over();
        }

        void Begin()
        {
            int seed = new System.Random().Next(1, int.MaxValue);
            match = OnlineMatch.Make(kind, seed, options[0], options[1], Seats);
            match.said = e => RpcSaid(match.log.Count - 1, match.clock, e);
            // A card game: every phone hears only what its own seat may know.
            if (match is OnlineCards cards) cards.told = (seat, e) => { if (phones[seat] != null && phones[seat].isReady) TargetSaid(phones[seat], match.log.Count - 1, match.clock, e); };
            MatchFlow.Log(KindName, $"match starts, seed {seed}");
            for (int s = 0; s < Seats; s++) SendMatch(s);
        }

        void Over()
        {
            if (reported) return;
            reported = stopped = true;
            // A tournament match needs one winner: a level one goes to the creator (seat 0), as in the other games.
            if (match.winner < 0 && TournamentSeats.Active) match.winner = 0;
            string scores = string.Join(" : ", match.score), winner = match.winner < 0 ? "draw" : PlayerOf(match.winner);
            RpcOver(match.winner, match.score[0], match.score[1], match.why);
            MatchFlow.SendResult(winner, match.why, scores);
            Debug.Log($"[{KindName}][Result] {winner} ({match.why}, {scores})");
            var api = ApiAndRoomManager._instance;
            if (api == null) { Debug.LogError($"[{KindName}][Result] no ApiAndRoomManager: nothing was reported"); return; }
            if (match.winner < 0) api.DrawChallenge(NetworkGameManager.Instance.transactionId);
            else api.WinnerLossChallenge(winner);
        }
    }
}
