using Mirror;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace POKER
{
    /// <summary>
    /// Server, 2-player Poker challenge: a player who is away too long has lost the match, and the server remembers it.
    ///
    /// Local test 24 Dec: the waiting player's phone ends the match after its own 30 s countdown, but nothing on the
    /// server knew. The player who came back later was seated in the dead match, waited 30 s alone and was shown
    /// YOU WIN as well. Poker settles per hand, so the 2-player match clock (AwayClock, abandon watch) skips it.
    ///
    /// Only the result is decided here; the money is still the hand's own settlement (/casinos/handle-rounds, once per
    /// round). Not for tournament matches (TournamentChips has its own rule), tables, or an AI seat.
    /// </summary>
    public class PokerAwayWatch : MonoBehaviour
    {
        // The waiting phone counts 30 s from the drop (WaitingPanel), shows its win and closes its connection in the same
        // moment, so its claim of the hand never arrives (local test 24 Dec: the hand's pot was not settled either).
        // The server therefore decides just before that. A phone that claims or goes a little earlier counts too.
        const float ClaimAfterSeconds = 28f;
        const float LimitSeconds = 29.5f;
        const float CheckEvery = 0.25f;
        const float ResendEvery = 2f;
        const int LoserSends = 15;   // the returning phone may still be loading the scene when the first one lands

        static PokerAwayWatch instance;

        static string decidedTx, winnerId, loserId;
        static int decidedHand;
        static bool Decided => winnerId != null;

        // Per seat (0 creator, 1 joiner): since when it is gone / here (-1 = the other state).
        readonly float[] goneSince = { -1f, -1f };
        readonly float[] hereSince = { -1f, -1f };
        float nextCheck, nextSend;
        int loserConnection = -1, loserSends;
        bool winnerTold;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            var go = new GameObject(nameof(PokerAwayWatch));
            DontDestroyOnLoad(go);
            instance = go.AddComponent<PokerAwayWatch>();
        }

        static bool InScope => NetworkServer.active && !TableEnv.IsTable && !MatchSeats.Active && !AiSeat.Active
                               && !TournamentChips.Active && NetworkGameManager.Instance != null;

        static bool InMatch => InScope && MirrorNetwork.hasJoinedGame && SceneManager.GetActiveScene().name == "PokerGameplay";

        static NetworkConnectionToClient Connection(int seat)
        {
            var conn = seat == 0 ? NetworkGameManager.Instance.CreatorRef : NetworkGameManager.Instance.JoinerRef;
            return conn != null && NetworkServer.connections.TryGetValue(conn.connectionId, out var live) && live == conn ? conn : null;
        }

        static string IdOf(int seat)
        {
            var data = seat == 0 ? NetworkGameManager.Instance.creatorData : NetworkGameManager.Instance.joinerData;
            return data != null && !string.IsNullOrEmpty(data.playerId) ? data.playerId : null;
        }

        void Update()
        {
            if (Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + CheckEvery;
            if (!InScope) return;

            if (Decided && NewMatch()) Forget();
            if (Decided) { TellResult(); return; }
            if (!InMatch) { ResetSeats(); return; }

            for (int seat = 0; seat < 2; seat++)
                if (WaiterJustLeft(1 - seat) && Waited(seat) >= ClaimAfterSeconds) { Decide(seat, "was away too long", claimed: false); return; }
            for (int seat = 0; seat < 2; seat++) Track(seat);
            for (int seat = 0; seat < 2; seat++)
                if (HasLost(seat, LimitSeconds)) { Decide(seat, "was away too long", claimed: false); return; }
        }

        void Track(int seat)
        {
            bool here = Connection(seat) != null;
            if (here) { goneSince[seat] = -1f; if (hereSince[seat] < 0f) hereSince[seat] = Time.unscaledTime; }
            else { hereSince[seat] = -1f; if (goneSince[seat] < 0f) goneSince[seat] = Time.unscaledTime; }
        }

        bool WaiterJustLeft(int seat) => hereSince[seat] >= 0f && Connection(seat) == null;

        /// <summary>How long the seat's opponent has been here waiting for it.</summary>
        float Waited(int seat)
        {
            if (IdOf(seat) == null || IdOf(1 - seat) == null || Connection(seat) != null) return 0f;
            return goneSince[seat] < 0f || hereSince[1 - seat] < 0f ? 0f : Time.unscaledTime - Mathf.Max(goneSince[seat], hereSince[1 - seat]);
        }

        /// <summary>The seat is gone and its opponent has waited <paramref name="limit"/> seconds for it, or it announced
        /// leaving (its opponent's phone then ends the match at once). The wait counts only while the opponent is here:
        /// when both dropped, the first one back still gives the other the full time.</summary>
        bool HasLost(int seat, float limit)
        {
            int other = 1 - seat;
            if (IdOf(seat) == null || IdOf(other) == null) return false;
            if (Connection(seat) != null || Connection(other) == null) return false;
            if (PlayerId.Same(NetworkGameManager.Instance.ExplicitLeaverId, IdOf(seat))) return true;
            return Waited(seat) >= limit;
        }

        void Decide(int loserSeat, string why, bool claimed)
        {
            loserId = IdOf(loserSeat);
            winnerId = IdOf(1 - loserSeat);
            decidedTx = NetworkGameManager.Instance.transactionId;
            decidedHand = PokerFlow.Hand;
            loserConnection = -1;
            loserSends = 0;
            winnerTold = false;
            nextSend = Time.unscaledTime + ResendEvery;   // the winner's phone shows its own result first
            Debug.Log($"[PokerAway] match {decidedTx} decided in hand {decidedHand}: {winnerId} wins, {loserId} {why}.");
            MatchFlow.Log("Poker", $"{MatchFlow.Who(loserId)} {why} — {MatchFlow.Who(winnerId)} wins the match");

            // A live hand goes to the player still here, unless this is their phone's own claim of it.
            if (claimed || RoomStateManager.Instance == null || GameManager.Instance == null) return;
            var room = RoomStateManager.Instance.CurrentRoomState;
            if (room != RoomState.STATE.GameIsPlaying && room != RoomState.STATE.ABFirstTurn) return;
            foreach (PlayerInfo p in GameManager.Instance.playersList)
                if (p != null && PlayerId.Same(p.ownerPlayerId, winnerId)) { p.IAmWinner(true); return; }
        }

        /// <summary>Server: a hand win was claimed for <paramref name="claimer"/>. True = ignore it, because the match is
        /// already decided and this is not the winner's last hand.</summary>
        public static bool Refuses(PlayerInfo claimer)
        {
            if (instance == null || claimer == null || !InScope) return false;
            if (!Decided && InMatch)
            {
                // The waiting phone's countdown ended: its claim decides the match.
                for (int seat = 0; seat < 2; seat++)
                    if (PlayerId.Same(claimer.ownerPlayerId, IdOf(1 - seat)) && instance.HasLost(seat, ClaimAfterSeconds))
                    {
                        instance.Decide(seat, "did not come back", claimed: true);
                        break;
                    }
            }
            if (!Decided) return false;
            if (PlayerId.Same(claimer.ownerPlayerId, winnerId) && PokerFlow.Hand == decidedHand) return false;
            Debug.Log($"[PokerAway] win claim of {claimer.ownerPlayerId} in hand {PokerFlow.Hand} refused: {winnerId} won the match in hand {decidedHand}.");
            return true;
        }

        void TellResult()
        {
            if (Time.unscaledTime < nextSend) return;
            nextSend = Time.unscaledTime + ResendEvery;
            for (int seat = 0; seat < 2; seat++)
            {
                var conn = Connection(seat);
                if (conn == null || !conn.isReady || conn.identity == null) continue;
                if (PlayerId.Same(IdOf(seat), loserId))
                {
                    if (conn.connectionId != loserConnection)
                    {
                        loserConnection = conn.connectionId;
                        loserSends = 0;
                        Debug.Log($"[PokerAway] {loserId} is back after the match was decided: sending the result (winner {winnerId}).");
                    }
                    if (loserSends++ >= LoserSends) continue;
                }
                else
                {
                    // Does nothing on a phone that already shows its result.
                    if (winnerTold) continue;
                    winnerTold = true;
                }
                NetworkGameManager.Instance.ServerShowRecordedResult(conn, winnerId, NetworkGameManager.DISCONNECT_WIN_ABANDONED);
            }
        }

        /// <summary>The decision belongs to one match: another transaction, or both players meeting again after the server
        /// went back to its start scene, is a new one.</summary>
        static bool NewMatch()
        {
            if (NetworkGameManager.Instance.transactionId != decidedTx) return true;
            return SceneManager.GetActiveScene().name != "PokerGameplay" && Connection(0) != null && Connection(1) != null;
        }

        void Forget()
        {
            Debug.Log($"[PokerAway] new match; the result of {decidedTx} is closed.");
            decidedTx = winnerId = loserId = null;
            ResetSeats();
        }

        void ResetSeats()
        {
            goneSince[0] = goneSince[1] = hereSince[0] = hereSince[1] = -1f;
        }
    }
}
