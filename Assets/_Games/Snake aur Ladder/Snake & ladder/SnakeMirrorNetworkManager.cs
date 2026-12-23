using Mirror;
using NetworkManagement;
using Newtonsoft.Json.Linq;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityExtensions;

namespace Snake_Ladder
{
    public class SnakeMirrorNetworkManager : NetworkBehaviour, IMultiSeatTable
    {
        public static SnakeMirrorNetworkManager Instance;

        [Header("Network Player Prefabs")]
        public GameObject player1NetworkPrefab;
        public GameObject player2NetworkPrefab;

        [SyncVar]
        private int currentEnvironmentIndex = -1;
        [SyncVar]
        public int currentTurnPlayerNumber = -1;
        [SyncVar]
        private bool gameInProgress = false;
        [SyncVar]
        private float currentTimer = 0f;

        [SyncVar]
        private bool isTimerRunning = false;

        /// <summary>Seconds a player has to roll: the same as the app's SnakeMirrorNetworkManager.TurnSeconds. Owner 7 Dec
        /// ("snake ma timer 15 second rakhna chaiya"): 15 s (it was 10 here while the app counted 5, so the ring emptied,
        /// jumped back on the server's next sample and ran again - QA 7 Dec: "timer ... jerks to start again").</summary>
        public const float TurnSeconds = 8f;   // owner 11 Dec 10:45 AM (GP-217): 8 s in every Snake & Ladder game; app 857b9afcc
        private float timerDuration = TurnSeconds;
        // Events
        public event System.Action Connected;
        public event System.Action OnRoomJoined;
        public event System.Action<string, bool> PlayerLeft;
        public event System.Action Disconnected;
        public event System.Action<int> FirstTurnPlayer;
        public event System.Action<int> UpdateEnvironment;
        public event System.Action StartGame;

        public bool gameOver = false;
        public bool inGame { get; private set; }

        // Track connected clients using connectionId
        private bool hasGameStarted = false;
        // The hook (QA 29 Oct): a phone that missed every result Rpc still gets the result from this synced state.
        [SyncVar(hook = nameof(OnServerResultDeclared))]
        private bool serverResultDeclared;
        [SyncVar]
        private string serverWinnerId = string.Empty;
        [SyncVar]
        private bool serverResultWasDraw;
        private bool serverMoveInProgress;
        private Coroutine reconnectResultDisplayCoroutine;

        // Track spawned network players
        private GameObject networkPlayer1;
        private GameObject networkPlayer2;
        //public void CmdTimer()
        //{
        //    RpcNotifyTimer();
        //}
        //[ClientRpc]
        //public void RpcNotifyTimer()
        //{
        //    if (GameControllerNew.myPlayerNumber == 0)
        //    {
        //        GameControllerNew.instance.timer = GameControllerNew.instance.TimerDuration;
        //        GameControllerNew.instance.timerRunning = true;
        //        GameControllerNew.instance.Player1TimerImage.fillAmount = 0;
        //        GameControllerNew.instance.Player1TimerImage.gameObject.SetActive(true);
        //    }
        //    else
        //    {
        //        GameControllerNew.instance.timer = GameControllerNew.instance.TimerDuration;
        //        GameControllerNew.instance.timerRunning = true;
        //        GameControllerNew.instance.Player2TimerImage.fillAmount = 0;
        //        GameControllerNew.instance.Player2TimerImage.gameObject.SetActive(true);
        //    }
        //}
        #region Game Timer Syncing
        [Header("UI Timer")]
        // public TextMeshProUGUI countDownGameTimer;

        [Header("Countdown Settings")]
        [SyncVar(hook = nameof(OnTimeChanged))]
        public int remainingTime = 600;

        public int remainingminutes;
        public int remainingseconds;

        private Coroutine countdownCoroutine;

        // 10 minutes for 2 players; a table of 3-4 gets 20 (QA 21 Oct: 10 minutes was too short for 4 players).
        static int MatchSeconds => TestMatchSeconds > 0 ? TestMatchSeconds
                                 : MatchSeats.Active && MatchSeats.Current.Count > 2 ? 20 * 60 : AiSeat.MatchSeconds(10 * 60);

        /// <summary>Local tests only: SnakeMatchSeconds in the container's environment shortens the match clock (to see the
        /// time-over result without playing 10 minutes). Never set by the backend.</summary>
        static int TestMatchSeconds
        {
            get
            {
                try { return int.TryParse(System.Environment.GetEnvironmentVariable("SnakeMatchSeconds"), out int s) ? s : 0; }
                catch (System.Exception) { return 0; }
            }
        }

        // The API stops a match server at its max time (MatchLifetime, 25 minutes by default), result or not. Waiting for the seats and the pauses
        // below come on top of the clock, so it could still be running then (as 4-player Ludo's did, QA 22 Oct: board
        // frozen, no winner reported). The clock ends before that, pauses included.
        /// <summary>Seconds of server life left for the match clock (measured from this server's start).</summary>
        static int LifetimeLeft => TournamentSeats.Active ? Mathf.Max(0, Mathf.FloorToInt(25 * 60 - 120 - Time.realtimeSinceStartup)) : MatchLifetime.SecondsLeft;

        [Server]
        private IEnumerator ServerCountdown()
        {
            // A challenge: the panel's minutes for this game (MatchLifetime.Clock), whatever MatchSeconds says.
            remainingTime = TournamentSeats.Active || TestMatchSeconds > 0 ? Mathf.Min(MatchSeconds, LifetimeLeft) : MatchLifetime.Clock(MatchSeconds);
            Debug.Log("Server Countdown Started." + remainingTime);

            //while (remainingTime > 0)
            //{
            //    if (!NetworkGameManager.Instance.IsPaused)
            //        remainingTime--;

            //    yield return new WaitForSeconds(1f);
            //}
            while (remainingTime > 0)
            {
                // Pause the 5-min game clock whenever a player has dropped — wait until both
                // players are present again before ticking. Without this, the timer keeps
                // draining while one side is in the reconnect window and can end the game
                // even though the disconnected player still has time to come back.
                // ...but never past the server's lifetime: a pause eats into the clock once the end of that is near.
                while ((IsMultiSeatTable
                        ? MatchSeats.Current.ConnectedCount == 0
                        : NetworkGameManager.Instance != null && (NetworkGameManager.Instance.currentPlayerCount < 2
                                                                   || AwayClock.Running))   // tester 26 Nov: held while a player is away
                       && LifetimeLeft > remainingTime)
                {
                    yield return new WaitForSeconds(0.5f);
                }

                remainingTime = Mathf.Min(remainingTime - 1, LifetimeLeft); // SyncVar updates all clients automatically
                yield return new WaitForSeconds(1f);
            }
            // The overall game clock never selects a winner by token position/score.
            // Reaching EndNode is still the only normal win condition.
            RpcTimerDisplayEnded();
            if (IsMultiSeatTable && seatRules != null)
            {
                // N seats (product selection): the token furthest ahead wins; a tie goes to whoever got there first.
                int leader = seatRules.Leader();
                MatchFlow.Log("Snake & Ladder", $"match clock ran out — {FlowWho(leader)} is furthest ahead (square {(leader >= 0 ? seatRules.Square[leader] : 0)})");
                if (leader >= 0) { ServerSubmitWinner(MatchSeats.Current.IdOf(leader)); yield break; }
            }
            else if (!IsMultiSeatTable && GameControllerNew.instance != null)
            {
                // QA 7 Dec ("if the time is over and no one has won. it should rank the players"): 2 players too - the
                // token further ahead wins; the same square is a draw. The phones say why on the result.
                int a = GameControllerNew.instance.PlayerSquare(0), b = GameControllerNew.instance.PlayerSquare(1);
                MatchFlow.Log("Snake & Ladder", $"match clock ran out — {FlowWho(0)} on {a}, {FlowWho(1)} on {b}");
                if (a != b && ServerDeclareWinnerByIndex(a > b ? 0 : 1)) yield break;
                // A knockout needs a winner: a tie goes to the creator (seat 0), as in Ludo. A draw left the staging match
                // of 11 Dec DISPUTED and its final waiting for an admin.
                if (a == b && TournamentSeats.Active)
                {
                    MatchFlow.Log("Snake & Ladder", $"level in a tournament match — {FlowWho(0)} (seat 0) wins the tie");
                    if (ServerDeclareWinnerByIndex(0)) yield break;
                }
            }
            Debug.Log("[SnakeServerResult] Timer ended: server declared a draw.");
            MatchFlow.Log("Snake & Ladder", "match clock ran out — draw");
            ServerDeclareDraw();
        }

        [Server]
        private bool TryResolveConnection(NetworkConnectionToClient connection,
            out string playerId, out int playerIndex)
        {
            playerId = string.Empty;
            playerIndex = -1;
            if (IsMultiSeatTable)
            {
                if (connection == null) return false;
                playerIndex = MatchSeats.Current.SeatOfConnection(connection.connectionId);
                playerId = MatchSeats.Current.IdOf(playerIndex) ?? string.Empty;
                return playerIndex >= 0 && !string.IsNullOrEmpty(playerId);
            }
            NetworkGameManager networkManager = NetworkGameManager.Instance;
            if (networkManager == null || connection == null ||
                networkManager.creatorData == null || networkManager.joinerData == null)
            {
                Debug.LogWarning("[SnakeServerResult] Player mapping failed: manager, connection, or player data is missing.");
                return false;
            }

            if (networkManager.CreatorRef != null &&
                connection.connectionId == networkManager.CreatorRef.connectionId)
            {
                playerId = networkManager.creatorData.playerId;
                playerIndex = 0;
            }
            else if (networkManager.JoinerRef != null &&
                     connection.connectionId == networkManager.JoinerRef.connectionId)
            {
                playerId = networkManager.joinerData.playerId;
                playerIndex = 1;
            }
            else
            {
                Debug.LogWarning($"[SnakeServerResult] Unregistered connection rejected: {connection.connectionId}.");
                return false;
            }

            return !string.IsNullOrEmpty(playerId);
        }

        [Server]
        private bool TryResolvePlayerIndex(string playerId, out int playerIndex)
        {
            playerIndex = -1;
            if (IsMultiSeatTable)
            {
                playerIndex = MatchSeats.Current.SeatOf(playerId);
                return playerIndex >= 0;
            }
            NetworkGameManager networkManager = NetworkGameManager.Instance;
            if (networkManager == null || networkManager.creatorData == null || networkManager.joinerData == null)
                return false;

            if (playerId == networkManager.creatorData.playerId)
                playerIndex = 0;
            else if (playerId == networkManager.joinerData.playerId)
                playerIndex = 1;

            return playerIndex >= 0;
        }

        [Server]
        public bool ServerDeclareBoardWinner(string playerId)
        {
            if (serverResultDeclared || !hasGameStarted || !gameInProgress ||
                !TryResolvePlayerIndex(playerId, out int playerIndex) ||
                GameControllerNew.instance == null)
                return false;

            Node playerNode = IsMultiSeatTable
                ? GameControllerNew.instance.SeatNode(playerIndex)
                : playerIndex == 0
                    ? GameControllerNew.instance.CurrentNodePlayer1
                    : GameControllerNew.instance.CurrentNodePlayer2;
            if (playerNode == null || playerNode != GameControllerNew.instance.EndNode)
            {
                Debug.LogWarning($"[SnakeServerResult] Finish rejected for player={playerId}: server board is not at EndNode.");
                MatchFlow.Log("Snake & Ladder", $"finish claim from {MatchFlow.Who(playerId)} rejected — not on 100 (at {(playerNode != null ? playerNode.name : "?")})");
                MatchFlow.Flag("Snake & Ladder", playerId, "false_win_claim", $"claimed reaching 100 while on {(playerNode != null ? playerNode.name : "?")}");
                return false;
            }

            // QA 8 Dec (4 players: no result when a player reached 100, then the table stuck): on 3-4 seats the index is the
            // seat, not creator (0) / joiner (1). Seats 2-3 got an empty winner and the result was refused.
            if (IsMultiSeatTable) return ServerSubmitWinner(MatchSeats.Current.IdOf(playerIndex));
            return ServerDeclareWinnerByIndex(playerIndex);
        }

