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
        readonly bool[] here = new bool[2];
        readonly byte[] options = new byte[2];
        readonly NetworkConnectionToClient[] phones = new NetworkConnectionToClient[2];
        float firstAt = -1f;
        bool reported, stopped;
        int kind;
        string KindName => kind == OnlineMatch.Dots ? "Dots" : kind == OnlineMatch.Soccer ? "Soccer" : kind == OnlineMatch.Bubble ? "Bubble" : "Bomb";

        public void ServerSetUp(int kind)
        {
            this.kind = kind;
            MatchFlow.Begin(KindName, "game scene open, waiting for both phones");
        }

        static string PlayerOf(int seat)
        {
            var ngm = NetworkGameManager.Instance;
            var data = ngm == null ? null : seat == 0 ? ngm.creatorData : ngm.joinerData;
            return data != null ? data.playerId : null;
        }

        /// <summary>0 the creator, 1 the joiner, -1 not known (yet).</summary>
        static int SeatOf(NetworkConnectionToClient conn)
        {
            var ngm = NetworkGameManager.Instance;
            if (conn == null || ngm == null) return -1;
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
            if (match == null) { options[seat] = option; yield break; }
            match.Joined(seat);
            SendMatch(seat);
            if (match.over) TargetOver(conn, match.winner, match.score[0], match.score[1], match.why);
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
            match = OnlineMatch.Make(kind, seed, options[0], options[1]);
            match.said = e => RpcSaid(match.log.Count - 1, match.clock, e);
            MatchFlow.Log(KindName, $"match starts, seed {seed}");
            for (int s = 0; s < 2; s++) SendMatch(s);
        }

        void Over()
        {
            if (reported) return;
            reported = stopped = true;
            // A tournament match needs one winner: a level one goes to the creator (seat 0), as in the other games.
            if (match.winner < 0 && TournamentSeats.Active) match.winner = 0;
            string scores = $"{match.score[0]} : {match.score[1]}", winner = match.winner < 0 ? "draw" : PlayerOf(match.winner);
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