        [Server]
        private bool ServerDeclareWinnerByIndex(int winnerIndex)
        {
            NetworkGameManager networkManager = NetworkGameManager.Instance;
            if (networkManager == null || networkManager.creatorData == null || networkManager.joinerData == null)
                return false;

            string winnerId = winnerIndex == 0
                ? networkManager.creatorData.playerId
                : winnerIndex == 1 ? networkManager.joinerData.playerId : string.Empty;
            return ServerSubmitWinner(winnerId);
        }

        [Server]
        private bool ServerSubmitWinner(string winnerId)
        {
            ServerAdoptSharedDisconnectResult();
            if (serverResultDeclared)
                return false;
            if (ApiAndRoomManager._instance == null || NetworkGameManager.Instance == null)
            {
                Debug.LogError("[SnakeServerResult] Required server manager is missing.");
                return false;
            }
            if (string.IsNullOrEmpty(winnerId) || string.IsNullOrEmpty(NetworkGameManager.Instance.transactionId))
            {
                Debug.LogError("[SnakeServerResult] Winner ID or transaction ID is empty; result was not submitted.");
                return false;
            }

            serverWinnerId = winnerId;
            serverResultWasDraw = false;
            serverResultDeclared = true;
            serverMoveInProgress = false;
            gameOver = true;
            gameInProgress = false;
            ServerStopTimerCompletely();
            if (countdownCoroutine != null)
            {
                StopCoroutine(countdownCoroutine);
                countdownCoroutine = null;
            }

            Debug.Log($"[SnakeServerResult] Server decided winner={winnerId}.");
            MatchFlow.SendResult(winnerId, FlowWinReason(winnerId));
            ApiAndRoomManager._instance.winLoseChallengeId = NetworkGameManager.Instance.transactionId;
            ApiAndRoomManager._instance.WinnerLossChallenge(winnerId);
            RpcShowServerWinner(winnerId);
            ScheduleServerCleanup();
            return true;
        }

        [Server]
        private bool ServerSubmitDisconnectWinner(int winnerIndex)
        {
            NetworkGameManager networkManager = NetworkGameManager.Instance;
            if (serverResultDeclared || networkManager == null || ApiAndRoomManager._instance == null ||
                networkManager.creatorData == null || networkManager.joinerData == null)
                return false;

            string winnerId = winnerIndex == 0
                ? networkManager.creatorData.playerId
                : winnerIndex == 1 ? networkManager.joinerData.playerId : string.Empty;
            if (string.IsNullOrEmpty(winnerId) || string.IsNullOrEmpty(networkManager.transactionId))
            {
                Debug.LogError("[SnakeServerResult] Disconnect winner or transaction ID is missing.");
                return false;
            }

            serverWinnerId = winnerId;
            serverResultWasDraw = false;
            serverResultDeclared = true;
            serverMoveInProgress = false;
            gameOver = true;
            gameInProgress = false;
            ServerStopTimerCompletely();
            if (countdownCoroutine != null)
            {
                StopCoroutine(countdownCoroutine);
                countdownCoroutine = null;
            }

            Debug.Log($"[SnakeServerResult] Server decided disconnect winner={winnerId}; enabling late-client delivery.");
            MatchFlow.SendResult(winnerId, "opponent disconnected");
            ApiAndRoomManager._instance.winLoseChallengeId = networkManager.transactionId;

            // Preserve Snake's immediate result UI for the connected player. Then use the
            // existing cross-game disconnect pipeline, which retains and re-sends the same
            // authoritative winner to a client that returns after missing this ClientRpc.
            RpcShowServerWinner(winnerId);
            networkManager.SetDisconnectWinner(winnerId);
            ScheduleServerCleanup(65f);
            return true;
        }

        // QA 29 Oct (5th time away, and the 30 s waiting time running out): the match server now settles a 2-player
        // match itself - AwayClock at the disconnection limit and NetworkGameManager.AbandonWatch at the end of the 30 s
        // both call NetworkGameManager.SetDisconnectWinner directly. That pays the winner, but this board never heard of
        // it: serverResultDeclared stayed false, so the turn timer and match clock kept running, a phone coming back got
        // the board instead of the result (CmdRequestPlayerAssignment), the waiting phone's own fallback
        // (CmdRequestExistingDisconnectResult) was refused or re-settled, and MatchFlow.SendResult never ran (no entry
        // for the 12:54 and 13:01 matches in the match list). Take that result over as Snake's own.
        private float nextSharedResultCheck;

        /// <summary>The winner NetworkGameManager.SetDisconnectWinner declared for this match, or null.</summary>
        private static string SharedDisconnectWinnerId(NetworkGameManager ngm, out int cause)
        {
            cause = ngm != null ? ngm.ServerDisconnectWinCause : NetworkGameManager.DISCONNECT_WIN_GENERIC;
            return ngm != null ? ngm.ServerDisconnectWinnerId : null;
        }

        private static string SharedResultReason(int cause)
        {
            switch (cause)
            {
                case NetworkGameManager.DISCONNECT_WIN_RECONNECT_LIMIT: return "opponent reached the disconnection limit";
                case NetworkGameManager.DISCONNECT_WIN_ABANDONED: return "opponent did not come back within 30 s";
                case NetworkGameManager.DISCONNECT_WIN_EXPLICIT_LEAVE: return "opponent left the game";
                default: return "opponent disconnected";
            }
        }

        [Server]
        private void ServerAdoptSharedDisconnectResult()
        {
            if (serverResultDeclared || !hasGameStarted || IsMultiSeatTable) return;
            string winnerId = SharedDisconnectWinnerId(NetworkGameManager.Instance, out int cause);
            if (string.IsNullOrEmpty(winnerId)) return;

            serverWinnerId = winnerId;
            serverResultWasDraw = false;
            serverResultDeclared = true;
            serverMoveInProgress = false;
            gameOver = true;
            gameInProgress = false;
            ServerStopTimerCompletely();
            if (countdownCoroutine != null)
            {
                StopCoroutine(countdownCoroutine);
                countdownCoroutine = null;
            }

            Debug.Log($"[SnakeServerResult] Shared disconnect result adopted: winner={winnerId}, cause={cause}.");
            MatchFlow.SendResult(winnerId, SharedResultReason(cause));
            // The shared Rpc (RpcDeclareDisconnectWinner) is already on its way; this one only reaches a phone that
            // missed it. Both are latched on ResultManager.GameSpawnedFinished, so a phone shows one result.
            RpcShowServerWinner(winnerId);
            ScheduleServerCleanup(65f);
        }

        [Server]
        private void ServerDeclareDraw()
        {
            ServerAdoptSharedDisconnectResult();
            if (serverResultDeclared || ApiAndRoomManager._instance == null || NetworkGameManager.Instance == null)
                return;

            string transactionId = NetworkGameManager.Instance.transactionId;
            if (string.IsNullOrEmpty(transactionId))
            {
                Debug.LogError("[SnakeServerResult] Transaction ID is empty; draw was not submitted.");
                return;
            }

            serverWinnerId = string.Empty;
            serverResultWasDraw = true;
            serverResultDeclared = true;
            serverMoveInProgress = false;
            gameOver = true;
            gameInProgress = false;
            ServerStopTimerCompletely();
            MatchFlow.SendResult("draw", "match time over");
            ApiAndRoomManager._instance.winLoseChallengeId = transactionId;
            ApiAndRoomManager._instance.DrawChallenge(transactionId);
            RpcShowServerDraw();
            ScheduleServerCleanup();
        }

        // ---- MatchFlow (server game-event log) helpers: logging only ----

        /// <summary>Name of player 1 (creator, index 0) or player 2 (joiner, index 1) for the match log.</summary>
        public static string FlowWho(int playerIndex)
        {
            if (IsMultiSeatTable) return MatchFlow.Who(MatchSeats.Current.IdOf(playerIndex));
            NetworkGameManager ngm = NetworkGameManager.Instance;
            if (ngm != null)
            {
                if (playerIndex == 0 && ngm.creatorData != null) return MatchFlow.Who(ngm.creatorData.playerId);
                if (playerIndex == 1 && ngm.joinerData != null) return MatchFlow.Who(ngm.joinerData.playerId);
            }
            return "Player " + (playerIndex + 1);
        }

        /// <summary>Why <paramref name="winnerId"/> won: on square 100 → reached 100, otherwise the opponent forfeited.</summary>
        private string FlowWinReason(string winnerId)
        {
            GameControllerNew gc = GameControllerNew.instance;
            if (gc == null || !TryResolvePlayerIndex(winnerId, out int idx))
                return "game over";
            Node node = IsMultiSeatTable ? gc.SeatNode(idx) : idx == 0 ? gc.CurrentNodePlayer1 : gc.CurrentNodePlayer2;
            if (IsMultiSeatTable)
                return node != null && node == gc.EndNode ? "reached 100"
                     : remainingTime <= 0 ? "furthest ahead at time-out" : "last player still playing";
            return node != null && node == gc.EndNode ? "reached 100"
                 : remainingTime <= 0 ? "further ahead at time-out" : "opponent forfeited";
        }

        public bool RequestLocalForfeit()
        {
            if (!NetworkClient.isConnected)
                return false;

            CmdForfeitGame();
            return true;
        }

        [Command(requiresAuthority = false)]
        private void CmdForfeitGame(NetworkConnectionToClient sender = null)
        {
            if (!TryResolveConnection(sender, out _, out int forfeitingIndex))
                return;
            if (IsMultiSeatTable)
            {
                // N seats: the leaver is out and forfeits; the others play on (never "the other player wins").
                ServerSeatOut(forfeitingIndex, SeatLeft, "pressed Leave");
                return;
            }
            if (NetworkGameManager.Instance != null && NetworkGameManager.Instance.ServerForfeitAfterOpponentLeft(sender, "Snake")) return;

            Debug.Log($"[SnakeServerResult] Player {forfeitingIndex + 1} forfeited.");
            if (!serverResultDeclared) MatchFlow.Log("Snake & Ladder", $"{FlowWho(forfeitingIndex)} left the game (forfeit)");
            ServerDeclareWinnerByIndex(forfeitingIndex == 0 ? 1 : 0);
        }

        public bool RequestExistingDisconnectResult()
        {
            if (!NetworkClient.isConnected)
                return false;

            CmdRequestExistingDisconnectResult();
            return true;
        }

        [Command(requiresAuthority = false)]
        private void CmdRequestExistingDisconnectResult(NetworkConnectionToClient sender = null)
        {
            if (IsMultiSeatTable) return;   // N seats: the server's seat timers decide, never a phone's claim
            // Already decided (by the board or by the server's away clock, QA 29 Oct): the phone asking - the waiting
            // phone at the end of its own 30 s - gets that result instead of nothing.
            ServerAdoptSharedDisconnectResult();
            if (serverResultDeclared)
            {
                if (sender != null) TargetRestoreFinishedResult(sender, serverWinnerId, serverResultWasDraw);
                return;
            }
            NetworkGameManager networkManager = NetworkGameManager.Instance;
            if (sender == null || networkManager == null || !hasGameStarted ||
                networkManager.currentPlayerCount != 1 ||
                !TryResolveConnection(sender, out _, out int remainingPlayerIndex))
            {
                Debug.LogWarning($"[SnakeServerResult] Existing disconnect result rejected: count=" +
                                 $"{(networkManager != null ? networkManager.currentPlayerCount : -1)}.");
                return;
            }

            Debug.Log($"[SnakeServerResult] Existing disconnect flow verified; Player {remainingPlayerIndex + 1} wins.");
            if (!serverResultDeclared) MatchFlow.Log("Snake & Ladder", $"{FlowWho(remainingPlayerIndex == 0 ? 1 : 0)} disconnected and did not return — {FlowWho(remainingPlayerIndex)} remains");
            ServerSubmitDisconnectWinner(remainingPlayerIndex);
        }

        [TargetRpc]
        private void TargetRestoreFinishedResult(NetworkConnectionToClient target, string winnerId, bool wasDraw)
        {
            QueueFinishedResultDisplay(winnerId, wasDraw);
        }

        [ClientRpc]
        private void RpcShowServerWinner(string winnerId)
        {
            ResultManager.isGameFinished = true;
            if (PopupMessageManager.instance != null && PopupMessageManager.instance.waitingPanel != null)
                PopupMessageManager.instance.waitingPanel.StopTimer();

            ShowServerWinner(winnerId);
        }

        [ClientRpc]
        private void RpcShowServerDraw()
        {
            ShowServerDraw();
        }

        // Client: the server declared the result (QA 29 Oct). serverWinnerId is declared after this SyncVar, so it may
        // not be applied yet when the hook runs: read both a frame later.
        private void OnServerResultDeclared(bool oldValue, bool newValue)
        {
            if (!newValue || isServer || !isActiveAndEnabled) return;
            StartCoroutine(ShowSyncedFinishedResultNextFrame());
        }

        private IEnumerator ShowSyncedFinishedResultNextFrame()
        {
            yield return null;
            if (!ResultManager.GameSpawnedFinished) TryShowSyncedFinishedResult();
        }

        private void TryShowSyncedFinishedResult()
        {
            if (serverResultDeclared)
                QueueFinishedResultDisplay(serverWinnerId, serverResultWasDraw);
        }

        private void QueueFinishedResultDisplay(string winnerId, bool wasDraw)
        {
            if (reconnectResultDisplayCoroutine == null)
                reconnectResultDisplayCoroutine = StartCoroutine(
                    ShowFinishedResultWhenClientReady(winnerId, wasDraw));
        }

        private IEnumerator ShowFinishedResultWhenClientReady(string winnerId, bool wasDraw)
        {
            float deadline = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < deadline &&
                   (GameControllerNew.instance == null || NetworkGameManager.Instance == null ||
                    staticVariables.UserProfiledata == null || staticVariables.UserProfiledata.user == null))
            {
                yield return null;
            }

            reconnectResultDisplayCoroutine = null;
            if (staticVariables.UserProfiledata == null || staticVariables.UserProfiledata.user == null)
            {
                Debug.LogWarning("[SnakeServerResult] Reconnect result UI could not load because local profile data is missing.");
                yield break;
            }

            ResultManager.isGameFinished = true;
            if (PopupMessageManager.instance != null)
            {
                PopupMessageManager.instance.waitingPanel?.StopTimer();
                PopupMessageManager.instance.ReconnectionPanelStatus(false);
            }

            if (wasDraw)
                ShowServerDraw();
            else if (!string.IsNullOrEmpty(winnerId))
                ShowServerWinner(winnerId);
        }

        public void ShowServerWinner(string winnerId)
        {
            if (IsMultiSeatTable)
            {
                ShowSeatResult(winnerId);
                return;
            }
            ShowTwoPlayerWinner(winnerId);
        }

        // QA 3 Nov: static, so a phone whose connection (and with it this spawned object) is already gone can still show
        // the 2-player result the API holds - see ShowApiResult.
        public static void ShowTwoPlayerWinner(string winnerId)
        {
            if (staticVariables.UserProfiledata == null || staticVariables.UserProfiledata.user == null)
                return;
            if (ResultManager.GameSpawnedFinished || !ResultManager.TryCommitResultLatch())
                return;

            ResultManager resultManager = SpawnResultManager();
            if (resultManager == null)
                return;

            ResultManager.GameSpawnedFinished = true;
            ResultManager.isGameFinished = true;
            MirrorNetwork.winnerID = winnerId;
            SetSnakeResultSide();

            bool localPlayerWon = winnerId == staticVariables.UserProfiledata.user._id.ToString();
            resultManager.finishPanelUI.SetActive(true);
            resultManager.rematchButton.SetActive(true);
            resultManager.winnerText.SetActive(true);
            resultManager.loserText.SetActive(true);
            resultManager.drawText.SetActive(false);
            SetWinnerBox(resultManager, true, localPlayerWon);
            resultManager.UpdateResultSummary(localPlayerWon);
            NetworkGameManager.OnRematchRecived += resultManager.RematchRequestRecived;

            // OpponetProfile can be empty on a phone that came back (QA 29 Oct).
            string opponentName = staticVariables.OpponetProfile != null ? staticVariables.OpponetProfile.userName : string.Empty;
            if (localPlayerWon)
            {
                resultManager.InitializeWinnerUI(staticVariables.ProfilePicture,
                    staticVariables.UserProfiledata.user.first_name + " " + staticVariables.UserProfiledata.user.last_name);
                resultManager.InitializeLoserUI(staticVariables.opponentImage, opponentName);
            }
            else
            {
                resultManager.InitializeLoserUI(staticVariables.ProfilePicture,
                    staticVariables.UserProfiledata.user.first_name + " " + staticVariables.UserProfiledata.user.last_name);
                resultManager.InitializeWinnerUI(staticVariables.opponentImage, opponentName);
            }

            if (ApiAndRoomManager._instance != null)
            {
                ApiAndRoomManager._instance.CheckFriendStatus(staticVariables.lastOpponentId, response =>
                {
                    Single<int> player = JsonUtility.FromJson<Single<int>>(response);
                    resultManager.friendRequestButton.SetActive(player.message.Contains("not"));
                });
            }

            if (MirrorNetwork.Instance != null)
            {
                MirrorNetwork.Instance.currentDisconnectReason = DisconnectReason.ApplicationQuit;
                MirrorNetwork.Instance.OpponentDisconnectReason = DisconnectReason.ApplicationQuit;
                MirrorNetwork.Instance.cleanup();
            }
        }

        private void ShowServerDraw()
        {
            if (ResultManager.GameSpawnedFinished || !ResultManager.TryCommitResultLatch())
                return;

            ResultManager resultManager = SpawnResultManager();
            if (resultManager == null)
                return;

            ResultManager.GameSpawnedFinished = true;
            ResultManager.isGameFinished = true;
            SetSnakeResultSide();
            resultManager.winnerText.SetActive(false);
            resultManager.loserText.SetActive(false);
            resultManager.drawText.SetActive(true);
            SetWinnerBox(resultManager, false, true);
            resultManager.UpdateResultSummary(true, isDraw: true);
            resultManager.chest.SetActive(false);
            resultManager.finishPanelUI.SetActive(true);
            resultManager.InitializeWinnerUI(staticVariables.ProfilePicture,
                staticVariables.UserProfiledata.user.first_name + " " + staticVariables.UserProfiledata.user.last_name);
            resultManager.InitializeLoserUI(staticVariables.opponentImage, staticVariables.OpponetProfile.userName);
        }

        private static ResultManager SpawnResultManager()
        {
            GameObject prefab = Resources.Load<GameObject>("WinLoseGameManager");
            if (prefab == null)
            {
                Debug.LogError("WinLoseGameManager prefab not found!");
                return null;
            }

            ResultManager resultManager = Instantiate(prefab, Vector3.zero, Quaternion.identity)
                .GetComponent<ResultManager>();
            if (resultManager == null)
                Debug.LogError("ResultManager component not found on WinLoseGameManager!");
            return resultManager;
        }

        private static void SetSnakeResultSide()
        {
            if (GameControllerNew.myPlayerNumber == 0)
                ResultManager.LocalPlayerSideOverride = ResultManager.ResultSide.Left;
            else if (GameControllerNew.myPlayerNumber == 1)
                ResultManager.LocalPlayerSideOverride = ResultManager.ResultSide.Right;
        }

        private static void SetWinnerBox(ResultManager resultManager, bool hasWinner, bool localPlayerWon)
        {
            if (hasWinner && ResultManager.LocalPlayerSideOverride != ResultManager.ResultSide.None &&
                TryResolveResultBlocks(resultManager, out RectTransform winnerBlock, out RectTransform loserBlock))
            {
                bool localShouldBeRight = ResultManager.LocalPlayerSideOverride == ResultManager.ResultSide.Right;
                RectTransform localBlock = localPlayerWon ? winnerBlock : loserBlock;
                RectTransform otherBlock = localPlayerWon ? loserBlock : winnerBlock;
                bool localIsCurrentlyRight = localBlock.anchoredPosition.x > otherBlock.anchoredPosition.x;

                if (localIsCurrentlyRight != localShouldBeRight)
                    SwapResultBlockPlacement(winnerBlock, loserBlock);
            }

            GameObject leftWinnerBox = null;
            GameObject rightWinnerBox = null;
            foreach (Transform child in resultManager.GetComponentsInChildren<Transform>(true))
            {
                if (child.name == "LeftWinnerBox")
                    leftWinnerBox = child.gameObject;
                else if (child.name == "RightWinnerBox")
                    rightWinnerBox = child.gameObject;
            }

            if (!hasWinner)
            {
                if (leftWinnerBox != null) leftWinnerBox.SetActive(false);
                if (rightWinnerBox != null) rightWinnerBox.SetActive(false);
                return;
            }

            bool winnerOnRight = resultManager.winnerAvatar != null &&
                                 resultManager.loserAvatar != null &&
                                 resultManager.winnerAvatar.transform.position.x >
                                 resultManager.loserAvatar.transform.position.x;
            if (leftWinnerBox != null) leftWinnerBox.SetActive(!winnerOnRight);
            if (rightWinnerBox != null) rightWinnerBox.SetActive(winnerOnRight);
        }

        private static bool TryResolveResultBlocks(ResultManager resultManager,
            out RectTransform winnerBlock, out RectTransform loserBlock)
        {
            winnerBlock = null;
            loserBlock = null;
            if (resultManager.winnerAvatar == null || resultManager.loserAvatar == null)
                return false;

            List<Transform> winnerChain = new List<Transform>();
            for (Transform current = resultManager.winnerAvatar.transform;
                 current != null; current = current.parent)
                winnerChain.Add(current);

            for (Transform loserNode = resultManager.loserAvatar.transform;
                 loserNode != null; loserNode = loserNode.parent)
            {
                foreach (Transform winnerNode in winnerChain)
                {
                    if (winnerNode == loserNode || winnerNode.parent == null ||
                        winnerNode.parent != loserNode.parent)
                        continue;

                    winnerBlock = winnerNode as RectTransform;
                    loserBlock = loserNode as RectTransform;
                    return winnerBlock != null && loserBlock != null;
                }
            }

            return false;
        }

        private static void SwapResultBlockPlacement(RectTransform first, RectTransform second)
        {
            Vector2 anchorMin = first.anchorMin;
            Vector2 anchorMax = first.anchorMax;
            Vector2 pivot = first.pivot;
            Vector2 anchoredPosition = first.anchoredPosition;

            first.anchorMin = second.anchorMin;
            first.anchorMax = second.anchorMax;
            first.pivot = second.pivot;
            first.anchoredPosition = second.anchoredPosition;

            second.anchorMin = anchorMin;
            second.anchorMax = anchorMax;
            second.pivot = pivot;
            second.anchoredPosition = anchoredPosition;
        }

        [Server]
        private void ScheduleServerCleanup(float delaySeconds = 5f)
        {
            this.Delay(delaySeconds, () =>
            {
                if (MirrorNetwork.Instance != null && MirrorNetwork.Instance.edgegapAPIClient != null &&
                    NetworkGameManager.Instance != null)
                {
                    MirrorNetwork.Instance.edgegapAPIClient.CleanupServer(
                        NetworkGameManager.Instance.currentServerRequestId);
                }
            });
        }

        // SyncVar hook
        private void OnTimeChanged(int oldTime, int newTime)
        {
            remainingminutes = Mathf.FloorToInt(newTime / 60);
            remainingseconds = Mathf.FloorToInt(newTime % 60);
            // A hook that throws drops the rest of this object's update - serverResultDeclared included (QA 29 Oct: a
            // NullReferenceException on the returning phone). The board may not be loaded yet.
            if (GameControllerNew.instance == null || GameControllerNew.instance.countDownGameTimer == null) return;

            GameControllerNew.instance.countDownGameTimer.text = string.Format("{0:00}:{1:00}", remainingminutes, remainingseconds);

            if (newTime > 180)
                GameControllerNew.instance.countDownGameTimer.color = Color.green;
            else if (newTime > 60)
                GameControllerNew.instance.countDownGameTimer.color = Color.white;
            else
                GameControllerNew.instance.countDownGameTimer.color = Color.red;
        }

        [ClientRpc]
        private void RpcTimerDisplayEnded()
        {
            if (GameControllerNew.instance == null || GameControllerNew.instance.countDownGameTimer == null) return;
            GameControllerNew.instance.countDownGameTimer.text = "00:00";
            GameControllerNew.instance.countDownGameTimer.color = Color.red;
        }

        #endregion
        #region Timer
        // Tester 26 Nov ("when a player disconnects the turn timer keeps running"): the turn is also held while the away
        // clock runs (AwayClock: 5 s of silence, or a drop). The head count only falls when the transport gives the
        // connection up (about 20 s), so for those seconds the 10 s turn kept timing out and passing to the other side.
        private bool IsTurnTimerPaused()
        {
            if (IsMultiSeatTable) return false;   // N seats: a dropped seat is skipped, the table never waits
            return NetworkGameManager.Instance != null
                && (NetworkGameManager.Instance.IsPaused
                    || NetworkGameManager.Instance.currentPlayerCount < 2
                    || AwayClock.Running);
        }

        bool turnTimerHeld;
        string turnTimerHeldFor;   // the away player while the turn was held (null: not known)

        [Server]
        void ServerNoteTurnTimerPaused()
        {
            if (!string.IsNullOrEmpty(AwayClock.AwayPlayerId)) turnTimerHeldFor = AwayClock.AwayPlayerId;
            if (turnTimerHeld) return;
            turnTimerHeld = true;
            MatchFlow.Log("Snake & Ladder", $"turn clock held ({currentTimer:0.0} s left for {FlowWho(currentTurnPlayerNumber)}) — " +
                (AwayClock.Running ? $"{MatchFlow.Who(AwayClock.AwayPlayerId)} is away" : "a player is away or paused"));
        }

        [Server]
        void ServerNoteTurnTimerResumed()
        {
            if (!turnTimerHeld) return;
            turnTimerHeld = false;
            // The player who was away and has the turn gets the whole turn again: their phone has just reloaded the board
            // (as Carrom, 11 Nov). Anyone else's turn goes on from where it was held.
            if (!string.IsNullOrEmpty(turnTimerHeldFor) && TryResolvePlayerIndex(turnTimerHeldFor, out int away)
                && away == currentTurnPlayerNumber)
                currentTimer = timerDuration;
            turnTimerHeldFor = null;
            nextTimerSyncAt = 0f;   // the phones get the clock as it runs now, not at the next 0.2 s sample
            MatchFlow.Log("Snake & Ladder", $"turn clock runs again ({currentTimer:0.0} s left for {FlowWho(currentTurnPlayerNumber)})");
        }

        private void Update()
        {
            if (!isServer)
            {
                lastSeatCount = seatCount;
                KeepTurnIndicatorInStep();
            }
            // QA 29 Oct: pick up a result the shared code declared (away limit / 30 s) - see ServerAdoptSharedDisconnectResult.
            if (isServer && !serverResultDeclared && Time.unscaledTime >= nextSharedResultCheck)
            {
                nextSharedResultCheck = Time.unscaledTime + 0.25f;
                ServerAdoptSharedDisconnectResult();
            }
            if (isServer) ServerWatchSilence();
            if (isServer && isTimerRunning && gameInProgress)
            {
                // Freeze the per-turn clock whenever a player has dropped — same reason the
                // 10-min game clock pauses in ServerCountdown. currentPlayerCount is the
                // server-side head count (MirrorNetwork keeps it in sync); with only one
                // player in the room the turn must not time out and flip while the other
                // side is still inside its reconnect window.
                if (IsTurnTimerPaused())
                {
                    ServerNoteTurnTimerPaused();
                    return;
                }
                ServerNoteTurnTimerResumed();

                currentTimer -= Time.deltaTime;
                if (ServerAiTurn()) return;

                if (currentTimer <= 0)
                {
                    Debug.Log($"⏰ [Server] Player {currentTurnPlayerNumber + 1}'s time is up!");
                    ServerAutoRoll();
                }
            }
        }

        // The AI seat's turn (AiSeat): it rolls after a moment, as a person taps; the first turn a little later, the
        // phone is still showing the board. The roll and the walk are the ones a phone's tap gets.
        float aiRollsAfter = 3f;

        /// <summary>The AI seat rolled (its turn, and its moment has come).</summary>
        [Server]
        bool ServerAiTurn()
        {
            if (!AiSeat.Active || serverMoveInProgress || serverResultDeclared || timerDuration - currentTimer < aiRollsAfter
                || !TryResolvePlayerIndex(AiSeat.Id, out int ai) || ai != currentTurnPlayerNumber) return false;
            aiRollsAfter = UnityEngine.Random.Range(0.8f, 2f);
            ServerRoll(ai, AiSeat.Id, auto: false);
            return true;
        }

        // Start timer once at game start
        [Server]
        public void ServerStartTimer()
        {
            if (!isTimerRunning)
            {
                currentTimer = timerDuration;
                isTimerRunning = true;
                Debug.Log("🕐 [Server] Timer system started");
            }
        }

        // ✅ Reset timer when player manually takes turn
        [Server]
        public void ServerResetTimer()
        {
            currentTimer = timerDuration;
            Debug.Log("🕐 [Server] Timer reset for new turn");
        }

        [Server]
        public void ServerCompleteMove()
        {
            serverMoveInProgress = false;
            ServerRecordTurn();
        }

        // ✅ Only stop timer when game ends
        [Server]
        public void ServerStopTimerCompletely()
        {
            // Tester 26 Nov: the phones now count the ring down themselves between samples, so tell them it stopped (a
            // roll, a result) - nothing was sent before and the ring kept its last "running" state.
            if (isTimerRunning && NetworkServer.active) RpcSyncTimer(currentTimer, false);
            lastTimerSyncRunning = false;
            isTimerRunning = false;
            currentTimer = 0;
            Debug.Log("🕐 [Server] Timer stopped completely");
        }



        // Sync timer to clients.
        // QA 6 Nov (reconnect lag, the opponent's old turn replayed in jerks): this went out RELIABLE on EVERY server frame.
        // While a phone was away the reliable queue piled up thousands of these in front of the token deltas and turn
        // messages, and the phone had to chew through them all on its return. Now about 5 a second, at once when the
        // running / paused state flips, on the unreliable channel (a lost one is simply replaced by the next).
        const float TimerSyncInterval = 0.2f;
        float nextTimerSyncAt;
        bool lastTimerSyncRunning;

        private void LateUpdate()
        {
            if (isServer && isTimerRunning)
            {
                // Keep the client-side UI state aligned with the authoritative pause.
                bool running = isTimerRunning && !IsTurnTimerPaused();
                if (running != lastTimerSyncRunning || Time.unscaledTime >= nextTimerSyncAt)
                {
                    lastTimerSyncRunning = running;
                    nextTimerSyncAt = Time.unscaledTime + TimerSyncInterval;
                    RpcSyncTimer(currentTimer, running);
                }
            }
        }

        [ClientRpc(channel = Channels.Unreliable)]
        public void RpcSyncTimer(float timeRemaining, bool running)
        {
            if (GameControllerNew.instance != null)
            {
                GameControllerNew.instance.timer = timeRemaining;
                GameControllerNew.instance.timerRunning = running;
            }
        }

        #endregion
        private void Awake()
        {
            if (Instance == null)
            {
                Instance = this;
                MultiSeatTable.Register(this);
                Debug.Log("✅ SnakeMirrorNetworkManager Instance created");
            }
            else
            {
                Debug.LogWarning("⚠️ Duplicate SnakeMirrorNetworkManager destroyed");
                Destroy(gameObject);
            }
        }

        // ========== CLIENT SIDE - AUTO REQUEST ==========
        public override void OnStartClient()
        {
            base.OnStartClient();

            // A reconnecting client may have missed the original result RPC while it
            // was offline. Initial SyncVar state is already applied before this hook.
            Invoke(nameof(TryShowSyncedFinishedResult), 0.5f);

            if (!isServer)
            {
                Debug.Log("🎮 [Client] Connected! Requesting player assignment...");
                Invoke(nameof(RequestAssignment), 0.2f);
            }
        }
        private void OnDisable()
        {
            CancelInvoke(nameof(TryShowSyncedFinishedResult));
            if (reconnectResultDisplayCoroutine != null)
            {
                StopCoroutine(reconnectResultDisplayCoroutine);
                reconnectResultDisplayCoroutine = null;
            }
            MirrorNetwork.OnDirectWinWithoutInternet -= DirectResult;
            MirrorNetwork.OnWinCall -= AnnounceWinner;
            ResultManager.LocalPlayerSideOverride = ResultManager.ResultSide.Auto;
        }

        private void OnEnable()
        {
            MirrorNetwork.OnDirectWinWithoutInternet += DirectResult;
            MirrorNetwork.OnWinCall += AnnounceWinner;
        }

        public void DirectResult(bool result)
        {
            ShowApiResult(result);
        }

        // QA 3 Nov (30 s away, the phone that comes back sat on the board until the player left): that phone learns the
        // result from the API (MirrorNetwork's status check after the drop / after resuming), which raises
        // OnDirectWinWithoutInternet. But by then Mirror has already destroyed this spawned object (StopClient ->
        // DestroyAllClientObjects), and OnDisable had unsubscribed DirectResult: nobody showed anything. GameControllerNew
        // (a scene object, still alive) now forwards the event here when this object is gone.
        /// <summary>Seats of the last table this phone played (this object may be gone when the API result arrives).</summary>
        static int lastSeatCount = 2;

        public static void ShowApiResult(bool result)
        {
            // The server is gone and the API holds the result (MirrorNetwork's status check). Prefer the API's winner id;
            // OpponetProfile can be empty on a phone that came back (QA 29 Oct: NullReferenceException, no result).
            string me = staticVariables.UserProfiledata?.user?._id.ToString();
            string apiWinner = MirrorNetwork.Instance != null ? MirrorNetwork.Instance.userModel?.data?.winner : null;
            string winnerId = result ? me
                : !string.IsNullOrEmpty(apiWinner) && apiWinner != me ? apiWinner
                : staticVariables.OpponetProfile != null && !string.IsNullOrEmpty(staticVariables.OpponetProfile.userId)
                    ? staticVariables.OpponetProfile.userId
                    : staticVariables.lastOpponentId;
            if (string.IsNullOrEmpty(winnerId)) return;
            if (Instance != null)
            {
                Instance.ShowServerWinner(winnerId);
                return;
            }
            if (lastSeatCount > 2)
            {
                ShowTableEndedWhileAway(result);
                return;
            }
            ShowTwoPlayerWinner(winnerId);
        }

        /// <summary>3-4 seats, this object gone: the seat list behind the table result is gone with it. Say so and go Home.</summary>
        static void ShowTableEndedWhileAway(bool won)
        {
            if (ResultManager.GameSpawnedFinished || !ResultManager.TryCommitResultLatch())
                return;
            ResultManager.GameSpawnedFinished = true;
            ResultManager.isGameFinished = true;
            if (MirrorNetwork.Instance != null) MirrorNetwork.Instance.currentDisconnectReason = DisconnectReason.UserRequested;
            string body = won ? "This match ended while you were away. You won!"
                              : "This match ended while you were away.";
            if (PopupMessageManager.instance != null)
            {
                PopupMessageManager.instance.ReconnectionPanelStatus(false);
                PopupMessageManager.instance.ShowConfirmPanel(body, () => SceneRouter.LoadScene("Home"), "OK", true, false);
            }
            else
                SceneRouter.LoadScene("Home");
        }

        private void AnnounceWinner(string reason)
        {
            if (ResultManager.isGameFinished)
                return;

            Debug.Log("[SnakeServerResult] Existing disconnect flow completed; requesting server verification.");
            RequestExistingDisconnectResult();
        }
        void RequestAssignment()
        {
            CmdRequestPlayerAssignment(staticVariables.UserProfiledata.user._id.ToString());
        }

        // ========== SERVER SIDE - AUTO ASSIGN ==========
        [Command(requiresAuthority = false)]
        void CmdRequestPlayerAssignment(string playerID, NetworkConnectionToClient sender = null)
        {
            ServerHandlePlayerAssignment(playerID, sender, 0);
        }

        // QA 3 Nov: a phone that comes back sends this 0.2 s after this object spawns on it, often before its player
        // object's CmdSetPlayerData has bound the new connection to its seat (CreatorRef / JoinerRef / MatchSeats). The
        // request was then dropped as "unregistered" and never repeated: no turn state (the arrow and dice stayed off
        // until the next turn change) and, in a match already settled, no TargetRestoreFinishedResult. Try again for a
        // while instead.
        const int AssignmentRetries = 20;
        const float AssignmentRetrySeconds = 0.5f;

        [Server]
        void ServerHandlePlayerAssignment(string playerID, NetworkConnectionToClient sender, int attempt)
        {
            if (!TryResolveConnection(sender, out string authoritativePlayerId, out _))
            {
                if (sender != null && attempt < AssignmentRetries)
                    StartCoroutine(RetryPlayerAssignment(playerID, sender, attempt + 1));
                return;
            }

            ServerAdoptSharedDisconnectResult();
            if (serverResultDeclared)
            {
                Debug.Log($"[SnakeServerResult] Restoring finished result to reconnecting connection {sender.connectionId}.");
                TargetRestoreFinishedResult(sender, serverWinnerId, serverResultWasDraw);
                return;
            }

            // Never trust the ID supplied by the client. The server maps the
            // connection to Creator/Joiner data and uses that ID for spawning.
            playerID = authoritativePlayerId;
            int connectionId = sender.connectionId;

            Debug.Log($"🎲 [Server] Player assignment request from connectionId: {connectionId}");

            // Check if already assigned
            bool assigned = IsMultiSeatTable
                ? SeatToken(MatchSeats.Current.SeatOf(playerID)) != null
                : (NetworkGameManager.Instance.creatorData.playerId == playerID && networkPlayer1) || (NetworkGameManager.Instance.joinerData.playerId == playerID && networkPlayer2);
            // QA 9 Dec ("a player who disconnected and is out of the game: their bead should disappear"): a seat already out
            // (away more than 30 s, its 2nd disconnection, Leave) that comes back got a new token - its bead stood on the
            // board again. It now gets the board and the turn only (its phone shows why it is out and goes Home).
            if (!assigned && IsMultiSeatTable && seatRules != null && !seatRules.IsPlaying(MatchSeats.Current.SeatOf(playerID)))
            {
                MatchFlow.Log("Snake & Ladder", $"{MatchFlow.Who(playerID)} came back but is out of the match — no token");
                assigned = true;
            }
            if (assigned)
            {
                MatchFlow.Log("Snake & Ladder", $"{MatchFlow.Who(playerID)} reconnected");
                if (hasGameStarted && currentEnvironmentIndex >= 0)
                {
                    Debug.Log($"🔄 [Server] Game running - syncing environment {currentEnvironmentIndex} to reconnecting player");
                    TargetSyncEnvironment(sender, currentEnvironmentIndex);
                }
                if (gameInProgress && currentTurnPlayerNumber >= 0)
                {
                    Debug.Log($"🔄 [Server] Syncing turn state - Current turn: Player {currentTurnPlayerNumber + 1}");
                    TargetSyncTurnState(
                        sender,
                        currentTurnPlayerNumber,
                        currentTimer,
                        isTimerRunning && !IsTurnTimerPaused());
                    // Tester 26 Nov (after both players came back the two phones showed different turns): the phone that
                    // stayed gets the server's turn again too, so both show the same player after every reconnect. Not
                    // during a move - the mover's dice must stay off until the turn passes.
                    if (!serverMoveInProgress)
                    {
                        RpcNotifyFirstTurn(currentTurnPlayerNumber);
                        lastTimerSyncRunning = !(isTimerRunning && !IsTurnTimerPaused());   // a clock sample right after it
                    }
                }
                return;
            }
            // ✅ Spawn network player object for this client
            SpawnNetworkPlayerForClient(sender, playerID);
            // The player this server plays has no phone to ask for its token.
            if (AiSeat.Active && !(networkPlayer1 && networkPlayer2)) SpawnNetworkPlayerForClient(null, AiSeat.Id);

            // QA 1 Dec: a player whose first request comes after the game started (it started without them) gets the
            // board and the turn now; the start-time Rpcs went out before this phone was in.
            if (hasGameStarted && currentEnvironmentIndex >= 0)
            {
                MatchFlow.Log("Snake & Ladder", $"{MatchFlow.Who(playerID)} joined after the start - sending board {currentEnvironmentIndex} and the turn");
                TargetSyncEnvironment(sender, currentEnvironmentIndex);
                if (gameInProgress && currentTurnPlayerNumber >= 0)
                    TargetSyncTurnState(sender, currentTurnPlayerNumber, currentTimer, isTimerRunning && !IsTurnTimerPaused());
            }


            CheckAllPlayersReadyAndStartGame();




        }

        IEnumerator RetryPlayerAssignment(string playerID, NetworkConnectionToClient sender, int attempt)
        {
            yield return new WaitForSecondsRealtime(AssignmentRetrySeconds);
            // Gone again (or replaced by a newer connection): that one sends its own request.
            if (!NetworkServer.connections.TryGetValue(sender.connectionId, out NetworkConnectionToClient live) || live != sender)
                yield break;
            ServerHandlePlayerAssignment(playerID, sender, attempt);
        }
        [TargetRpc]
        void TargetSyncTurnState(
            NetworkConnectionToClient target,
            int firstPlayerNumber,
            float timeRemaining,
            bool running)
        {
            Debug.Log($"🎯 [Client] Syncing turn state - Player {firstPlayerNumber + 1}'s turn");

            if (GameControllerNew.instance == null)
            {
                Debug.LogWarning("⚠️ [Client] Cannot sync turn timer before GameControllerNew is ready.");
                return;
            }

            GameControllerNew controller = GameControllerNew.instance;
            float duration = Mathf.Max(controller.TimerDuration, 0.001f);
            float syncedTime = Mathf.Clamp(timeRemaining, 0f, duration);
            float syncedFill = 1f - Mathf.Clamp01(syncedTime / duration);

            controller.timer = syncedTime;
            controller.timerRunning = running;
            if (IsMultiSeatTable)
            {
                controller.ApplySeatTurn(firstPlayerNumber);
                FirstTurnPlayer?.Invoke(firstPlayerNumber);
                return;
            }

            // ❌ Sab timers band
            controller.Player1TimerImage.gameObject.SetActive(false);
            controller.Player2TimerImage.gameObject.SetActive(false);

            // Restore the authoritative turn for every reconnecting client, even when it is
            // currently the opponent's turn. Set fill after activation so OnEnable cannot reset it.
            if (firstPlayerNumber == 0)
            {
                controller.Player1TimerImage.gameObject.SetActive(true);
                controller.Player1TimerImage.fillAmount = syncedFill;
            }
            else
            {
                controller.Player2TimerImage.gameObject.SetActive(true);
                controller.Player2TimerImage.fillAmount = syncedFill;
            }
            FirstTurnPlayer?.Invoke(firstPlayerNumber);
        }
        [TargetRpc]
        void TargetSyncEnvironment(NetworkConnectionToClient target, int envIndex)
        {
            Debug.Log($"🎨 [Client] Syncing environment: {envIndex}");

            if (GameControllerNew.instance != null)
            {
                GameControllerNew.instance.SetEnvironment(envIndex);
                UpdateEnvironment?.Invoke(envIndex);
                Debug.Log($"✅ [Client] Environment synced successfully!");
            }
            else
            {
                Debug.LogError("❌ GameControllerNew.instance is null!");
            }
        }
        // ========== SERVER - SPAWN NETWORK PLAYER ==========
        static string ConnectionName(NetworkConnectionToClient connection) => connection == null ? "(AI seat)" : connection.connectionId.ToString();

        [Server]
        void SpawnNetworkPlayerForClient(NetworkConnectionToClient connection, string playerID)
        {
            Debug.Log($"🎮 [Server] Spawning network player {playerID} for connection {ConnectionName(connection)}");

            if (IsMultiSeatTable)
            {
                ServerSpawnSeatToken(MatchSeats.Current.SeatOf(playerID), playerID);
                return;
            }
            GameObject playerPrefab = (NetworkGameManager.Instance.creatorData.playerId == playerID) ? player1NetworkPrefab : player2NetworkPrefab;

            if (playerPrefab != null)
            {
                // Spawn player object
                GameObject playerObject = Instantiate(playerPrefab);
                SmoothTokenSync(playerObject);

                // Assign to the client
                NetworkServer.Spawn(playerObject);
                playerObject.GetComponent<SnakePlayerRef>().playerID = playerID;
                if (connection == null) playerObject.GetComponent<SnakePlayerRef>().PlayerName = AiSeat.Name;   // a phone sends its own
                // Track spawned players
                if (NetworkGameManager.Instance.creatorData.playerId == playerID)
                {
                    networkPlayer1 = playerObject;
                    GameControllerNew.instance.Player1Soldier = playerObject.transform;
                }
                else
                {
                    networkPlayer2 = playerObject;
                    GameControllerNew.instance.Player2Soldier = playerObject.transform;

                }
                Debug.Log($"✅ [Server] Network Player {playerID} spawned and assigned to connection {ConnectionName(connection)}");
            }
            else
            {
                Debug.LogError($"❌ [Server] Player {playerID} prefab is null!");
            }
        }


        // ========== SERVER - CHECK IF READY TO START ==========
        [Server]
        void CheckAllPlayersReadyAndStartGame()
        {
            // N seats: start only when every seat has its token (plan N1: the first request used to start the game).
            if (IsMultiSeatTable && !AllSeatTokensSpawned())
            {
                Debug.Log($"[Seats] Waiting for every seat ({SpawnedSeatTokens()}/{seatCount} tokens).");
                return;
            }
            // QA 1 Dec (local test): a 2-player game started on the FIRST player's request. The second phone, still
            // loading, missed the board (it showed different snakes and ladders) and lost its first turn to the clock.
            // Wait for both tokens, up to BothPlayersWaitSeconds; after that start anyway (the away clock handles a
            // player who never comes).
            if (!IsMultiSeatTable && !hasGameStarted && !(networkPlayer1 && networkPlayer2))
            {
                if (waitForSecondPlayerRoutine == null)
                {
                    MatchFlow.Log("Snake & Ladder", $"waiting up to {BothPlayersWaitSeconds:0} s for the second player before starting");
                    waitForSecondPlayerRoutine = StartCoroutine(StartWhenBothPlayersOrTimeout());
                }
                return;
            }
            StartGameNow();
        }

        const float BothPlayersWaitSeconds = 15f;
        Coroutine waitForSecondPlayerRoutine;

        System.Collections.IEnumerator StartWhenBothPlayersOrTimeout()
        {
            float until = Time.realtimeSinceStartup + BothPlayersWaitSeconds;
            while (!(networkPlayer1 && networkPlayer2) && Time.realtimeSinceStartup < until)
                yield return new WaitForSecondsRealtime(0.2f);
            waitForSecondPlayerRoutine = null;
            if (!(networkPlayer1 && networkPlayer2))
                MatchFlow.Log("Snake & Ladder", $"second player not in after {BothPlayersWaitSeconds:0} s - starting anyway");
            StartGameNow();
        }

        void StartGameNow()
        {
            if (!hasGameStarted)
            {
                Debug.Log("🎬 [Server] Both players connected! Starting game...");
                MatchFlow.Begin("Snake & Ladder", IsMultiSeatTable ? $"game started — {FlowPlayers()}" : $"game started — {FlowWho(0)} vs {FlowWho(1)}");
                hasGameStarted = true;
                StartCoroutine(ServerGameStartSequence());
                if (countdownCoroutine != null)
                    StopCoroutine(countdownCoroutine);
                countdownCoroutine = StartCoroutine(ServerCountdown());
            }
        }

        // ========== SERVER - GAME START SEQUENCE ==========
        [Server]
        System.Collections.IEnumerator ServerGameStartSequence()
        {
            yield return new WaitForSeconds(0.3f);

            // Set random environment
            int randomEnvIndex = Snake_Ladder.GameControllerNew.OnlyBoardIndex(Snake_Ladder.GameControllerNew.instance.AllEnvironments);
            currentEnvironmentIndex = randomEnvIndex;
            Debug.Log($"🌍 [Server] Setting environment index: {randomEnvIndex}");
            RpcSetEnvironment(randomEnvIndex);
            if (GameControllerNew.instance != null)
            {
                // ✅ Store environment index in GameController too
                GameControllerNew.instance.currentEnvironmentIndex = randomEnvIndex;
                GameControllerNew.instance.Environment = GameControllerNew.instance.AllEnvironments[randomEnvIndex];
                GameControllerNew.instance.EnvironmentImage.sprite = GameControllerNew.instance.Environment.environmentSprite;
                Debug.Log($"🌍 [Client] Setting environment: {randomEnvIndex}");
                UpdateEnvironment?.Invoke(randomEnvIndex);
            }
            yield return new WaitForSeconds(0.3f);

            // Decide who goes first
            //  int firstPlayer = UnityEngine.Random.Range(0, 2);
            int firstPlayer = 1;
            if (IsMultiSeatTable)
            {
                // N seats (product selection): a random first seat, then seat order.
                firstPlayer = UnityEngine.Random.Range(0, seatCount);
                seatRules = new SnakeSeatRules(seatCount, firstPlayer);
                GameControllerNew.instance.ServerPlaceSeatTokensAtStart();
            }
            Debug.Log($"🎲 [Server] Decided: Player {firstPlayer + 1} goes first");
            MatchFlow.Log("Snake & Ladder", $"board {randomEnvIndex}, {FlowWho(firstPlayer)} starts");
            currentTurnPlayerNumber = firstPlayer;
            gameInProgress = true;

            RpcNotifyFirstTurn(firstPlayer);
            ServerStartTimer();
            yield return new WaitForSeconds(0.2f);

            // Start the game
            Debug.Log("🚀 [Server] Broadcasting game start!");
            RpcStartGame();
            StartGame?.Invoke();

            inGame = true;

            // Reconnect test 30 Nov: the two phones of one match showed different boards (snakes and ladders in different
            // places). The board is sent once, at the start; a phone still loading then kept its default board. Send it
            // again once both are in the game (an Rpc a phone already applied changes nothing).
            yield return new WaitForSeconds(1.5f);
            if (currentEnvironmentIndex >= 0) RpcSetEnvironment(currentEnvironmentIndex);
        }
        // ========== CLIENT RPC - ALL CLIENTS ==========
        [ClientRpc]
        void RpcSetEnvironment(int envIndex)
        {
            if (GameControllerNew.instance != null)
            {
                // ✅ Store environment index in GameController too
                GameControllerNew.instance.currentEnvironmentIndex = envIndex;
                GameControllerNew.instance.Environment = GameControllerNew.instance.AllEnvironments[envIndex];
                GameControllerNew.instance.EnvironmentImage.sprite = GameControllerNew.instance.Environment.environmentSprite;
                Debug.Log($"🌍 [Client] Setting environment: {envIndex}");
                UpdateEnvironment?.Invoke(envIndex);
            }
        }

        [ClientRpc]
        public void RpcNotifyFirstTurn(int firstPlayerNumber)
        {
            Debug.Log($"🎯 [Client] Player {firstPlayerNumber + 1}'s turn");
            ApplyTurnOnClient(firstPlayerNumber);
        }

        // QA 3 Nov (the turn arrow gone when the turn passed; after a reconnect it came back only at the next turn change,
        // the game looking stuck): the arrow followed RpcNotifyFirstTurn / TargetSyncTurnState only. A phone that reloads
        // the board on a reconnect hides both arrows (GameControllerNew.Init) and its one-shot assignment request could
        // be dropped (see ServerHandlePlayerAssignment), so neither came. The synced turn (currentTurnPlayerNumber) is
        // the truth: when the board has shown another turn for a second, show the synced one.
        private float nextTurnCheck;
        private int turnSeen = -2;
        private float turnSeenAt;

        private void KeepTurnIndicatorInStep()
        {
            if (Time.unscaledTime < nextTurnCheck) return;
            nextTurnCheck = Time.unscaledTime + 0.25f;
            if (!gameInProgress || serverResultDeclared || ResultManager.isGameFinished) return;
            int turn = currentTurnPlayerNumber;
            if (turn != turnSeen)
            {
                // The Rpc for a new turn may land a moment after (or before) the SyncVar: give it a second.
                turnSeen = turn;
                turnSeenAt = Time.unscaledTime;
                return;
            }
            if (turn < 0 || Time.unscaledTime - turnSeenAt < 1f) return;
            GameControllerNew gc = GameControllerNew.instance;
            if (gc == null || GameControllerNew.myPlayerNumber < 0 || gc.TurnShownFor(turn)) return;

            Debug.Log($"[Snake] Turn indicator out of step: showing Player {turn + 1}'s turn from the synced state.");
            ApplyTurnOnClient(turn);
            if (!gc.TurnShownFor(turn)) gc.ShowTurn(turn);   // the board had not subscribed to this object (yet)
        }

        private void ApplyTurnOnClient(int firstPlayerNumber)
        {
            if (GameControllerNew.instance == null) return;
            if (IsMultiSeatTable)
            {
                GameControllerNew.instance.ApplySeatTurn(firstPlayerNumber);
                FirstTurnPlayer?.Invoke(firstPlayerNumber);
                return;
            }

            // Reset timers on all clients
            GameControllerNew.instance.Player1TimerImage.gameObject.SetActive(false);
            GameControllerNew.instance.Player2TimerImage.gameObject.SetActive(false);

            // Show timer for the player whose turn it is
            if (firstPlayerNumber == 0)
            {
                GameControllerNew.instance.Player1TimerImage.gameObject.SetActive(true);
                GameControllerNew.instance.Player1TimerImage.fillAmount = 0;
            }
            else
            {
                GameControllerNew.instance.Player2TimerImage.gameObject.SetActive(true);
                GameControllerNew.instance.Player2TimerImage.fillAmount = 0;
            }

            FirstTurnPlayer?.Invoke(firstPlayerNumber);

            // ❌ Remove this - Timer ab continuously chal raha hai
            // if (isServer && gameInProgress)
            // {
            //     ServerStartTimer();
            // }
        }


        [ClientRpc]
        void RpcStartGame()
        {
            Debug.Log("🚀 [Client] Game starting!");
            StartGame?.Invoke();
        }

        [Command(requiresAuthority = false)]
        public void CmdMovePlayern(int diceNumber, string playerID, NetworkConnectionToClient sender = null)
        {
            if (serverResultDeclared || serverMoveInProgress || !gameInProgress ||
                !TryResolveConnection(sender, out string authoritativePlayerId, out int playerIndex))
                return;
            if (playerIndex != currentTurnPlayerNumber)
            {
                Debug.LogWarning($"[SnakeServerResult] Out-of-turn move rejected from Player {playerIndex + 1}.");
                MatchFlow.Log("Snake & Ladder", $"roll from {FlowWho(playerIndex)} rejected — not their turn");
                MatchFlow.Flag("Snake & Ladder", authoritativePlayerId, "out_of_turn", "rolled while it was the opponent's turn");
                return;
            }
            if (diceNumber < 1 || diceNumber > 6)
            {
                Debug.LogWarning($"[SnakeServerResult] Invalid dice value rejected: {diceNumber}.");
                // The real app always sends 1–6 (and the server rolls its own die anyway): anything else is a modified client.
                MatchFlow.Flag("Snake & Ladder", authoritativePlayerId, "tampered_request", $"sent dice value {diceNumber}");
                return;
            }

            // The caller cannot select which token moves.
            ServerRoll(playerIndex, authoritativePlayerId, auto: false);
        }

        /// <summary>Server: rolls the die for <paramref name="playerIndex"/> and walks their token, the same for a tap and
        /// for a turn whose time ran out (<paramref name="auto"/>).</summary>
        [Server]
        void ServerRoll(int playerIndex, string playerID, bool auto)
        {
            int diceNumber = UnityEngine.Random.Range(1, 7);
            serverMoveInProgress = true;
            if (IsMultiSeatTable && seatRules != null) seatRules.Rolled(playerIndex);
            Debug.Log($"[SnakeServerResult] Server rolled {diceNumber} for Player {playerIndex + 1}{(auto ? " (auto: turn time ran out)" : "")}.");
            if (auto) MatchFlow.Log("Snake & Ladder", $"turn timer ran out for {FlowWho(playerIndex)} — auto roll {diceNumber}");

            // Stop server timer while move animation is in progress to prevent double-turn
            if (isTimerRunning)
                ServerStopTimerCompletely();

            RollDiceNetwork(playerID, diceNumber);
            if (!IsMultiSeatTable) pendingTurn = (playerIndex, playerID, diceNumber, auto);   // sent as a turn once the token stands

            // QA 8 Dec ("the turn timer is still 17 s"): the turn is 15 s, but a turn that ran out still waited the 2 s dice
            // pause before the token moved - 17 s from the start of the turn to the move. An automatic roll now moves
            // after a short pause (the dice still shows its face), so the turn ends at about 15 s.
            GameControllerNew.instance.NextMovePause = auto ? GameControllerNew.AutoRollMovePause : GameControllerNew.DiceMovePause;
            StartCoroutine(GameControllerNew.instance.MovePlayer(playerID, diceNumber));
        }

        // A tournament's turns (TournamentTurns): the roll, and both squares after the move. Seat 0 is the creator (PlayerA).
        (int seat, string id, int die, bool auto)? pendingTurn;

        [Server]
        void ServerRecordTurn()
        {
            if (pendingTurn == null || GameControllerNew.instance == null) return;
            var t = pendingTurn.Value;
            pendingTurn = null;
            var gc = GameControllerNew.instance;
            TournamentTurns.Add(t.seat, t.id, "ROLL", new JObject { ["die"] = t.die, ["auto"] = t.auto },
                new JObject { ["positions"] = new JArray(gc.PlayerSquare(0), gc.PlayerSquare(1)), ["turn"] = 1 - t.seat });
        }

        // QA 7 Dec ("If a player misses his turn dice should auto roll and bead should move automatically"; "After skipping
        // 2 to 3 turns ... you lose because you have miss multiple turns, turns must be auto play"): a turn whose time runs
        // out is rolled by the server, as if the player had tapped. Nobody is put out for missed turns any more. A seat
        // that has dropped is still skipped (its 30 s grace runs); a 2-player turn clock is held while a player is away.
        [Server]
        void ServerAutoRoll()
        {
            int seat = currentTurnPlayerNumber;
            string id = IsMultiSeatTable ? MatchSeats.Current.IdOf(seat)
                      : NetworkGameManager.Instance == null ? null
                      : seat == 0 ? NetworkGameManager.Instance.creatorData?.playerId
                      : NetworkGameManager.Instance.joinerData?.playerId;
            if (serverResultDeclared || serverMoveInProgress || !gameInProgress || string.IsNullOrEmpty(id))
            {
                MatchFlow.Log("Snake & Ladder", $"turn timer ran out for {FlowWho(seat)} — no auto roll (player unknown or a move is on)");
                if (IsMultiSeatTable) { ServerPassSeatTurn(); return; }
                currentTurnPlayerNumber = currentTurnPlayerNumber == 0 ? 1 : 0;
                currentTimer = timerDuration;
                MatchFlow.Log("Snake & Ladder", $"turn → {FlowWho(currentTurnPlayerNumber)}");
                RpcNotifyFirstTurn(currentTurnPlayerNumber);
                return;
            }
            ServerRoll(seat, id, auto: true);
        }
        [ClientRpc]
        public void RollDiceNetwork(string playernumber, int turnNumber)
        {
            if (IsMultiSeatTable)
            {
                // N seats: one shared dice (mine, the bottom panel) shows every roll.
                GameControllerNew.instance.player1Dice.AnimateDice(turnNumber);
                return;
            }
            bool isfirstplayer = playernumber == NetworkGameManager.Instance.creatorData.playerId;
            Debug.Log("RollDiceNetwork " + playernumber + "  " + turnNumber + " isfirstplayer " + isfirstplayer);
            if (isfirstplayer)
            {
                GameControllerNew.instance.player1Dice.AnimateDice(turnNumber);
            }
            else
            {
                GameControllerNew.instance.player2Dice.AnimateDice(turnNumber);
            }
        }

        // ========== CLEANUP ==========

        [Command(requiresAuthority = false)]
        public void CmdPlayerFinished(string ignoredPlayerId, NetworkConnectionToClient sender = null)
        {
            if (!TryResolveConnection(sender, out string authoritativePlayerId, out _))
                return;

            Debug.Log("[SnakeServerResult] Client finish request received; validating server board.");
            if (!serverResultDeclared) MatchFlow.Log("Snake & Ladder", $"{MatchFlow.Who(authoritativePlayerId)} claims to have reached 100 — checking board");
            ServerDeclareBoardWinner(authoritativePlayerId);
        }

        [ClientRpc]
        public void RpcActivateUIAndHandleResult(bool didWin, string playerId)
        {
            ShowServerWinner(playerId);
        }
         [Command(requiresAuthority = false)]
        public void CmdTimerEnd(string ignoredPlayerId)
        {
            Debug.LogWarning("[SnakeServerResult] Legacy client timer result ignored; the server timer owns the result.");
        }

        [ClientRpc]
        public void RpcTimerEnd(bool didWin, string playerId)
        {
            ShowServerWinner(playerId);
        }

        // ═══════════════════════ N-PLAYER SEATS (MaxPlayers 3–4, snake-ladder-4-player plan) ═══════════════════════
        // Seat = the deployment's Seats order (MatchSeats). One token per seat (player-1 prefab on even seats, player-2 on
        // odd seats; phones tint seats 2–3), a random first seat, turns in seat order, a turn whose time runs out is rolled by
        // the server (QA 7 Dec), Leave = out and forfeit, a drop gets 30 s then out, a second drop = out (QA 7 Dec), the last seat playing wins, reaching
        // 100 wins, at time-out the furthest token wins. One result, through ServerSubmitWinner.

        public const int SeatPlaying = 0, SeatLeft = 1, SeatAbandoned = 2, SeatEliminated = 3;
        /// <summary>Out for disconnecting too often (<see cref="SeatDisconnectLimit"/>); SeatAbandoned is the 30 s drop.</summary>
        public const int SeatKicked = 4;

        /// <summary>The seat no longer plays (left, away too long, out on missed turns, reconnected too often).</summary>
        public static bool IsOut(int state) => state != SeatPlaying;

        [System.Serializable]
        public struct SnakeSeatInfo
        {
            public int seat;
            public string playerId;
            public string name;
            public int state;
            public bool connected;
        }

        /// <summary>2 for a normal match; 3–4 when the deployment seats more players.</summary>
        [SyncVar] public int seatCount = 2;
        public readonly SyncList<SnakeSeatInfo> seatList = new SyncList<SnakeSeatInfo>();

        /// <summary>This table has more than 2 seats (phones and server).</summary>
        public static bool IsMultiSeatTable => Instance != null && Instance.seatCount > 2;
        bool IMultiSeatTable.IsMultiSeat => seatCount > 2;

        const float SeatDropGraceSeconds = 30f;
        /// <summary>The drop that puts a seat out (QA 7 Dec: "after first disconnection a player can join back within allowed
        /// time. for 2nd time disconnection he is considered lost"; "Still allowing players to disconnect/reconnect more
        /// times"). Was 5 reconnects.</summary>
        // The disconnection that puts a seat out (Arjun's "Player side changes" 16 Dec, 10: the panel's per-game, per-country limit
        // reaches the server as DisconnectLimit; a player is out once the count goes over it). Without a value from the panel,
        // QA 7 Dec's rule: a 2nd disconnection loses.
        public static int SeatDisconnectLimit
        {
            get
            {
                string v = null;
                try { v = System.Environment.GetEnvironmentVariable("DisconnectLimit"); } catch (System.Exception) { }
                // Arjun 16 Dec, 10: DisconnectLimit "0" (or empty) = no limit. Only a server the backend gives no
                // DisconnectLimit at all keeps QA 7 Dec's rule (a 2nd disconnection loses).
                if (v == null) return 2;
                v = v.Trim();
                if (v.Length == 0) return int.MaxValue;
                return int.TryParse(v, out int limit) ? (limit > 0 ? limit + 1 : int.MaxValue) : 2;
            }
        }
        readonly HashSet<int> seatFirstSeen = new HashSet<int>();
        SnakeSeatRules seatRules;
        readonly GameObject[] seatTokens = new GameObject[4];
        readonly Dictionary<int, Coroutine> seatDropTimers = new Dictionary<int, Coroutine>();
        readonly Dictionary<int, int> seatDrops = new Dictionary<int, int>();
        // QA 9 Dec ("after the 30 s it says too many disconnections"; "players can still disconnect many times"): a seat
        // back for less than SeatShortStaySeconds that drops again is still the same disconnection - the phone's reconnect
        // loop can connect and lose the link several times on a bad network. Such a drop is not counted again, and the
        // 30 s grace runs on from the first drop instead of starting again (it used to restart on every drop).
        // 12 s (was 5): the phone's Wi-Fi often takes over from mobile data a few seconds after the network is back, and the
        // connection has to be made once more (QA 10 Dec). The 30 s keep running from the first silence, so it buys no time.
        const float SeatShortStaySeconds = 12f;
        readonly Dictionary<int, float> seatBackAt = new Dictionary<int, float>();
        readonly Dictionary<int, float> seatAwaySince = new Dictionary<int, float>();

        public override void OnStartServer()
        {
            base.OnStartServer();
            // A tournament's own turn length (admin panel, env TurnSeconds); the phones take it from the tournament's page.
            timerDuration = TournamentSeats.TurnSeconds(TurnSeconds);
            if (timerDuration != TurnSeconds) Debug.Log($"[Tournament] turn {timerDuration:0.#} s (admin panel)");
            if (!MatchSeats.Active) return;
            var t = MatchSeats.Current;
            seatCount = t.Count;
            seatList.Clear();
            for (int s = 0; s < t.Count; s++)
                seatList.Add(new SnakeSeatInfo { seat = s, playerId = t.IdOf(s), name = t.NameOf(s) ?? "", state = SeatPlaying, connected = t.IsConnected(s) });
            Debug.Log($"[Seats] Snake & Ladder table for {t.Count} players.");
        }

        void OnDestroy() => MultiSeatTable.Unregister(this);

        GameObject SeatToken(int seat) => seat >= 0 && seat < seatTokens.Length ? seatTokens[seat] : null;

        int SpawnedSeatTokens()
        {
            int n = 0;
            for (int s = 0; s < seatCount; s++) if (seatTokens[s] != null) n++;
            return n;
        }

        bool AllSeatTokensSpawned() => SpawnedSeatTokens() == seatCount;

        string FlowPlayers()
        {
            var names = new List<string>();
            for (int s = 0; s < seatCount; s++) names.Add($"{FlowWho(s)} (seat {s + 1})");
            return string.Join(", ", names);
        }

        // Client 30 Nov ("bead is moving with jerking"): the token prefabs send their NetworkTransform every 0.1 s, but the
        // phones size their interpolation buffer from the client send rate (30 a second). Each 0.1 s gap ran the buffer
        // dry, so the token stopped and then jumped to the next sample: a stutter on every square of a move. The tokens
        // now go out at the phones' rate. onlySyncOnChange stays on, so an idle token still sends nothing.
        const float TokenSyncInterval = 1f / 30f;

        static void SmoothTokenSync(GameObject token)
        {
            foreach (NetworkTransformBase nt in token.GetComponentsInChildren<NetworkTransformBase>(true))
                nt.syncInterval = TokenSyncInterval;
        }

        [Server]
        void ServerSpawnSeatToken(int seat, string playerID)
        {
            if (seat < 0 || seat >= seatCount || seatTokens[seat] != null) return;
            GameObject prefab = seat % 2 == 0 ? player1NetworkPrefab : player2NetworkPrefab;
            if (prefab == null) { Debug.LogError($"[Seats] Token prefab missing for seat {seat}."); return; }
            GameObject token = Instantiate(prefab);
            SmoothTokenSync(token);
            NetworkServer.Spawn(token);
            token.GetComponent<SnakePlayerRef>().playerID = playerID;
            seatTokens[seat] = token;
            GameControllerNew.instance.SetSeatToken(seat, token.transform);
            ServerSetSeat(seat, connected: true);
            Debug.Log($"[Seats] Token for seat {seat} ({playerID}) spawned ({SpawnedSeatTokens()}/{seatCount}).");
        }

        [Server]
        void ServerSetSeat(int seat, int? state = null, bool? connected = null)
        {
            if (seat < 0 || seat >= seatList.Count) return;
            var info = seatList[seat];
            if (state.HasValue) info.state = state.Value;
            if (connected.HasValue) info.connected = connected.Value;
            string name = MatchSeats.Current.NameOf(seat);
            if (!string.IsNullOrEmpty(name)) info.name = name;
            seatList[seat] = info;
        }

        /// <summary>Server: the token of <paramref name="seat"/> now stands on <paramref name="square"/>.</summary>
        [Server]
        public void ServerSeatMoved(int seat, int square)
        {
            if (seatRules != null && seat >= 0 && seat < seatRules.Seats) seatRules.Moved(seat, square);
        }

        /// <summary>Server: the move is over; the next seat still playing (and connected) gets the turn.</summary>
        [Server]
        public void ServerPassSeatTurn()
        {
            serverMoveInProgress = false;
            if (seatRules == null || serverResultDeclared) return;
            int next = NextConnectedSeat();
            if (next < 0) return;
            seatRules.Turn = next;
            currentTurnPlayerNumber = next;
            currentTimer = timerDuration;
            isTimerRunning = true;
            MatchFlow.Log("Snake & Ladder", $"turn → {FlowWho(next)}");
            RpcNotifyFirstTurn(next);
        }

        // The next seat still playing; an away seat (dropped or silent) is skipped while another is here (its 30 s grace runs).
        int NextConnectedSeat()
        {
            int fallback = -1;
            for (int i = 1; i <= seatRules.Seats; i++)
            {
                int s = (seatRules.Turn + i) % seatRules.Seats;
                if (!seatRules.IsPlaying(s)) continue;
                if (SeatHere(s)) return s;
                if (fallback < 0) fallback = s;
            }
            return fallback;
        }

        /// <summary>Seat <paramref name="seat"/> is out: its token leaves the board, its turns are skipped, the others
        /// play on. The last seat still playing wins.</summary>
        [Server]
        void ServerSeatOut(int seat, int state, string why, bool alreadyOut = false)
        {
            if (serverResultDeclared || seat < 0 || seat >= seatCount) return;
            if (seatRules == null)
            {
                MatchFlow.Log("Snake & Ladder", $"{FlowWho(seat)} {why} before the start");
                ServerSetSeat(seat, state: state);
                RpcSeatState(seat, state);
                return;
            }
            SnakeSeatRules.State rule = state == SeatLeft ? SnakeSeatRules.State.Left
                                      : state == SeatAbandoned || state == SeatKicked ? SnakeSeatRules.State.Abandoned
                                      : SnakeSeatRules.State.Eliminated;
            if (!alreadyOut && !seatRules.Out(seat, rule)) return;

            bool hadTurn = currentTurnPlayerNumber == seat;
            ServerSetSeat(seat, state: state);
            RpcSeatState(seat, state);
            MatchFlow.Log("Snake & Ladder", $"{FlowWho(seat)} {why} — out ({seatRules.PlayingCount} still playing)");
            // Its token is walking: that walk ends here with the token, so nothing else would pass the turn (10 Dec).
            bool walking = GameControllerNew.instance != null && GameControllerNew.instance.StopSeatWalk(seat);
            if (seatTokens[seat] != null)
            {
                GameControllerNew.instance.SetSeatToken(seat, null);
                NetworkServer.Destroy(seatTokens[seat]);
                seatTokens[seat] = null;
                GameControllerNew.instance.ServerLayoutSeatTokens();
            }

            int last = seatRules.LastPlaying();
            if (last >= 0)
            {
                ServerSubmitWinner(MatchSeats.Current.IdOf(last));
                return;
            }
            if (walking || hadTurn && !serverMoveInProgress) ServerPassSeatTurn();
        }

        // ── A seat's time away ──────────────────────────────────────────────────────────────────────────────────
        // QA 10 Dec ("the game still allows players to disconnect multiple times"; "a player was disconnected for about
        // 41 s and rejoined"): only a drop the transport saw was counted, and the transport gives a lost phone up after
        // ~20 s. So a cut shorter than that was never counted, and the 30 s started ~20 s late (up to 50 s away). As on
        // the 4-player Ludo table, a phone silent for SilentSeconds is away: one count per time away whichever way it
        // was noticed (silence, the drop, a reconnect), and the 30 s run from the last thing heard from the phone.

        const float SilentSeconds = 5f, BackSteadySeconds = 1.5f;
        readonly HashSet<int> seatAway = new HashSet<int>();
        readonly Dictionary<int, float> seatHeardSince = new Dictionary<int, float>();

        bool SeatHere(int seat) => MatchSeats.Current.IsConnected(seat) && !seatAway.Contains(seat);

        // IMultiSeatTable: shared networking reports seat events here while the Snake scene runs.
        public void ServerSeatConnected(int seat)
        {
            float now = Time.unscaledTime;
            bool hadBack = seatBackAt.TryGetValue(seat, out float prevBack);
            bool first = seatFirstSeen.Add(seat);   // a seat's first connection is not a reconnect (QA 19-21 Oct)
            seatHeardSince.Remove(seat);
            if (!hasGameStarted || seatRules == null || !seatRules.IsPlaying(seat) || first)
            {
                ServerStopSeatGrace(seat);
                seatAway.Remove(seat);
                seatBackAt[seat] = now;
                ServerSetSeat(seat, connected: true);
                return;
            }
            // A new connection with no silence or drop noticed before it is a time away all the same - unless the last one is
            // under SeatShortStaySeconds old (a phone whose network comes back connects several times in a second or two).
            if (!seatAway.Contains(seat))
            {
                if (hadBack && now - prevBack < SeatShortStaySeconds)
                    MatchFlow.Log("Snake & Ladder", $"{FlowWho(seat)} connected again {now - prevBack:0.0} s after its last connection — the same disconnection");
                else if (!ServerSeatAway(seat, "came back on a new connection", 0f))
                    return;
            }
            ServerSeatReturned(seat, "reconnected");
            ServerSetSeat(seat, connected: true);
        }

        public void ServerSeatDisconnected(int seat)
        {
            seatHeardSince.Remove(seat);
            ServerSetSeat(seat, connected: false);
            if (serverResultDeclared || seatRules == null || !seatRules.IsPlaying(seat)) return;
            if (seatAway.Contains(seat))   // it went silent first: the same time away, its 30 s are running
            {
                MatchFlow.Log("Snake & Ladder", $"{FlowWho(seat)}: connection closed (already away)");
                return;
            }
            ServerSeatAway(seat, "dropped", 0f);
        }

        /// <summary>Server: seat <paramref name="seat"/> is away, last heard <paramref name="quiet"/> seconds ago. Its 2nd time
        /// away puts it out (false); else its turns are skipped and it has SeatDropGraceSeconds from then to come back.</summary>
        [Server]
        bool ServerSeatAway(int seat, string why, float quiet, bool counted = true)
        {
            if (!seatAway.Add(seat)) return true;
            float since = Time.unscaledTime - quiet;
            // Away again within SeatShortStaySeconds of its return: still the same time away, and the same 30 s (9 Dec).
            bool same = seatAwaySince.TryGetValue(seat, out float firstAway)
                        && seatBackAt.TryGetValue(seat, out float backAt) && backAt >= firstAway && since - backAt < SeatShortStaySeconds;
            if (!same) seatAwaySince[seat] = firstAway = since;
            float grace = Mathf.Max(0f, SeatDropGraceSeconds - (Time.unscaledTime - firstAway));
            ServerSetSeat(seat, connected: false);

            if (!counted)
                MatchFlow.Log("Snake & Ladder", $"{FlowWho(seat)} {why} — not counted, seat kept for {grace:0} s");
            else if (same)
                MatchFlow.Log("Snake & Ladder", $"{FlowWho(seat)} {why} again just after coming back — the same disconnection, {grace:0} s left");
            else
            {
                int n = seatDrops.TryGetValue(seat, out int c) ? c + 1 : 1;
                seatDrops[seat] = n;
                if (n >= SeatDisconnectLimit)
                {
                    seatAway.Remove(seat);
                    ServerStopSeatGrace(seat);
                    ServerSeatOut(seat, SeatKicked, $"{why} — disconnection {n} (limit {SeatDisconnectLimit})");
                    return false;
                }
                MatchFlow.Log("Snake & Ladder", $"{FlowWho(seat)} {why} — disconnection {n} of {SeatDisconnectLimit - 1} allowed, seat kept for {grace:0} s");
            }
            ServerStopSeatGrace(seat);
            seatDropTimers[seat] = StartCoroutine(SeatDropTimer(seat, grace));
            if (currentTurnPlayerNumber == seat && !serverMoveInProgress) ServerPassSeatTurn();
            return true;
        }

        [Server]
        void ServerSeatReturned(int seat, string how)
        {
            ServerStopSeatGrace(seat);
            seatHeardSince.Remove(seat);
            seatBackAt[seat] = Time.unscaledTime;
            if (!seatAway.Remove(seat)) return;
            if (MatchSeats.Current.IsConnected(seat)) ServerSetSeat(seat, connected: true);
            float away = seatAwaySince.TryGetValue(seat, out float since) ? Time.unscaledTime - since : 0f;
            MatchFlow.Log("Snake & Ladder", $"{FlowWho(seat)} is back ({how}) after {away:0} s");
            nextTimerSyncAt = 0f;
        }

        void ServerStopSeatGrace(int seat)
        {
            if (seatDropTimers.TryGetValue(seat, out Coroutine timer) && timer != null) StopCoroutine(timer);
            seatDropTimers.Remove(seat);
        }

        IEnumerator SeatDropTimer(int seat, float seconds)
        {
            yield return new WaitForSecondsRealtime(seconds);
            seatDropTimers.Remove(seat);
            if (seatAway.Remove(seat))
                ServerSeatOut(seat, SeatAbandoned, $"did not come back within {SeatDropGraceSeconds:0} s");
        }

        /// <summary>Server, every frame: a seat's phone that stopped talking is away after SilentSeconds, and back once it is
        /// heard steadily for BackSteadySeconds on the same connection. (The phone's Mirror pings many times a second; one
        /// that is loading a scene is not ready and is skipped.)</summary>
        [Server]
        void ServerWatchSilence()
        {
            if (!MatchSeats.Active || !hasGameStarted || seatRules == null || serverResultDeclared) return;
            for (int seat = 0; seat < seatRules.Seats; seat++)
            {
                if (!seatRules.IsPlaying(seat)) continue;
                // Lost while the phones were still joining: not counted (9 Dec), but its 30 s run from the start.
                if (!MatchSeats.Current.IsConnected(seat) && !seatAway.Contains(seat))
                    ServerSeatAway(seat, "is not connected at the start", 0f, counted: false);
                NetworkConnectionToClient conn = SeatConnection(seat);
                if (conn == null || !conn.isReady || conn.identity == null) continue;
                float quiet = Time.time - conn.lastMessageTime;
                if (quiet > SilentSeconds)
                {
                    seatHeardSince.Remove(seat);
                    if (!seatAway.Contains(seat)) ServerSeatAway(seat, $"silent for {quiet:0} s", quiet);
                    if (serverResultDeclared) return;
                }
                else if (seatAway.Contains(seat))
                {
                    if (quiet >= 1f) { seatHeardSince.Remove(seat); continue; }
                    if (!seatHeardSince.TryGetValue(seat, out float since)) { seatHeardSince[seat] = Time.unscaledTime; continue; }
                    if (Time.unscaledTime - since >= BackSteadySeconds) ServerSeatReturned(seat, "network back");
                }
            }
        }

        static NetworkConnectionToClient SeatConnection(int seat)
        {
            foreach (NetworkConnectionToClient conn in NetworkServer.connections.Values)
                if (conn != null && !(conn is LocalConnectionToClient) && MatchSeats.Current.SeatOfConnection(conn.connectionId) == seat) return conn;
            return null;
        }

        public void ServerSeatLeft(int seat, string why) => ServerSeatOut(seat, SeatLeft, why);

        [ClientRpc]
        void RpcSeatState(int seat, int state)
        {
            if (GameControllerNew.instance != null) GameControllerNew.instance.RefreshSeatBar();
        }

        /// <summary>Phones: the N-seat result panel (place, colour, name, square, state, coins).</summary>
        void ShowSeatResult(string winnerId)
        {
            ResultManager.isGameFinished = true;
            var gc = GameControllerNew.instance;
            var rows = new List<(MultiSeatResult.Row row, int square, bool gone)>();
            for (int s = 0; s < seatList.Count; s++)
            {
                var info = seatList[s];
                int square = gc != null ? gc.SeatSquareOnScreen(s) : 0;
                bool gone = info.state != SeatPlaying;
                rows.Add((new MultiSeatResult.Row
                {
                    seat = s,
                    id = info.playerId,
                    name = string.IsNullOrEmpty(info.name) ? "Player " + (s + 1) : info.name,
                    detail = gone ? "" : $"square {square}",
                    state = info.playerId == winnerId ? "winner"
                          : info.state == SeatLeft ? "left"
                          : info.state == SeatAbandoned ? "disconnected"
                          : info.state == SeatKicked ? "lost (too many disconnections)"
                          : info.state == SeatEliminated ? "out (missed turns)" : "playing",
                }, square, gone));
            }
            rows.Sort((a, b) =>
            {
                if (a.row.id == winnerId) return -1;
                if (b.row.id == winnerId) return 1;
                if (a.gone != b.gone) return a.gone ? 1 : -1;
                int c = b.square.CompareTo(a.square);
                return c != 0 ? c : a.row.seat.CompareTo(b.row.seat);
            });
            string reason = gc != null && gc.SeatSquareOnScreen(MatchSeatIndex(winnerId)) >= 100 ? "Reached 100"
                          : remainingTime <= 0 ? "Time over - furthest token wins" : "Last player at the table";
            MultiSeatResult.Show(rows.ConvertAll(r => r.row), winnerId, reason, GameControllerNew.SeatColours);
        }

        /// <summary>Seat of <paramref name="playerId"/> from the synced seat list (phones), or -1.</summary>
        public int MatchSeatIndex(string playerId)
        {
            for (int s = 0; s < seatList.Count; s++) if (seatList[s].playerId == playerId) return s;
            return -1;
        }
    }
}
