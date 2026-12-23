using BEKStudio;
using Mirror;
using Shapes2D;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Twelve;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityExtensions;

public class CarromNetworkManager : NetworkBehaviour
{
    public static CarromNetworkManager instance;
    public int currentPlayerIndex = 0;
    public GameObject playerPuck;
    public List<NetworkConnectionToClient> players = new List<NetworkConnectionToClient>();
    [SyncVar]
    public string CurrentpuckTag;
    public bool playersSet = false;
    private float timer = 0f;

    [SerializeField] private float totalTime = Constants.PLAY_TIME_FOR_PLAYER; // or set desired default
    private Coroutine timerCoroutine = null;
    private bool isTimerRunning = false;

    // Server-only: who took the most recent shot. The shot-path turn switch must move
    // the turn FROM the shooter — not from whatever PlayercurrentTurnId holds once the
    // settle logic runs, because the shooter-client's racing Cmd may have switched it already.
    private string lastShooterId;

    // Set by the server when the match concludes (win/lose/disconnect-forfeit).
    // Synced so client-side Rpc handlers can also bail out instead of cycling
    // the turn timer or running another turn switch on top of the result UI.
    [SyncVar]
    public bool gameEnded;

    [Server]
    public void StopAllTurnLogic()
    {
        if (gameEnded) return;
        gameEnded = true;
        if (timerCoroutine != null)
        {
            StopCoroutine(timerCoroutine);
            timerCoroutine = null;
        }
        isTimerRunning = false;
        StopShotWatchdog();
    }

    // QA 29 Oct ("game got stuck on the second turn, app restart needed"): a shot stops the turn timer, and only the
    // turn that follows the settle re-arms it. If the server's settle never finished (WaitForPucks waiting on a coin
    // that never reports stopped) or its switch failed, nothing ever moved again on either phone. This watchdog passes
    // the turn on when no turn has started within StalledShotSeconds of a shot. Time with a player gone is not counted.
    private Coroutine shotWatchdog;
    private const float StalledShotSeconds = 20f;

    [Server]
    private void StartShotWatchdog(string shooterId)
    {
        StopShotWatchdog();
        if (gameEnded || string.IsNullOrEmpty(shooterId)) return;
        shotWatchdog = StartCoroutine(ShotWatchdog(shooterId));
    }

    [Server]
    private void StopShotWatchdog()
    {
        if (shotWatchdog == null) return;
        StopCoroutine(shotWatchdog);
        shotWatchdog = null;
    }

    [Server]
    private IEnumerator ShotWatchdog(string shooterId)
    {
        float waited = 0f;
        while (waited < StalledShotSeconds)
        {
            if (gameEnded) { shotWatchdog = null; yield break; }
            // QA 3 Nov: IsPaused no longer stops this clock. The settle does not depend on the pause, so a shot that has
            // not settled in 20 s with both phones connected is stuck either way - and a pause flag left set (a resume
            // sent on a dead connection) froze this watchdog together with the turn timer: "stuck after the first turn".
            NetworkGameManager ngm = NetworkGameManager.Instance;
            if (ngm == null || ngm.currentPlayerCount >= 2 || NetworkServer.connections.Count >= 2) waited += Time.unscaledDeltaTime;
            yield return null;
        }
        shotWatchdog = null;   // before any switch: StartTurnTimer stops the watchdog, and this is it
        if (gameEnded || isTimerRunning || PlayercurrentTurnId != shooterId) yield break;

        Debug.LogError($"[Carrom][Server] Shot by {shooterId} did not settle within {StalledShotSeconds:0} s — passing the turn on.");
        MatchFlow.Log("Carrom", $"shot by {MatchFlow.Who(shooterId)} did not settle in {StalledShotSeconds:0} s — turn passed on");
        ServerSwitchTurnAfterShot();
        // The switch can fail (no player data yet); keep the match moving with the current holder's timer then.
        if (!gameEnded && !isTimerRunning && !string.IsNullOrEmpty(PlayercurrentTurnId))
            StartTurnTimer(PlayercurrentTurnId);
    }
    [SyncVar(hook = nameof(onTurnChanged))]
    public string currentNetworkTurn = string.Empty;
    #region Game Timer Syncing
    [Header("UI Timer")]
    //public TextMeshProUGUI countDownGameTimer;

    [Header("Countdown Settings")]
    [SyncVar(hook = nameof(OnTimeChanged))]
    public int remainingTime = 600; // server owns this

    public int remainingminutes;
    public int remainingseconds;

    private Coroutine countdownCoroutine;
    private Coroutine initialTurnCoroutine;

    [Server]
    private IEnumerator ServerCountdown()
    {
        remainingTime = MatchLifetime.Clock(AiSeat.MatchSeconds(600));   // the panel's minutes; a tournament keeps its own match time, else 10 minutes
        Debug.Log("Server Countdown Started." + remainingTime);
        while (remainingTime > 0)
        {
            if (gameEnded) yield break;
            // QA 6 Nov ("the game timer must stop immediately when the waiting panel timer runs out"): held while a player
            // is away (AwayClock, from 5 s of silence) or dropped, not only while paused - the phones freeze it then too.
            NetworkGameManager countdownNgm = NetworkGameManager.Instance;
            if (countdownNgm != null && !countdownNgm.IsPaused && countdownNgm.currentPlayerCount >= 2 && !AwayClock.Running)
                remainingTime--; // SyncVar updates all clients automatically
            remainingTime = MatchLifetime.Cap(remainingTime);   // a pause never carries it past the server's own life
            yield return new WaitForSeconds(1f);
        }
        if (gameEnded) yield break;
        // Winner by the board: the creator plays White (home score), the joiner Black (away score) — see the colour
        // rule further down. NetworkGameManager's creator/joiner Scores are never updated by Carrom, so they always
        // said 0–0 and the creator won every timed-out match.
        // QA 11 Dec (Carrom draw payout, Wasi's app-side change ported 13 Dec): a level board settled as "creator wins the
        // tie" (the creator got the pot, the joiner lost the stake) while both phones showed DRAW / "Bet Returned" from
        // the same level scores. Outside a tournament a level board is now a draw (both stakes back); a tournament match
        // still needs one winner, so there the tie stays with the creator (seat 0), as DrawChallenge does too.
        int whiteScore = BEKStudio.GameController.currentHomeScore, blackScore = BEKStudio.GameController.currentAwayScore;
        bool levelBoard = whiteScore == blackScore;
        bool drawn = levelBoard && !TournamentSeats.Active;
        BEKStudio.GameController.Instance.gameWinner = drawn ? "draw"
            : blackScore > whiteScore ? NetworkGameManager.Instance.joinerData.playerId : NetworkGameManager.Instance.creatorData.playerId;
        MatchFlow.Log("Carrom", $"match time over — board {BEKStudio.GameController.FlowScores()}" + (drawn ? ", level — a draw" : levelBoard ? ", level — creator (seat 0) wins the tournament tie" : ""));
        MatchFlow.SendResult(BEKStudio.GameController.Instance.gameWinner, "match time over", BEKStudio.GameController.FlowScores());
        BEKStudio.GameController.currentHomeScore = 0;
        BEKStudio.GameController.currentAwayScore = 0;
        StopAllTurnLogic();
        ServerReportResult(BEKStudio.GameController.Instance.gameWinner, "match time over");
        RpcTimerEnded(BEKStudio.GameController.Instance.gameWinner);
    }

    // This runs on all clients whenever remainingTime changes
    private void OnTimeChanged(int oldTime, int newTime)
    {
        remainingminutes = Mathf.FloorToInt(newTime / 60);
        remainingseconds = Mathf.FloorToInt(newTime % 60);
        BEKStudio.GameController.Instance.countDownGameTimer.text = string.Format("{0:00}:{1:00}", remainingminutes, remainingseconds);

        if (newTime > 180)
            BEKStudio.GameController.Instance.countDownGameTimer.color = Color.green;
        else if (newTime > 60)
            BEKStudio.GameController.Instance.countDownGameTimer.color = Color.white;
        else
            BEKStudio.GameController.Instance.countDownGameTimer.color = Color.red;
    }

    [ClientRpc]
    private void RpcTimerEnded(string winnerID)
    {
        BEKStudio.GameController.Instance.countDownGameTimer.text = "00:00";
        BEKStudio.GameController.Instance.countDownGameTimer.color = Color.red;
        // _mainScript.NetworkWinner(winnerID, timerEnd: true);
        CmdGameStatelose(staticVariables.UserProfiledata.user._id);
    }
    #endregion
    void Awake()
    {
        instance = this;

    }

    // QA 29 Oct: instance outlived its match — the next match's scene objects saw the destroyed previous manager until
    // this one spawned. Null is what callers can test for.
    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    private void OnEnable()
    {

        MirrorNetwork.OnWinCall += AnnounceVictory;
        // MirrorNetwork.OnDirectWinWithoutInternet += DirectResult;
        // MirrorNetwork.OnGameStateChanged += _SnokerGameManager.PauseUnpauseGame;
    }

    private void OnDisable()
    {
        MirrorNetwork.OnWinCall -= AnnounceVictory;
        //MirrorNetwork.OnDirectWinWithoutInternet -= DirectResult;
        // MirrorNetwork.OnGameStateChanged -= _SnokerGameManager.PauseUnpauseGame;
    }
    public void AnnounceVictory(string reason)
    {
        // OnWinCall fires on the local (still-connected) player when the
        // 30 s waiting-panel timeout expires. Notify the server so both
        // clients receive the win Rpc and spawn the result UI — without
        // this the opponent never sees the Lose screen when they reconnect.
        // Mirrors 12 Beads' AnnounceWinner -> CmdWinPlayer pattern.
        CmdAnnounceDisconnectWin(staticVariables.UserProfiledata.user._id.ToString());
    }

    [Command(requiresAuthority = false)]
    public void CmdAnnounceDisconnectWin(string winnerId)
    {
        // Any client could freeze a live match with this. Accept it only when the opponent really is gone (or announced
        // leaving), and report the result so the match is settled, not just shown.
        string claimed = PlayerId.Normalize(winnerId);
        if (claimed.Length == 0) return;
        ClaimedWinGuard.Accept(claimed, "Carrom", "opponent disconnected", () => ServerAnnounceDisconnectWin(winnerId));
    }

    [Server]
    private void ServerAnnounceDisconnectWin(string winnerId)
    {
        ServerReportResult(winnerId, "opponent disconnected");
        MatchFlow.Log("Carrom", $"opponent of {MatchFlow.Who(winnerId)} disconnected and did not return");
        MatchFlow.SendResult(winnerId, "opponent disconnected", BEKStudio.GameController.FlowScores());
        StopAllTurnLogic();
        RpcHandleDisconnectWin(winnerId);
        this.Delay(1, () =>
        {
            if (MirrorNetwork.Instance != null
                && MirrorNetwork.Instance.edgegapAPIClient != null
                && NetworkGameManager.Instance != null)
            {
                MirrorNetwork.Instance.edgegapAPIClient.CleanupServer(
                    NetworkGameManager.Instance.currentServerRequestId);
            }
        });
    }

    [ClientRpc]
    public void RpcHandleDisconnectWin(string winnerId)
    {
        if (ResultManager.GameSpawnedFinished) return;
        ResultManager.GameSpawnedFinished = true;
        GameObject prefab = Resources.Load<GameObject>("WinLoseGameManager");
        if (prefab == null)
        {
            Debug.LogError("WinLose GameManager prefab not found!");
            return;
        }
        // HandleGameResultAltMultiplayer compares winnerId against the local
        // user id to decide Win vs Lose, so the same Rpc payload correctly
        // shows the Win UI on the winner and the Lose UI on the opponent.
        var go = Instantiate(prefab, Vector3.zero, Quaternion.identity);
        go.GetComponent<ResultManager>().HandleGameResultAltMultiplayer(true, winnerId);
    }
    public void onTurnChanged(string oldVal, string newVal)
    {
        if (BEKStudio.GameController.isGameStarted)
        {
            this.Delay(2, () =>
            {
                CmdSetGameValuesFromServer();
            });
        }
    }
    [Command(requiresAuthority = false)]
    public void CmdSetGameValuesFromServer()
    {
        Rpc_ShowPlayer();
        string[] homeNames = BEKStudio.GameController.Instance.homePucksCollected.Select(go => go.name).ToArray();
        string[] awayNames = BEKStudio.GameController.Instance.awayPucksCollected.Select(go => go.name).ToArray();
        RpcApplyDataFromServer(homeNames, awayNames, BEKStudio.GameController.currentHomeScore, BEKStudio.GameController.currentAwayScore);


    }
    [ClientRpc]
    public void RpcApplyDataFromServer(string[] Master, string[] Joiner, int masterCount, int joinerCount)
    {
        var controller = BEKStudio.GameController.Instance;
        controller.homePucksCollected.Clear();
        controller.awayPucksCollected.Clear();


        BEKStudio.GameController.currentHomeScore = masterCount;
        BEKStudio.GameController.currentAwayScore = joinerCount;
        BEKStudio.GameController.currentHomeScore.Show("Current Home Score:");
        BEKStudio.GameController.currentAwayScore.Show("Current Away Score:");

        // Reconstruct home pucks list
        foreach (string name in Master)
        {
            GameObject obj = controller.allPucks?.FirstOrDefault(
                    puck => puck != null && puck.name == name)?.gameObject
                ?? GameObject.Find(name);
            if (obj != null)
            {
                controller.homePucksCollected.Add(obj);
                RestoreCollectedPuckState(obj);
            }
            else
            {
                Debug.LogWarning($"GameObject '{name}' not found for homePucksCollected");
            }
        }

        // Reconstruct away pucks list
        foreach (string name in Joiner)
        {
            GameObject obj = controller.allPucks?.FirstOrDefault(
                    puck => puck != null && puck.name == name)?.gameObject
                ?? GameObject.Find(name);
            if (obj != null)
            {
                controller.awayPucksCollected.Add(obj);
                RestoreCollectedPuckState(obj);
            }
            else
            {
                Debug.LogWarning($"GameObject '{name}' not found for awayPucksCollected");
            }
        }
        controller.ScoreText();
    }

    private static void RestoreCollectedPuckState(GameObject obj)
    {
        var puck = obj != null ? obj.GetComponent<BEKStudio.Puck>() : null;
        if (puck == null)
        {
            Debug.LogWarning($"Collected carrom object '{obj?.name}' has no Puck component.");
            return;
        }

        // On reconnect the collected-name/score RPC can arrive before the puckInHole
        // SyncVars on the rebuilt scene. CheckTurn immediately runs HandleWorstCase,
        // which removes every collected item whose puckInHole is still false and then
        // recalculates the score back to zero. The server's collected lists are the
        // authoritative snapshot, so apply their physical/visual state before that pass.
        puck.OnDisableProperties(true);
    }
    void Start()
    {
        // QA 29 Oct: GameController.isGameStarted is read below as "this is a reconnect"; drop it first when it belongs
        // to an earlier match (it never used to be cleared, so every match after the first ran the reconnect path).
        BEKStudio.GameController.ForgetFinishedMatch();

        if (playerPuck == null)
        {
            // QA 3 Nov: null-safe - a striker spawned a frame later threw here and skipped the rest of Start
            // (the per-match flag reset below). Server code looks it up again when it needs it.
            var foundPuck = FindAnyObjectByType<PlayerPuck>();
            if (foundPuck != null) playerPuck = foundPuck.gameObject;
            Debug.LogWarning("PlayerPuck Found in Scene");
        }
        else
        {
            Debug.LogWarning("PlayerPuck not found in the scene.");
        }

        // A finished PREVIOUS match leaves ResultManager.isGameFinished == true (static).
        // The shared NetworkGameManager then refuses the waiting panel for carrom
        // (ShouldPauseGame -> false) and MirrorNetwork refuses to reconnect — so a disconnect
        // in the NEXT carrom match showed NO waiting panel, the 30s timer never ran, OnWinCall
        // never fired, and no win/lose result appeared. A carrom scene loading with
        // isGameStarted == false is a FRESH match: reset the per-match flags here.
        // (8-ball got the identical fix in MyEightBallNetwork.OnStartClient.)
        if (!BEKStudio.GameController.isGameStarted)
        {
            ResultManager.isGameFinished = false;
            ResultManager.GameSpawnedFinished = false;
        }
        clientStartDone = true;   // QA 3 Nov: a turn that arrived with the spawn is applied now (OnPlayerCurrentTurnIdChanged)

        // ---- RECONNECT RESYNC ----
        // GameController.isGameStarted is a static that survives the scene reload
        // triggered by Mirror's reconnect flow. On a fresh game start it is false
        // here and only set to true later (after the start banner). So this branch
        // uniquely identifies a reconnect — ask the server to push the current
        // turn state back so PlayerPuck.ResetPosition() runs with the correct
        // CurrentTurn and the striker snaps to the right Y.
        // Tester 26 Nov: a phone coming back takes no aim and shows no turn until the server's board snapshot is in
        // (CmdResyncTurnStateForReconnect sends it first). Given up on after a while (an older match server sends none).
        BoardSnapshotPending = BEKStudio.GameController.isGameStarted && !NetworkServer.active;
        if (BoardSnapshotPending)
            this.Delay(BoardSnapshotWaitSeconds, () =>
            {
                if (!BoardSnapshotPending) return;
                BoardSnapshotPending = false;
                Debug.LogWarning("[Carrom Reconnect] no board snapshot from the server — going on with the synced state.");
            });
        if (BEKStudio.GameController.isGameStarted)
        {
            this.Delay(2, () =>
            {
                this.DelayUntil(
                    () => PlayerPuck.Instance != null
                          && BEKStudio.GameController.Instance != null,
                    () => CmdResyncTurnStateForReconnect());
            });
        }
    }

    public override void OnStartServer()
    {
        base.OnStartServer();
        Debug.Log("✅ OnStartServer called - Server started");

        if (NetworkServer.active)
        {
            Debug.Log("🔄 Waiting for players to connect...");
            this.DelayUntil(() => NetworkServer.connections.Count >= 2, () =>
            {

                Debug.Log($"✅ {NetworkServer.connections.Count} players connected, setting players...");
                this.Delay(4, () =>
                {
                    Rpc_ShowPlayer();
                    var flowNgm = NetworkGameManager.Instance;
                    MatchFlow.Begin("Carrom", $"game started — {BEKStudio.GameController.FlowOwner("White")} (white) vs {BEKStudio.GameController.FlowOwner("Black")} (black), 10 min match"
                        + (string.IsNullOrEmpty(PlayercurrentTurnId) ? "" : $", {MatchFlow.Who(PlayercurrentTurnId)} starts")
                        + (flowNgm != null ? $", prize {flowNgm.Prize} {(flowNgm.IsGoldCoin ? "gold" : "silver")}" : ""));
                    if (countdownCoroutine != null)
                        StopCoroutine(countdownCoroutine);
                    countdownCoroutine = StartCoroutine(ServerCountdown());
                    ScheduleInitialTurnFromJoiner("players connected");
                });
            });
        }
    }

    [Command(requiresAuthority = false)]
    public void CmdgameStarted()
    {
        ServerGameStarted();
    }

    [Server]
    public void ServerGameStarted()
    {
        currentNetworkTurn = "GameStarted";
        "GameStarted".Show();
        ScheduleInitialTurnFromJoiner("game started");
    }

    [Command(requiresAuthority = false)]
    public void CmdShowFoul()
    {

    }

    [ClientRpc]
    public void RpcShowFoul()
    {

    }







    #region PlayerPuck
    [Command(requiresAuthority = false)]
    public void CmdShoot(float forceMultiplier, Vector2 strikerLocalPosition, float strikerRotationZ, float shootAngle)
    {
        // Bug Reporter 16 Dec (TRN100228446, "why 2 must be 3"): a shot sent in the last moment of a turn reached the
        // server after its turn timer had already passed the turn on. It was still played, as the NEW turn holder's
        // shot: the striker and the coins moved, and the pot was scored for the other colour (the joiner's foul
        // returned two of the creator's white coins). A shot from the other player's baseline is dropped.
        // (The signature stays as it was: a Command's parameters are part of its Mirror hash, and phones and
        // servers on different versions must still understand each other's shots.)
        if (IsShotFromOtherBaseline(strikerLocalPosition.y))
        {
            Debug.Log($"[Carrom][Server] Shot at y {strikerLocalPosition.y:F2} dropped: the turn is {PlayercurrentTurnId}'s (it came after the turn passed on).");
            MatchFlow.Log("Carrom", $"late shot dropped — the turn had already passed on to {MatchFlow.Who(PlayercurrentTurnId)}");
            return;
        }

        StopTurnTimer();
        lastShooterId = PlayercurrentTurnId;
        StartShotWatchdog(lastShooterId);
        MatchFlow.Log("Carrom", $"{MatchFlow.Who(PlayercurrentTurnId)} strikes (power {forceMultiplier:0.00})");

        if (playerPuck != null)
        {
            ApplyAuthoritativeStrikerShotPose(strikerLocalPosition, strikerRotationZ);
            playerPuck.GetComponent<NetworkIdentity>().RemoveClientAuthority();
            Debug.Log("CmdShoot called on server");
            playerPuck.GetComponent<PlayerPuck>().forceMultiplier = forceMultiplier;
            this.Delay(0.2f, () =>
            {
                // Pass the pre-calculated shoot angle so server doesn't recalculate direction
                playerPuck.GetComponent<PlayerPuck>().Shoot(shootAngle);
            });
        }
        // RpcShoot();
    }

    /// <summary>True when a shot's striker sits on the baseline of the player who does NOT hold the turn.</summary>
    [Server]
    private bool IsShotFromOtherBaseline(float shotY)
    {
        if (playerPuck == null || string.IsNullOrEmpty(PlayercurrentTurnId)) return false;
        PlayerPuck pp = playerPuck.GetComponent<PlayerPuck>();
        var ngm = NetworkGameManager.Instance;
        if (pp == null || ngm == null || ngm.creatorData == null || ngm.joinerData == null) return false;
        bool creatorTurn = PlayerId.Same(PlayercurrentTurnId, ngm.creatorData.playerId);
        bool joinerTurn = PlayerId.Same(PlayercurrentTurnId, ngm.joinerData.playerId);
        if (creatorTurn == joinerTurn) return false;
        float mine = creatorTurn ? pp.masterPosition.y : pp.clientPosition.y;
        float other = creatorTurn ? pp.clientPosition.y : pp.masterPosition.y;
        return Mathf.Abs(shotY - other) < Mathf.Abs(shotY - mine);
    }

    [Server]
    private float GetAuthoritativeStrikerBaselineY(PlayerPuck pp, string playerId, float fallbackY)
    {
        if (pp == null) return fallbackY;

        if (NetworkGameManager.Instance != null)
        {
            string creatorId = NetworkGameManager.Instance.creatorData != null
                ? NetworkGameManager.Instance.creatorData.playerId
                : string.Empty;
            string joinerId = NetworkGameManager.Instance.joinerData != null
                ? NetworkGameManager.Instance.joinerData.playerId
                : string.Empty;

            if (!string.IsNullOrEmpty(playerId))
            {
                if (playerId == creatorId) return pp.masterPosition.y;
                if (playerId == joinerId) return pp.clientPosition.y;
            }

            // This should never happen mid-game: the turn id no longer matches either
            // registered player, so the baseline below is only a guess and the striker
            // can land on the wrong side. Log loudly so it shows up in server logs.
            Debug.LogWarning($"[Carrom][Server] Striker baseline: turn id '{playerId}' matched neither creator '{creatorId}' nor joiner '{joinerId}' — guessing from current Y {fallbackY}.");
        }

        return Mathf.Abs(fallbackY - pp.masterPosition.y) <= Mathf.Abs(fallbackY - pp.clientPosition.y)
            ? pp.masterPosition.y
            : pp.clientPosition.y;
    }

    [Server]
    private float ClampStrikerX(float x)
    {
        if (BEKStudio.GameController.Instance == null) return x;

        return Mathf.Clamp(
            x,
            BEKStudio.GameController.Instance.playerPuckMinX,
            BEKStudio.GameController.Instance.playerPuckMaxX);
    }

    [Server]
    private void ClearStrikerNetworkTransformBuffers()
    {
        if (playerPuck == null) return;

        NetworkTransformUnreliable networkTransform = playerPuck.GetComponent<NetworkTransformUnreliable>();
        if (networkTransform == null) return;

        networkTransform.serverSnapshots.Clear();
        networkTransform.clientSnapshots.Clear();
    }

    [Server]
    private void ApplyRigidbodyToCurrentStrikerTransform(PlayerPuck pp)
    {
        if (pp == null || pp.rb == null || playerPuck == null) return;

        pp.rb.linearVelocity = Vector2.zero;
        pp.rb.angularVelocity = 0f;
        pp.rb.position = playerPuck.transform.position;
    }

    [Server]
    private void ApplyAuthoritativeStrikerReadyPose(string playerId)
    {
        if (playerPuck == null) return;

        PlayerPuck pp = playerPuck.GetComponent<PlayerPuck>();
        if (pp == null) return;

        float baselineY = GetAuthoritativeStrikerBaselineY(pp, playerId, playerPuck.transform.localPosition.y);

        playerPuck.transform.localPosition = new Vector3(0f, baselineY, 0f);
        playerPuck.transform.rotation = Quaternion.Euler(0f, 0f, 90f);

        ApplyRigidbodyToCurrentStrikerTransform(pp);
        ClearStrikerNetworkTransformBuffers();
    }

    [Server]
    public void ServerPrepareStrikerForTurn(string playerId)
    {
        ApplyAuthoritativeStrikerReadyPose(playerId);
    }

    // Reliable-channel copy of the server's ready pose, sent on every turn handoff.
    // The non-owner client has no local snap in ResetPosition (it bails on "not my
    // turn") and previously relied ONLY on the unreliable NetworkTransform relay —
    // a dropped snapshot left the striker on the OLD baseline on the timed-out
    // player's screen (timer-end Y desync: both screens showed different Y).
    [ClientRpc]
    private void RpcApplyStrikerReadyPose(Vector2 localPos, float rotZ)
    {
        if (gameEnded || ResultManager.isGameFinished || ResultManager.GameSpawnedFinished) return;
        if (NetworkServer.active) return; // server already posed it authoritatively

        if (playerPuck == null)
        {
            var puck = FindAnyObjectByType<PlayerPuck>();
            if (puck != null) playerPuck = puck.gameObject;
        }
        if (playerPuck == null) return;

        playerPuck.transform.localPosition = new Vector3(localPos.x, localPos.y, 0f);
        playerPuck.transform.rotation = Quaternion.Euler(0f, 0f, rotZ);

        var pp = playerPuck.GetComponent<PlayerPuck>();
        if (pp != null && pp.rb != null)
        {
            pp.rb.linearVelocity = Vector2.zero;
            pp.rb.angularVelocity = 0f;
            pp.rb.position = playerPuck.transform.position;
        }

        // Drop any buffered snapshots still carrying the old owner's pinned baseline,
        // so interpolation can't pull the striker back after this snap.
        var nt = playerPuck.GetComponent<NetworkTransformUnreliable>();
        if (nt != null)
        {
            nt.serverSnapshots.Clear();
            nt.clientSnapshots.Clear();
        }
    }

    [Server]
    private void ApplyAuthoritativeStrikerShotPose(Vector2 strikerLocalPosition, float strikerRotationZ)
    {
        if (playerPuck == null) return;

        PlayerPuck pp = playerPuck.GetComponent<PlayerPuck>();
        if (pp == null) return;

        float snappedY = GetAuthoritativeStrikerBaselineY(pp, PlayercurrentTurnId, strikerLocalPosition.y);
        float clampedX = ClampStrikerX(strikerLocalPosition.x);

        playerPuck.transform.localPosition = new Vector3(clampedX, snappedY, 0f);
        playerPuck.transform.rotation = Quaternion.Euler(0f, 0f, strikerRotationZ);

        ApplyRigidbodyToCurrentStrikerTransform(pp);
        ClearStrikerNetworkTransformBuffers();
    }

    [ClientRpc]
    void RpcShoot(float shootAngle)
    {
        if (playerPuck != null)
        {
            playerPuck.GetComponent<PlayerPuck>().Shoot(shootAngle);
        }
    }

    [Command(requiresAuthority = false)]
    public void CmdPuckOnHolePlayerPuck(string puckTag, string puckName)
    {
        BEKStudio.GameController.Instance.PuckOnHole(puckTag, puckName);
        RpcPuckOnHolePlayerpuck(puckTag, puckName);
    }

    [ClientRpc]
    public void RpcPuckOnHolePlayerpuck(string puckTag, string puckName)
    {
        BEKStudio.GameController.Instance.PuckOnHole(puckTag, puckName);
    }

    [Command(requiresAuthority = false)]
    public void CmdSendData(bool[] dataArray, bool IsOrigMaster)
    {
        RpcSendData(dataArray, IsOrigMaster);
    }

    [ClientRpc]
    void RpcSendData(bool[] dataArray, bool IsOrigMaster)
    {
        BEKStudio.GameController.Instance.SyncData(dataArray, IsOrigMaster);
    }

    [Command(requiresAuthority = false)]
    public void CmdSliderUp()
    {
        BEKStudio.GameController.Instance.HandleOnSliderPointerUp();
        RpcSliderUp();
    }

    [ClientRpc]
    void RpcSliderUp()
    {
        BEKStudio.GameController.Instance.HandleOnSliderPointerUp();
    }

    [Command(requiresAuthority = false)]
    public void CmdSliderDown()
    {
        BEKStudio.GameController.Instance.HandleOnSliderPointerDown();
        RpcSliderDown();
    }

    [ClientRpc]
    void RpcSliderDown()
    {
        BEKStudio.GameController.Instance.HandleOnSliderPointerDown();
    }
    #endregion

    #region Puck commands And Rpcs
    [Command(requiresAuthority = false)]
    public void CmdResetRedPuck()
    {
        RpcResetRedPuck();
    }

    [ClientRpc]
    public void RpcResetRedPuck()
    {
        BEKStudio.GameController.Instance.redPuck.GetComponent<Puck>().ResetPosition();
        // GameObject Puck = FindAnyObjectByType<Puck>().gameObject;

        // if (Puck != null && Puck.GetComponent<Puck>() != null)
        // {
        //     var puckComponent = Puck.GetComponent<Puck>();

        //     if (puckComponent.practiceMode)
        //     {
        //         Puck.transform.localPosition = new Vector2(Random.Range(-1.89f, 1.89f), Random.Range(-1.16f, 1.16f));
        //     }
        //     else
        //     {
        //         Puck.transform.localPosition = puckComponent.puckStartPos;
        //     }

        //     BEKStudio.GameController.Instance.leftRedPuckIcon.SetActive(false);
        //     BEKStudio.GameController.Instance.rightRedPuckIcon.SetActive(false);

        //     if (puckComponent.networkTransform != null)
        //         puckComponent.networkTransform.enabled = true;

        //     puckComponent.puckInHole = false;
        //     puckComponent.rb.linearVelocity = Vector2.zero;
        //     puckComponent.rb.simulated = true;
        //     puckComponent.spriteRenderer.color = new Color32(255, 255, 255, 255);
        //     puckComponent.AnimRenderer.color = new Color32(255, 255, 255, 255);
        //     puckComponent.lastVel = Vector2.zero;
        //     puckComponent.isMoving = false;

    }



    [ClientRpc]
    public void RpcResetAndRemove(string objectName)
    {
        DoResetAndRemove(objectName);
    }

    public void ResetAndRemove(string objectName)
    {
        // Call this from server
        RpcResetAndRemove(objectName); // send to all clients
        if (isServer)                  // also run locally
            DoResetAndRemove(objectName);
    }

    public void DoResetAndRemove(string objectName)
    {
        Puck[] pucks = BEKStudio.GameController.Instance.allPucks;
        foreach (Puck puck in pucks)
        {
            if (puck.gameObject.name == objectName)
            {
                GameObject puckObj = puck.gameObject;
                var controller = BEKStudio.GameController.Instance;

                controller.homePucksCollected.Remove(puckObj);
                controller.awayPucksCollected.Remove(puckObj);

                puckObj.GetComponent<Puck>().ResetPosition();
                controller.UpdateScoreText();
                break;
            }
        }
    }

    // [ClientRpc]
    // public void RpcResetAndRemove(string objectName)
    // {
    //     Puck[] Pucks = FindObjectsByType<Puck>(FindObjectsSortMode.None);
    //     foreach (Puck puck in Pucks)
    //     {
    //         if (puck.gameObject.name == objectName)
    //         {
    //             GameObject Puck = puck.gameObject;
    //             BEKStudio.GameController Controller = BEKStudio.GameController.Instance;

    //             if (Controller.homePucksCollected.Contains(Puck))
    //             {
    //                 Controller.homePucksCollected.Remove(Puck);
    //             }
    //             else if (Controller.awayPucksCollected.Contains(Puck))
    //             {
    //                 Controller.awayPucksCollected.Remove(Puck);
    //             }

    //             Puck.GetComponent<Puck>().ResetPosition();
    //             Controller.UpdateScoreText();
    //             break;
    //         }
    //     }



    // }

    [Command(requiresAuthority = false)]
    public void CmdHandleCollision(int index, string puckName)
    {
        RpcHandleCollision(index, puckName);
    }

    [ClientRpc]
    public void RpcHandleCollision(int index, string puckName)
    {
        Puck[] Pucks = FindObjectsByType<Puck>(FindObjectsSortMode.None);
        foreach (Puck puck in Pucks)
        {
            if (puck.gameObject.name == puckName)
            {
                GameObject Puck = puck.gameObject;
                Puck.GetComponent<Puck>().ProcessCollisionWithRPC(index);
                break;

            }
        }


    }

    [Command(requiresAuthority = false)]
    public void CmdPuckState(GameObject puck, bool puckInHole, int puckHoleIndex, bool isOrignalMasterClient)
    {
        // Tester 26 Nov ("after reconnecting the bead and queen positions are different on both phones"): every phone
        // reports every coin at each turn hand-over, and this relayed the PHONE's view to both phones as fact. A phone
        // that had just reloaded the board (or missed a pocket) hid coins that were on the board, or put pocketed ones
        // back on their start spot, on the other phone too. Only the match server's own state of the coin is relayed now.
        var serverPuck = puck != null ? puck.GetComponent<BEKStudio.Puck>() : null;
        if (serverPuck == null) return;
        var gc = BEKStudio.GameController.Instance;
        bool serverInHole = serverPuck.puckInHole
            || (gc != null && gc.homePucksCollected != null && gc.homePucksCollected.Contains(puck))
            || (gc != null && gc.awayPucksCollected != null && gc.awayPucksCollected.Contains(puck));
        RpcPuckState(puck, serverInHole, puckHoleIndex, isOrignalMasterClient);
    }

    [ClientRpc]
    public void RpcPuckState(GameObject puck, bool puckInHole, int puckHoleIndex, bool isOrignalMasterClient)
    {
        GameObject Puck = puck;

        if (Puck != null)
        {
            BEKStudio.GameController Controller = BEKStudio.GameController.Instance;

            if (puckInHole)
            {
                if (Puck.tag == "Red") return;

                if (isOrignalMasterClient)
                {
                    if (Puck.tag.Equals("Black") && !Controller.awayPucksCollected.Contains(Puck))
                    {
                        Controller.awayPucksCollected.Add(Puck);
                        Puck.GetComponent<Puck>().OnDisableProperties(true);
                    }
                    else if (Puck.tag.Equals("White") && !Controller.homePucksCollected.Contains(Puck))
                    {
                        Controller.homePucksCollected.Add(Puck);
                        Puck.GetComponent<Puck>().OnDisableProperties(true);
                    }
                }
                else
                {
                    if (Puck.tag.Equals("Black") && !Controller.awayPucksCollected.Contains(Puck))
                    {
                        Controller.awayPucksCollected.Add(Puck);
                        Puck.GetComponent<Puck>().OnDisableProperties(true);
                    }
                    else if (Puck.tag.Equals("White") && !Controller.homePucksCollected.Contains(Puck))
                    {
                        Controller.homePucksCollected.Add(Puck);
                        Puck.GetComponent<Puck>().OnDisableProperties(true);
                    }
                }
                Controller.UpdateScoreText();
            }
            else
            {
                if (Controller.homePucksCollected.Contains(Puck))
                {
                    Puck.GetComponent<Puck>().ResetPosition();
                    Controller.homePucksCollected.Remove(Puck);
                }
                else if (Controller.awayPucksCollected.Contains(Puck))
                {
                    Puck.GetComponent<Puck>().ResetPosition();
                    Controller.awayPucksCollected.Remove(Puck);
                }
                Controller.UpdateScoreText();
            }
        }
    }
    #endregion

    #region Gamecontroller Commands And Rpcs
    //[Command(requiresAuthority = false)]
    //public void CmdResetOpponentTimer()
    //{
    //    RpcResetOpponentTimer();
    //}

    //[ClientRpc]
    //public void RpcResetOpponentTimer()
    //{
    //    BEKStudio.GameController.Instance.timer = Constants.PLAY_TIME_FOR_PLAYER;
    //}
    [SyncVar(hook = nameof(OnPlayerCurrentTurnIdChanged))]
    public string PlayercurrentTurnId;

    // Turn colour is a pure function of the turn holder: the CREATOR (master client)
    // always plays White, the joiner Black. Deriving masterClientTag from the turn id
    // (instead of toggling it on every Rpc) keeps it correct even when an Rpc is
    // missed, duplicated, or arrives out of order — the state always converges.
    public static string TurnColorFor(string turnPlayerId)
    {
        if (string.IsNullOrEmpty(turnPlayerId)) return null;
        if (NetworkGameManager.Instance == null || NetworkGameManager.Instance.creatorData == null)
            return null;
        return turnPlayerId == NetworkGameManager.Instance.creatorData.playerId ? "White" : "Black";
    }

    // PRIMARY turn sync. PlayercurrentTurnId is written ONLY on the server (inside
    // TryAssignStrikerAuthority), so every client — including one that reconnects or
    // missed RpcSwitchTurn — receives the authoritative turn via this SyncVar hook
    // and applies the full local turn state (CurrentTurn + masterClientTag + UI).
    // RpcSwitchTurn still runs for the immediate path; both are idempotent, so
    // whichever arrives (first or alone) the client ends in the same state.
    // QA 3 Nov ("first turn starts, then the game is stuck"): client side, the turn id the board was last set up for
    // (CheckTurn ran for it). The server hands out the first turn ~4 s after IT opened the scene; a phone still loading
    // the scene from Addressables is not ready, so Mirror drops RpcSwitchTurn for it, and it only gets the turn through
    // this SyncVar's hook when it spawns. That hook ran CheckTurn only when CurrentTurn / masterClientTag CHANGED - but
    // they already arrive with the server's values (GameController's SyncVars), so the late phone often never ran
    // CheckTurn: no "Your Turn!", slider never enabled, gameState never READY on that phone.
    private string turnShownFor;
    private bool clientStartDone;

    private void OnPlayerCurrentTurnIdChanged(string oldTurnId, string newTurnId)
    {
        if (oldTurnId == newTurnId || string.IsNullOrEmpty(newTurnId)) return;
        if (!NetworkClient.active || NetworkServer.active) return;
        if (gameEnded) return;

        this.DelayUntil(
            // QA 3 Nov: wait for Start too - on the spawn that delivers this hook, ResultManager's flags can still be
            // the PREVIOUS match's "finished" (Start resets them), and checking them here dropped the first turn.
            () => clientStartDone
                  && !BoardSnapshotPending   // tester 26 Nov: the board first, then the turn
                  && BEKStudio.GameController.Instance != null
                  && PlayerPuck.Instance != null
                  && PlayerPuck.Instance.rb != null   // set in its Start; CheckTurn -> ResetPosition uses it
                  && staticVariables.UserProfiledata != null
                  && staticVariables.UserProfiledata.user != null,
            () =>
            {
                if (gameEnded || ResultManager.isGameFinished || ResultManager.GameSpawnedFinished) return;
                if (PlayercurrentTurnId != newTurnId) return;   // a newer turn arrived meanwhile; its own hook applies it

                var gc = BEKStudio.GameController.Instance;
                var beforeTurn = gc.CurrentTurn;
                var beforeTag = gc.masterClientTag;
                if (!ApplyLocalCurrentTurn(newTurnId)) return;

                string color = TurnColorFor(newTurnId);
                if (!string.IsNullOrEmpty(color))
                    gc.masterClientTag = color;

                // Restore, not shoot-again: this hook is the CATCH-UP path (missed
                // RpcSwitchTurn, or the first SyncVar landing on a scene rebuilt by a
                // reconnect). A shoot-again never reaches here because the turn id does
                // not change, so "Go On" was always the wrong banner.
                if (beforeTurn != gc.CurrentTurn || beforeTag != gc.masterClientTag || turnShownFor != newTurnId)
                {
                    turnShownFor = newTurnId;
                    gc.CheckTurn(BEKStudio.GameController.TurnBanner.Restore);
                }
            });
    }

    private bool ApplyLocalCurrentTurn(string currentTurnId)
    {
        if (string.IsNullOrEmpty(currentTurnId)) return false;
        if (BEKStudio.GameController.Instance == null) return false;
        if (staticVariables.UserProfiledata == null || staticVariables.UserProfiledata.user == null) return false;

        BEKStudio.GameController.Instance.CurrentTurn =
            currentTurnId == staticVariables.UserProfiledata.user._id.ToString()
                ? BEKStudio.GameController.CurrentPlayer.ME
                : BEKStudio.GameController.CurrentPlayer.OTHER;

        Debug.Log("🔄 Current Turn ID: " + currentTurnId);
        Debug.Log("🔄 whichPlayer" + BEKStudio.GameController.Instance.CurrentTurn);
        return true;
    }

    [Command(requiresAuthority = false)]
    public void CmdRequestInitialTurn(string currentPlayerIdForCreatorFirstTurn)
    {
        if (gameEnded) return;
        if (!string.IsNullOrEmpty(PlayercurrentTurnId))
        {
            Debug.Log($"[Carrom][Server] Ignored initial turn request from {currentPlayerIdForCreatorFirstTurn} (current={PlayercurrentTurnId})");
            return;
        }

        // QA 3 Nov: through the same wait as the server's own first turn (both phones ready in the scene), not at once:
        // the creator asks from its Start, often while the joiner is still loading and would miss RpcSwitchTurn.
        ScheduleInitialTurnFrom(currentPlayerIdForCreatorFirstTurn, "initial turn request");
    }

    [Command(requiresAuthority = false)]
    public void CmdSwitchTurn(string punktag)
    {
        if (gameEnded) return;
        CurrentpuckTag = punktag;
        BEKStudio.GameController.Instance.masterClientTag = punktag;
    }
    /// <summary>
    /// Switches turn given the CURRENT player's ID string (no int.Parse required).
    /// Used by RpcOnTimerEnd and by GameController after a shot. (Player IDs are 10-character public IDs since 25 Nov;
    /// the old CmdSwitchTurn(int) overload is gone - as a string it would clash with CmdSwitchTurn(string punktag).)
    /// </summary>
    [Command(requiresAuthority = false)]
    public void CmdSwitchTurnByPlayerId(string currentPlayerId)
    {
        if (gameEnded) return;
        // AUTHORITATIVE debounce: only the player who currently HOLDS the turn may pass it. Duplicate/stale
        // switch requests (double events, race bursts) otherwise re-flip the turn and desync the clients.
        if (!string.IsNullOrEmpty(PlayercurrentTurnId) && !PlayerId.Same(currentPlayerId, PlayercurrentTurnId))
        {
            Debug.Log($"[Carrom][Server] Ignored stale CmdSwitchTurnByPlayerId from {currentPlayerId} (current={PlayercurrentTurnId})");
            return;
        }
        if (!ServerSwitchTurnFrom(currentPlayerId, allowOffline: true))
        {
            Debug.LogWarning($"[Carrom][Server] CmdSwitchTurnByPlayerId could not assign turn from {currentPlayerId} yet.");
        }
    }

    [Server]
    private void ScheduleInitialTurnFromJoiner(string reason)
    {
        string joinerId = NetworkGameManager.Instance != null && NetworkGameManager.Instance.joinerData != null
            ? NetworkGameManager.Instance.joinerData.playerId
            : string.Empty;

        ScheduleInitialTurnFrom(joinerId, reason);
    }

    [Server]
    private void ScheduleInitialTurnFrom(string currentPlayerId, string reason)
    {
        if (gameEnded || !string.IsNullOrEmpty(PlayercurrentTurnId)) return;
        if (initialTurnCoroutine != null) return;

        initialTurnCoroutine = StartCoroutine(CoEnsureInitialTurn(currentPlayerId, reason));
    }

    // QA 3 Nov: the first turn used to be handed out ~4 s after the SERVER opened the scene, whether or not the phones
    // had finished loading it (an Addressables scene load on a phone can take longer). A phone that was not ready yet
    // missed RpcSwitchTurn and RpcOnTimerReset (Mirror only sends Rpcs to ready connections), and the striker hand-over
    // to a creator that was not ready gave up after 10 s - the first turn showed on one phone only and then nothing
    // moved. Wait until both players' connections are ready in this scene (and a moment for their Start), at most
    // InitialTurnReadyWaitSeconds, then assign as before.
    private const float InitialTurnReadyWaitSeconds = 30f;

    [Server]
    private bool BothPlayersReadyInScene()
    {
        NetworkGameManager ngm = NetworkGameManager.Instance;
        if (ngm == null || ngm.creatorData == null || ngm.joinerData == null) return false;
        NetworkConnectionToClient creatorConn = FindPlayerConnection(ngm.creatorData.playerId);
        NetworkConnectionToClient joinerConn = FindPlayerConnection(ngm.joinerData.playerId);
        return creatorConn != null && creatorConn.isReady && joinerConn != null && joinerConn.isReady;
    }

    [Server]
    private IEnumerator CoEnsureInitialTurn(string currentPlayerId, string reason)
    {
        float readyDeadline = Time.realtimeSinceStartup + InitialTurnReadyWaitSeconds;
        while (!gameEnded && string.IsNullOrEmpty(PlayercurrentTurnId) && !BothPlayersReadyInScene()
               && Time.realtimeSinceStartup < readyDeadline)
            yield return new WaitForSeconds(0.25f);
        if (BothPlayersReadyInScene())
            yield return new WaitForSeconds(1f);   // the phones' scene objects run Start after their spawn
        else if (!gameEnded && string.IsNullOrEmpty(PlayercurrentTurnId))
            Debug.LogWarning($"[Carrom][Server] Both players not ready after {InitialTurnReadyWaitSeconds:0} s ({reason}) - assigning the first turn anyway.");

        const int maxAttempts = 40;
        for (int attempt = 0; attempt < maxAttempts && !gameEnded && string.IsNullOrEmpty(PlayercurrentTurnId); attempt++)
        {
            string current = currentPlayerId;
            if (string.IsNullOrEmpty(current) && NetworkGameManager.Instance != null && NetworkGameManager.Instance.joinerData != null)
            {
                current = NetworkGameManager.Instance.joinerData.playerId;
            }

            if (!string.IsNullOrEmpty(current) && ServerSwitchTurnFrom(current))
            {
                initialTurnCoroutine = null;
                yield break;
            }

            yield return new WaitForSeconds(0.25f);
        }

        if (string.IsNullOrEmpty(PlayercurrentTurnId))
        {
            Debug.LogWarning($"[Carrom][Server] Initial turn was not assigned after retry ({reason}).");
        }

        initialTurnCoroutine = null;
    }

    // allowOffline: mid-game turn changes must succeed even when the incoming turn
    // holder is DISCONNECTED — the turn id (SyncVar) still moves, the striker is posed
    // server-side, and the authority grant is deferred to CmdResyncTurnStateForReconnect
    // when the player returns. Initial-turn assignment stays strict (allowOffline=false)
    // because a fresh join has no resync pass to grant the deferred authority.
    [Server]
    private bool TryAssignStrikerAuthority(string playerId, bool allowOffline = false)
    {
        if (string.IsNullOrEmpty(playerId)) return false;

        if (playerPuck == null)
        {
            var puck = FindAnyObjectByType<PlayerPuck>();
            if (puck != null) playerPuck = puck.gameObject;
        }

        if (playerPuck == null)
        {
            Debug.LogWarning($"[Carrom][Server] Cannot assign striker authority to {playerId}: playerPuck missing.");
            return false;
        }

        var stickIdentity = playerPuck.GetComponent<NetworkIdentity>();
        if (stickIdentity == null)
        {
            Debug.LogWarning("[Carrom][Server] Cannot assign striker authority: NetworkIdentity missing on playerPuck.");
            return false;
        }

        MirrorPlayerPrefab[] playerlist = FindObjectsOfType<MirrorPlayerPrefab>();
        foreach (var item in playerlist)
        {
            string itemPlayerId = item.playerData != null && !string.IsNullOrEmpty(item.playerData.playerId)
                ? item.playerData.playerId
                : item.playerId;

            if (itemPlayerId != playerId || item.connectionToClient == null) continue;

            // SERVER-FIRST HANDOFF: on every turn change the server takes the striker
            // back, poses it on the correct baseline for the new turn holder while it
            // is still server-authoritative, and only then hands authority over. The
            // old order (assign authority first, pose after) let the new owner's
            // ClientToServer stream and stale snapshots overwrite the server's pose,
            // so the striker could sit on the wrong side on the server/opponent view.
            NetworkConnectionToClient targetConn = item.connectionToClient;

            if (stickIdentity.connectionToClient != null)
            {
                stickIdentity.RemoveClientAuthority();
            }

            PlayercurrentTurnId = playerId;
            ApplyAuthoritativeStrikerReadyPose(playerId);

            // Push the exact pose to every client on the reliable channel too —
            // the unreliable NetworkTransform relay alone can drop it (timer-end Y desync).
            RpcApplyStrikerReadyPose(playerPuck.transform.localPosition, 90f);

            // Hand the striker over a moment later so the authoritative pose reaches
            // every client before the new owner starts streaming its own position.
            StartCoroutine(HandStrikerOver(playerId, targetConn));
            return true;
        }

        // OFFLINE TURN ASSIGNMENT: the incoming turn holder has no live connection
        // (disconnected mid-flow). The turn itself must STILL move — PlayercurrentTurnId
        // is the source of truth; the reconnect resync grants striker authority when the
        // player returns. Without this the switch failed outright: the shooter kept the
        // turn id, both clients wedged in SWITCH_MASTER, and on reconnect the WRONG
        // player (the old shooter) was handed the turn again.
        if (allowOffline)
        {
            if (stickIdentity.connectionToClient != null)
            {
                stickIdentity.RemoveClientAuthority();
            }

            PlayercurrentTurnId = playerId;
            ApplyAuthoritativeStrikerReadyPose(playerId);
            RpcApplyStrikerReadyPose(playerPuck.transform.localPosition, 90f);

            Debug.Log($"[Carrom][Server] Turn assigned to OFFLINE player {playerId}; striker authority deferred until reconnect.");
            MatchFlow.Log("Carrom", $"{MatchFlow.Who(playerId)} is offline — turn waits for reconnect");
            return true;
        }

        Debug.LogWarning($"[Carrom][Server] No ready MirrorPlayerPrefab found for turn player {playerId}.");
        return false;
    }

    // QA 29 Oct: the hand-over used to be a single try 0.15 s later that silently gave up when the connection was not
    // ready at that instant (a scene reload, a reconnect in progress). The turn id had moved, but the striker stayed
    // server-owned: the new holder saw no turn circle (it needs isOwned) and could not aim or shoot. Retry for a while,
    // re-reading the player's connection each time (a reconnect brings a new one).
    [Server]
    private IEnumerator HandStrikerOver(string playerId, NetworkConnectionToClient conn)
    {
        yield return new WaitForSeconds(0.15f);
        // QA 3 Nov: ~10 s was shorter than a slow phone's scene load / reconnect; without the striker the turn holder
        // cannot shoot. Keep trying while the turn is still theirs (the turn timer moves it on otherwise).
        const int attempts = 240;   // 0.25 s apart: ~60 s
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (gameEnded || playerPuck == null) yield break;
            if (PlayercurrentTurnId != playerId) yield break; // turn changed meanwhile

            var identity = playerPuck.GetComponent<NetworkIdentity>();
            if (identity == null || identity.connectionToClient != null) yield break;

            if (conn == null || !conn.isReady || !NetworkServer.connections.ContainsKey(conn.connectionId))
                conn = FindPlayerConnection(playerId);
            if (conn != null && conn.isReady)
            {
                identity.AssignClientAuthority(conn);
                Debug.Log($"[Carrom][Server] Striker authority assigned to {playerId}" + (attempt > 0 ? $" (after {attempt} retries)" : ""));
                yield break;
            }
            if (attempt == 0) Debug.LogWarning($"[Carrom][Server] {playerId} is not ready for the striker yet — retrying.");
            yield return new WaitForSeconds(0.25f);
        }
        Debug.LogError($"[Carrom][Server] Could not hand the striker to {playerId}: no ready connection.");
    }

    private static NetworkConnectionToClient FindPlayerConnection(string playerId)
    {
        foreach (var item in FindObjectsOfType<MirrorPlayerPrefab>())
        {
            string itemPlayerId = item.playerData != null && !string.IsNullOrEmpty(item.playerData.playerId)
                ? item.playerData.playerId
                : item.playerId;
            if (itemPlayerId == playerId && item.connectionToClient != null) return item.connectionToClient;
        }
        return null;
    }

    // Shot-path entry for the DEDICATED SERVER's own GameController flow (SwitchMasterDelay).
    // The server runs the full settle/CheckPucks logic itself, so it must switch through the
    // SAME authoritative path the client Cmds use (server-first handoff + ready-pose Rpc +
    // server-side masterClientTag) instead of the old inline block in GameController.
    // Guarded with lastShooterId: if the shooter-client's racing CmdSwitchTurn already moved
    // the turn, this is a no-op — the two paths can never flip the turn twice.
    [Server]
    public void ServerSwitchTurnAfterShot()
    {
        if (gameEnded) return;
        string fromId = string.IsNullOrEmpty(lastShooterId) ? PlayercurrentTurnId : lastShooterId;
        if (string.IsNullOrEmpty(fromId)) return;
        if (!string.IsNullOrEmpty(PlayercurrentTurnId) && fromId != PlayercurrentTurnId)
        {
            Debug.Log($"[Carrom][Server] Shot-path switch skipped — turn already moved off {fromId} (current={PlayercurrentTurnId}).");
            return;
        }
        if (!ServerSwitchTurnFrom(fromId, allowOffline: true))
        {
            Debug.LogWarning($"[Carrom][Server] Shot-path turn switch from {fromId} failed.");
        }
    }

    // The actual server-side turn switch, kept OUT of the [Command] wrapper so server-side code
    // can invoke it directly. It only starts the turn once striker authority is really assigned
    // (or, with allowOffline, once the turn is assigned to a disconnected player with the
    // authority grant deferred to the reconnect resync).
    [Server]
    private bool ServerSwitchTurnFrom(string currentPlayerId, bool allowOffline = false)
    {
        if (gameEnded) return false;
        if (string.IsNullOrEmpty(currentPlayerId)) return false;
        if (NetworkGameManager.Instance == null || NetworkGameManager.Instance.creatorData == null || NetworkGameManager.Instance.joinerData == null)
            return false;

        string creatorId = NetworkGameManager.Instance.creatorData.playerId;
        string joinerId = NetworkGameManager.Instance.joinerData.playerId;
        if (string.IsNullOrEmpty(creatorId) || string.IsNullOrEmpty(joinerId)) return false;

        string nextTurn = currentPlayerId == creatorId ? joinerId : creatorId;

        bool flowFirstTurn = string.IsNullOrEmpty(PlayercurrentTurnId);
        // Ready pose is applied inside TryAssignStrikerAuthority, while the server
        // still holds the striker (server-first handoff).
        if (!TryAssignStrikerAuthority(nextTurn, allowOffline))
        {
            return false;
        }

        currentPlayerIndex = currentPlayerId == creatorId ? 1 : 0;

        // Server derives its own turn colour from the same mapping the clients use —
        // it no longer depends on the turn-holder client echoing CmdSwitchTurn(myPuck).
        string nextColor = TurnColorFor(nextTurn);
        if (!string.IsNullOrEmpty(nextColor))
        {
            CurrentpuckTag = nextColor;
            if (BEKStudio.GameController.Instance != null)
                BEKStudio.GameController.Instance.masterClientTag = nextColor;
        }

        MatchFlow.Log("Carrom", flowFirstTurn ? $"{MatchFlow.Who(nextTurn)} starts (plays {nextColor})" : $"turn → {MatchFlow.Who(nextTurn)}");
        RpcSwitchTurn(nextTurn);
        StartTurnTimer(nextTurn);
        ResetPlayerPuckPos();
        ServerScheduleRestingSnapshot(nextTurn);
        return true;
    }

    // ---- RECONNECT RESYNC ----
    // Called by a reconnecting client from CarromNetworkManager.Start() when it
    // detects that GameController.isGameStarted is already true (i.e. this scene
    // load is the result of a Mirror reconnect, not a fresh game start).
    //
    // Pushes the FULL current game state from the server so the reconnecting
    // client doesn't end up showing stale data (zero scores, empty pot
    // counters, missing queen icon, wrong turn). Previously this method only
    // synced turn state and relied on the onTurnChanged SyncVar hook to
    // separately push lists/scores — but that hook doesn't always fire on
    // the initial post-reconnect spawn, leaving the reconnector out of sync.
    [Command(requiresAuthority = false)]
    public void CmdResyncTurnStateForReconnect(NetworkConnectionToClient sender = null)
    {
        if (gameEnded)
        {
            Debug.Log("[Carrom Reconnect] Game already ended — skipping turn resync.");
            return;
        }
        if (string.IsNullOrEmpty(PlayercurrentTurnId))
        {
            Debug.LogWarning("[Carrom Reconnect] No current turn id to resync.");
            ScheduleInitialTurnFromJoiner("reconnect missing current turn");
            return;
        }

        // Re-assign striker authority to whoever currently owns the turn.
        // The reconnected conn's MirrorPlayerPrefab is in the scene by now.
        // Carrom #6 (Game Tester 11-06 and 11-10: "While aiming ... the striker suddenly gets stuck and stops responding";
        // owner 2026-11-11: "Han bs dekho and perfect bnao"): the hand-over takes the striker away and puts it back in
        // the centre, so it is only done when the turn holder does not hold the striker on their live connection yet,
        // and never during a shot. When the OTHER player came back, it took the striker from the holder in the middle of
        // the aim (seen on two editors 11-11); during a shot it stopped the striker dead.
        var strikerIdentity = playerPuck != null ? playerPuck.GetComponent<NetworkIdentity>() : null;
        NetworkConnectionToClient holderConn = ConnectionOf(PlayercurrentTurnId);
        bool holderHasStriker = strikerIdentity != null && holderConn != null && strikerIdentity.connectionToClient == holderConn;
        bool shotRunning = shotWatchdog != null || !isTimerRunning;
        if (!holderHasStriker && !shotRunning && !TryAssignStrikerAuthority(PlayercurrentTurnId))
        {
            // Tester 26 Nov: the board and the turn still go to the phone (the striker hand-over retries on its own).
            Debug.LogWarning($"[Carrom Reconnect] Could not reassign striker authority to {PlayercurrentTurnId}.");
        }

        MatchFlow.Log("Carrom", $"player reconnected — board resynced, turn stays with {MatchFlow.Who(PlayercurrentTurnId)}");
        // ── Push full server state to the reconnecting client ──────────
        // Player avatars/names — idempotent, also reaches the opponent
        // but they already have the right UI.
        Rpc_ShowPlayer();

        // Collected lists + scores. Without this the reconnecting client
        // sees zero scores / empty pot counters even though the opponent
        // has been potting pucks during the absence.
        string[] homeNames = BEKStudio.GameController.Instance.homePucksCollected
            .Select(go => go.name).ToArray();
        string[] awayNames = BEKStudio.GameController.Instance.awayPucksCollected
            .Select(go => go.name).ToArray();
        RpcApplyDataFromServer(
            homeNames,
            awayNames,
            BEKStudio.GameController.currentHomeScore,
            BEKStudio.GameController.currentAwayScore);

        // Tester 26 Nov ("bead and queen positions differ on both phones", "striker not synced after reconnection"):
        // every coin's place and pocket state and the striker, from the server, before the turn below enables input.
        // To both phones when the board is at rest (the one that stayed could be off too); during a shot only to the
        // one coming back (the coins are moving and NetworkTransform carries them).
        ServerSendBoardSnapshot(shotRunning ? sender : null, includeStriker: true);

        // Turn state + queen icon restoration — TargetRpc only to the
        // reconnecting conn so the opponent isn't disturbed.
        TargetResyncTurnStateForReconnect(
            sender,
            PlayercurrentTurnId,
            BEKStudio.GameController.Instance.redPuckWaiting,
            BEKStudio.GameController.Instance.QueenPendingTag);

        // Alex 11-08: "After disconnection the turn passes to the opponent" (owner 2026-11-11). The turn timer holds while
        // a player is away (AwayClock), but the time that was left runs on as soon as they are back, while the phone is
        // still reloading the board, so a player who dropped near the end of the turn lost it before they could shoot.
        // A player who comes back holding the turn, before shooting, starts the turn again with the full time.
        if (sender != null && isTimerRunning && ConnectionOf(PlayercurrentTurnId) == sender)
        {
            StartTurnTimer(PlayercurrentTurnId);
            MatchFlow.Log("Carrom", $"{MatchFlow.Who(PlayercurrentTurnId)} is back on their turn — turn timer restarted");
        }
    }

    // The connection of a player in the match, or null while they are away.
    [Server]
    private NetworkConnectionToClient ConnectionOf(string playerId)
    {
        if (string.IsNullOrEmpty(playerId)) return null;
        foreach (var item in FindObjectsOfType<MirrorPlayerPrefab>())
        {
            string itemPlayerId = item.playerData != null && !string.IsNullOrEmpty(item.playerData.playerId)
                ? item.playerData.playerId
                : item.playerId;
            if (itemPlayerId == playerId) return item.connectionToClient;
        }
        return null;
    }

    [TargetRpc]
    private void TargetResyncTurnStateForReconnect(
        NetworkConnection target,
        string currentTurnId,
        bool queenPendingCover,
        string queenPendingTag)
    {
        if (gameEnded || ResultManager.isGameFinished || ResultManager.GameSpawnedFinished)
        {
            Debug.Log("🛑 TargetResyncTurnStateForReconnect skipped — game already ended");
            return;
        }

        var gc = BEKStudio.GameController.Instance;
        gc.ApplyAuthoritativeQueenPendingState(queenPendingCover, queenPendingTag);

        // Restore queen icon state. Icons aren't SyncVars — they're flipped
        // by PuckHole.OnComplete when the queen is potted. On a fresh scene
        // load the icons start hidden, so re-derive their state from which
        // collected list now holds the queen (lists were just rebuilt by
        // RpcApplyDataFromServer running before us in the same batch).
        if (queenPendingCover)
        {
            if (queenPendingTag == "White")
                gc.leftRedPuckIcon.SetActive(true);
            else if (queenPendingTag == "Black")
                gc.rightRedPuckIcon.SetActive(true);
        }
        else if (gc.redPuckCollected)
        {
            if (gc.homePucksCollected.Contains(gc.redPuck))
                gc.leftRedPuckIcon.SetActive(true);
            else if (gc.awayPucksCollected.Contains(gc.redPuck))
                gc.rightRedPuckIcon.SetActive(true);
        }

        if (!ApplyLocalCurrentTurn(currentTurnId)) return;

        // CheckTurn() fires Event_MasterClientSwithced which invokes
        // PlayerPuck.OnMasterClientSwitched -> ResetPosition(), and when
        // CurrentTurn == ME it also directly calls PlayerPuck.Instance.ResetPosition().
        // Also runs HandleWorstCase which hides potted pucks visually using
        // the freshly-rebuilt collected lists.
        // Restore: the turn is being RE-APPLIED after the reconnect, not earned by
        // potting a bead. Passing `false` here made the banner announce "Go On" to a
        // player who had just walked back into the match.
        turnShownFor = currentTurnId;
        gc.CheckTurn(BEKStudio.GameController.TurnBanner.Restore);
    }

    [ClientRpc]
    public void RpcCheckGameStatusAfterStop()
    {
        BEKStudio.GameController.Instance.CheckGameStatusAfterStop();
    }
    [ClientRpc]
    public void RpcSwitchTurn(string currentTurnId)
    {
        if (gameEnded || ResultManager.isGameFinished || ResultManager.GameSpawnedFinished)
        {
            Debug.Log("🛑 RpcSwitchTurn skipped — game already ended");
            return;
        }
        Debug.Log("🔄 RpcSwitchTurn called");

        if (!ApplyLocalCurrentTurn(currentTurnId)) return;

        // Derive the colour from the turn holder instead of toggling it — a toggle
        // desyncs permanently after one missed/duplicate Rpc; the derivation is
        // idempotent and matches what the SyncVar hook applies. The old
        // CmdSwitchTurn(myPuck) echo is gone too: the server now sets its own
        // tag inside ServerSwitchTurnFrom, so a laggy client echo can no longer
        // arrive late and overwrite the server's tag for the NEXT turn.
        string color = TurnColorFor(currentTurnId);
        if (!string.IsNullOrEmpty(color))
            BEKStudio.GameController.Instance.masterClientTag = color;

        turnShownFor = currentTurnId;   // QA 3 Nov: the SyncVar catch-up need not run CheckTurn again
        BEKStudio.GameController.Instance.CheckTurn();
    }
    #region Shoot Again Logic
    [Command(requiresAuthority = false)]
    public void CmdGiveTurnToSamePlayer(string currentPlayerId)
    {
        ServerGiveTurnToSamePlayer(currentPlayerId);
    }

    // Shared by the client Cmd above AND the dedicated server's own GameController
    // shoot-again flow, so both use TryAssignStrikerAuthority's server-first handoff
    // + ready-pose Rpc (the old inline block in GameController skipped both).
    [Server]
    public void ServerGiveTurnToSamePlayer(string currentPlayerId)
    {
        if (gameEnded) return;
        Debug.Log($"🔄 Giving turn again to same player: {currentPlayerId}");

        // Same player ko hi authority do (ready pose TryAssignStrikerAuthority ke
        // andar lagti hai, jab striker server ke paas hota hai). allowOffline: agar
        // shooter pot kar ke disconnect ho gaya, turn phir bhi uski hi rehti hai aur
        // authority reconnect resync pe milti hai.
        if (!TryAssignStrikerAuthority(currentPlayerId, allowOffline: true))
        {
            Debug.LogWarning($"[Carrom][Server] Could not give same-player turn to {currentPlayerId}.");
            return;
        }

        var gc = BEKStudio.GameController.Instance;
        bool queenPendingCover = gc != null && gc.redPuckWaiting;
        string pendingQueenTag = queenPendingCover ? gc.QueenPendingTag : null;

        MatchFlow.Log("Carrom", $"turn continues for {MatchFlow.Who(currentPlayerId)}" + (queenPendingCover ? " — must cover the queen" : ""));
        RpcGiveTurnToSamePlayer(currentPlayerId, queenPendingCover, pendingQueenTag);
        StartTurnTimer(currentPlayerId);
        ResetPlayerPuckPos();
        ServerScheduleRestingSnapshot(currentPlayerId);
    }

    // ───── Board snapshot (tester's report, 26 Nov) ─────
    // Same block in both projects (GamesPandaUnity / GamesPandaServer). The coins only reach the phones through
    // NetworkTransformUnreliable, which a phone switches off for a coin it thinks is pocketed or while a turn is handed
    // over. A phone that came back, or missed a message, could keep coins in the wrong place (or hidden) for the rest of
    // the match. The server now sends its whole board: on a reconnect before the turn (CmdResyncTurnStateForReconnect),
    // and once the board is at rest at the start of every turn.

    /// <summary>Phone: a reconnect is waiting for the server's board snapshot; no aim and no turn until it is in.</summary>
    public static bool BoardSnapshotPending { get; private set; }
    const float BoardSnapshotWaitSeconds = 8f;
    const float RestingSnapshotDelaySeconds = 1f;
    private Coroutine restingSnapshotCoroutine;

    [Server]
    private void ServerScheduleRestingSnapshot(string turnId)
    {
        if (restingSnapshotCoroutine != null) StopCoroutine(restingSnapshotCoroutine);
        restingSnapshotCoroutine = StartCoroutine(ServerRestingSnapshot(turnId));
    }

    [Server]
    private IEnumerator ServerRestingSnapshot(string turnId)
    {
        yield return new WaitForSeconds(RestingSnapshotDelaySeconds);
        restingSnapshotCoroutine = null;
        // Only while that turn is on and nobody has shot yet (a shot stops the turn timer).
        if (gameEnded || PlayercurrentTurnId != turnId || !isTimerRunning || shotWatchdog != null) yield break;
        // The striker only when the server holds it: a holder already aiming streams it themselves.
        var strikerIdentity = playerPuck != null ? playerPuck.GetComponent<NetworkIdentity>() : null;
        ServerSendBoardSnapshot(null, includeStriker: strikerIdentity != null && strikerIdentity.connectionToClient == null);
    }

    /// <summary>Server: send every coin's position and pocket state (and the striker) to one phone, or to both.</summary>
    [Server]
    public void ServerSendBoardSnapshot(NetworkConnectionToClient target, bool includeStriker)
    {
        var gc = BEKStudio.GameController.Instance;
        if (gameEnded || gc == null || gc.allPucks == null) return;
        int count = gc.allPucks.Length;
        var names = new string[count];
        var positions = new Vector2[count];
        var inHole = new bool[count];
        for (int i = 0; i < count; i++)
        {
            Puck puck = gc.allPucks[i];
            if (puck == null) { names[i] = string.Empty; continue; }
            names[i] = puck.gameObject.name;
            positions[i] = puck.transform.localPosition;
            inHole[i] = puck.puckInHole
                        || (gc.homePucksCollected != null && gc.homePucksCollected.Contains(puck.gameObject))
                        || (gc.awayPucksCollected != null && gc.awayPucksCollected.Contains(puck.gameObject));
        }
        Vector2 strikerPos = Vector2.zero;
        float strikerRotZ = float.NaN;   // NaN: leave the striker alone
        if (includeStriker && playerPuck != null)
        {
            strikerPos = playerPuck.transform.localPosition;
            strikerRotZ = playerPuck.transform.rotation.eulerAngles.z;
        }
        string turnId = PlayercurrentTurnId ?? string.Empty;
        if (target != null)
            TargetCarromBoardSnapshot(target, names, positions, inHole, strikerPos, strikerRotZ, turnId);
        else
            RpcCarromBoardSnapshot(names, positions, inHole, strikerPos, strikerRotZ, turnId);
    }

    [ClientRpc]
    private void RpcCarromBoardSnapshot(string[] names, Vector2[] positions, bool[] inHole, Vector2 strikerPos,
        float strikerRotZ, string turnId)
    {
        ApplyBoardSnapshot(names, positions, inHole, strikerPos, strikerRotZ, turnId);
    }

    [TargetRpc]
    private void TargetCarromBoardSnapshot(NetworkConnection target, string[] names, Vector2[] positions, bool[] inHole,
        Vector2 strikerPos, float strikerRotZ, string turnId)
    {
        ApplyBoardSnapshot(names, positions, inHole, strikerPos, strikerRotZ, turnId);
    }

    private void ApplyBoardSnapshot(string[] names, Vector2[] positions, bool[] inHole, Vector2 strikerPos,
        float strikerRotZ, string turnId)
    {
        if (NetworkServer.active) return;   // the server's board is the snapshot
        BoardSnapshotPending = false;
        if (gameEnded || ResultManager.isGameFinished || ResultManager.GameSpawnedFinished) return;
        var gc = BEKStudio.GameController.Instance;
        if (gc == null || gc.allPucks == null || names == null || positions == null || inHole == null) return;

        int count = Mathf.Min(names.Length, Mathf.Min(positions.Length, inHole.Length));
        bool listsChanged = false;
        int moved = 0;
        for (int i = 0; i < count; i++)
        {
            if (string.IsNullOrEmpty(names[i])) continue;
            string name = names[i];
            Puck puck = i < gc.allPucks.Length && gc.allPucks[i] != null && gc.allPucks[i].gameObject.name == name
                ? gc.allPucks[i]
                : gc.allPucks.FirstOrDefault(p => p != null && p.gameObject.name == name);
            if (puck == null) continue;
            GameObject go = puck.gameObject;
            if (!inHole[i] && (gc.homePucksCollected.Contains(go) || gc.awayPucksCollected.Contains(go)))
            {
                // On the board on the server: not pocketed here either.
                gc.homePucksCollected.Remove(go);
                gc.awayPucksCollected.Remove(go);
                listsChanged = true;
            }
            if (!inHole[i] && ((Vector2)puck.transform.localPosition - positions[i]).sqrMagnitude > 0.0004f) moved++;
            puck.ApplyServerSnapshot(positions[i], inHole[i]);
        }
        if (listsChanged) gc.UpdateScoreText();

        if (!float.IsNaN(strikerRotZ))
        {
            if (playerPuck == null && PlayerPuck.Instance != null) playerPuck = PlayerPuck.Instance.gameObject;
            var identity = playerPuck != null ? playerPuck.GetComponent<NetworkIdentity>() : null;
            // The striker's owner (aiming on this phone) is its source; everyone else takes the server's.
            if (playerPuck != null && identity != null && !identity.isOwned)
            {
                playerPuck.transform.localPosition = new Vector3(strikerPos.x, strikerPos.y, 0f);
                playerPuck.transform.rotation = Quaternion.Euler(0f, 0f, strikerRotZ);
                var pp = playerPuck.GetComponent<PlayerPuck>();
                if (pp != null && pp.rb != null)
                {
                    pp.rb.linearVelocity = Vector2.zero;
                    pp.rb.angularVelocity = 0f;
                    pp.rb.position = playerPuck.transform.position;
                }
                var nt = playerPuck.GetComponent<NetworkTransformUnreliable>();
                if (nt != null) nt.ResetState();
            }
        }
        Debug.Log($"[Carrom] board snapshot applied: {count} coins ({moved} corrected), turn {turnId}" + (listsChanged ? ", pockets corrected" : ""));
    }


    [ClientRpc]
    public void RpcGiveTurnToSamePlayer(
        string currentPlayerId,
        bool queenPendingCover,
        string queenPendingTag)
    {
        if (gameEnded || ResultManager.isGameFinished || ResultManager.GameSpawnedFinished)
        {
            Debug.Log("🛑 RpcGiveTurnToSamePlayer skipped — game already ended");
            return;
        }
        Debug.Log("🔄 RpcGiveTurnToSamePlayer called for: " + currentPlayerId);

        if (!ApplyLocalCurrentTurn(currentPlayerId)) return;

        var gc = BEKStudio.GameController.Instance;
        gc.ApplyAuthoritativeQueenPendingState(queenPendingCover, queenPendingTag);

        Debug.Log("🔄 Same player continues turn: " + currentPlayerId);
        turnShownFor = currentPlayerId;

        // Master client tag change nahi karna
        // BEKStudio.GameController.Instance.masterClientTag same rahega
        //   playerPuck.GetComponent<PlayerPuck>().ResetPosition();
        gc.CheckTurn(BEKStudio.GameController.TurnBanner.ShootAgain);

    }
    [ClientRpc]
    public void ResetPlayerPuckPos()
    {
        StartCoroutine(BEKStudio.GameController.Instance.ResetPuck());
    }
    [ClientRpc]
    public void RpcResetRedPunk()
    {
        BEKStudio.GameController.Instance.allPucks[^1].GetComponent<Puck>().ResetPosition();

    }
    #endregion
    // A Carrom game that ended on the board (all coins pocketed, a player's game over, a score decision) only
    // logged the result: nothing reported it to the API, so neither stake was ever settled. Only the timeout and
    // disconnect paths reported. One report per match; the winner is what the server itself sees.
    private bool _resultReported;

    [Server]
    public void ServerReportResult(string winnerId, string why)
    {
        if (_resultReported || !NetworkServer.active) return;
        _resultReported = true;
        if (winnerId == "draw")
        {
            Debug.Log($"[Carrom][Result] Reporting a draw ({why}).");
            ApiAndRoomManager._instance.DrawChallenge(NetworkGameManager.Instance != null ? NetworkGameManager.Instance.transactionId : ApiAndRoomManager._instance.winLoseChallengeId);
        }
        else if (!string.IsNullOrEmpty(winnerId))
        {
            Debug.Log($"[Carrom][Result] Reporting winner {winnerId} ({why}).");
            ApiAndRoomManager._instance.WinnerLossChallenge(winnerId);
        }
        else
        {
            _resultReported = false;
            Debug.LogError($"[Carrom][Result] No winner to report ({why}).");
        }
    }

    /// <summary>Higher board score wins, equal is a draw - what the result screens show.</summary>
    private static string ScoreWinner()
    {
        // A tournament match needs one winner: a level board goes to the creator (seat 0), as at time-up (ServerCountdown).
        if (BEKStudio.GameController.currentHomeScore == BEKStudio.GameController.currentAwayScore)
            return TournamentSeats.Active ? NetworkGameManager.Instance?.creatorData?.playerId ?? "draw" : "draw";
        return BEKStudio.GameController.currentHomeScore > BEKStudio.GameController.currentAwayScore
            ? NetworkGameManager.Instance?.creatorData?.playerId
            : NetworkGameManager.Instance?.joinerData?.playerId;
    }

    [Command(requiresAuthority = false)]
    public void CmdGameOver()
    {
        MatchFlow.SendResult(PlayercurrentTurnId, "game over", BEKStudio.GameController.FlowScores());
        ServerReportResult(PlayercurrentTurnId, "game over");
        StopAllTurnLogic();
        RpcGameOver(PlayercurrentTurnId);
        this.Delay(5, () =>
       {
           "Destroy After Delay".Show();
           NetworkGameManager.Instance.currentServerRequestId.Show("Current Server Id");
           MirrorNetwork.Instance.edgegapAPIClient.CleanupServer(NetworkGameManager.Instance.currentServerRequestId);
       });
    }

    [ClientRpc]
    public void RpcGameOver(string winnerId)
    {
        if (ResultManager.GameSpawnedFinished == false)
        {
            ResultManager.GameSpawnedFinished = true;
            GameObject enemyPrefab = Resources.Load<GameObject>("WinLoseGameManager");

            if (enemyPrefab != null)
            {
                "1".Show();
                var gameObject = Instantiate(enemyPrefab, Vector3.zero, Quaternion.identity);
                gameObject.GetComponent<ResultManager>().HandleGameResultAltMultiplayer(true, winnerId);
            }
            else
            {
                Debug.LogError("WinLose GameManager prefab not found!");
            }
        }
    }

    [Command(requiresAuthority = false)]
    void CmdLeftRoom()
    {
        MatchFlow.Log("Carrom", "a player left the room");
        RpcLeftRoom();
    }

    [ClientRpc]
    void RpcLeftRoom()
    {
        NetworkManager.singleton.StopClient();
    }
    [ClientRpc]
    public void Rpc_ShowPlayer()
    {
        Debug.Log("Rpc_ShowPlayer called");
        // QA 3 Nov: the phone fills both seats itself (GameController.ShowPlayers, also run from its Start); this Rpc
        // only refreshes them. It used to null a picture still downloading and threw on a missing OpponetProfile.
        if (BEKStudio.GameController.Instance != null)
            BEKStudio.GameController.Instance.ShowPlayers();
    }
    #endregion
    #region Timer
    [Server]
    public void StartTurnTimer(string playerId)
    {
        if (gameEnded) return;
        Debug.Log("Timer" + playerId);
        StopShotWatchdog();   // QA 29 Oct: a turn started, the shot settled
        // Stop any old timer
        if (timerCoroutine != null)
            StopCoroutine(timerCoroutine);

        // Reset timer and start new one
        timerCoroutine = StartCoroutine(ServerTimerRoutine(playerId));
    }

    // Pauses the per-turn countdown WITHOUT ending the match (unlike
    // StopAllTurnLogic which sets gameEnded). Called the instant a player
    // commits their shot so the avatar timer doesn't keep draining while the
    // pucks settle and we wait for the next turn. The next StartTurnTimer(...)
    // re-arms it for whoever plays next (same player on pot-again, or opponent).
    [Server]
    public void StopTurnTimer()
    {
        if (timerCoroutine != null)
        {
            StopCoroutine(timerCoroutine);
            timerCoroutine = null;
        }
        isTimerRunning = false;
    }

    [Server]
    private IEnumerator ServerTimerRoutine(string playerId)
    {
        isTimerRunning = true;
        // a tournament's own turn length (admin panel, env TurnSeconds), else 10 s; RpcOnTimerReset gives it to the phones
        totalTime = TournamentSeats.TurnSeconds(Constants.PLAY_TIME_FOR_PLAYER);
        timer = totalTime;

        RpcOnTimerReset(playerId, totalTime); // UI reset on all clients

        while (timer > 0)
        {
            if (gameEnded)
            {
                isTimerRunning = false;
                yield break;
            }

            // Only drain the per-turn timer while BOTH players are present and the
            // game isn't paused. On a disconnect the remaining player gets a 30s
            // waiting/reconnect panel (NetworkGameManager sets IsPaused=true and
            // currentPlayerCount<2) — without this gate the turn timer kept draining
            // and could end/switch the turn during that wait. IsPaused also covers a
            // player merely backgrounding the app (count may still be 2); count covers
            // reconnect/setup timing. Holding here freezes the bar at its last fill
            // (no RpcOnTimerUpdate, so no bandwidth/visual jump) and resumes on return.
            NetworkGameManager ngm = NetworkGameManager.Instance;
            // QA 9 Nov ("after disconnection the turn passes to the opponent"): also held while a player is away
            // (AwayClock, from 5 s of silence). IsPaused / the player count only change once the transport drops the
            // connection (KCP, 20 s), so the 25 s turn of a phone that lost its network ran out and the server
            // passed the turn on before anyone noticed the drop.
            bool canRunTurnTimer = ngm != null && !ngm.IsPaused && ngm.currentPlayerCount >= 2 && !AwayClock.Running;
            if (!canRunTurnTimer)
            {
                yield return null;
                continue;
            }

            timer -= Time.deltaTime;
            RpcOnTimerUpdate(playerId, timer);
            yield return null;
        }

        timer = 0;
        isTimerRunning = false;

        if (gameEnded) yield break;
        MatchFlow.Log("Carrom", $"turn timer ran out for {MatchFlow.Who(playerId)}");

        // The SERVER switches the turn itself, immediately — the old flow sent
        // RpcOnTimerEnd and waited for a client to answer with CmdSwitchTurnByPlayerId.
        // That full round-trip left the timed-out client OWNING the striker (its
        // FixedUpdate Y-pin + ClientToServer stream still active) for RTT longer than
        // needed, widening the race that desynced the striker Y between the screens.
        if (!ServerSwitchTurnFrom(playerId, allowOffline: true))
        {
            Debug.LogWarning($"[Carrom][Server] Timer-end turn switch from {playerId} failed — retrying once.");
            this.Delay(0.5f, () =>
            {
                if (gameEnded || PlayercurrentTurnId != playerId) return;
                ServerSwitchTurnFrom(playerId, allowOffline: true);
            });
        }

        RpcOnTimerEnd(playerId);
    }

    // Client-side cleanup only (aim UI off, touch released). The turn switch itself
    // now happens server-side in ServerTimerRoutine — no client command round-trip.
    [ClientRpc]
    void RpcOnTimerEnd(string playerId)
    {
        if (gameEnded || ResultManager.isGameFinished || ResultManager.GameSpawnedFinished) return;
        Debug.Log("⏰ Timer Ended for " + playerId);
        if (PlayerPuck.Instance == null) return;
        PlayerPuck.Instance.isTouch = false;
        PlayerPuck.Instance.arrow.SetActive(false);
        PlayerPuck.Instance.tutorial.SetActive(false);
        PlayerPuck.Instance.tutorialShowDelay = 2f;

        //   if (staticVariables.UserProfiledata.user._id.ToString() == playerId)
        //      StartCoroutine(BEKStudio.GameController.Instance.WaitForPucks());
    }

    // Called on all clients when server reports timer ended

    #endregion

    [ClientRpc]
    void RpcOnTimerReset(string playerId, float total)
    {
        Debug.Log($"⏰ Timer Reset - Player: {playerId}, My ID: {staticVariables.UserProfiledata.user._id}");

        // ✅ SABHI CLIENTS KE LIYE SAME LOGIC
        bool isMyTurn = playerId == staticVariables.UserProfiledata.user._id.ToString();

        if (MirrorNetwork.Instance.isMasterClient)
        {
            // Master client ke screen par:
            // Home = Master, Away = Opponent
            BEKStudio.GameController.Instance.topHomeAvatarTimer.fillAmount = isMyTurn ? 1 : 0;
            BEKStudio.GameController.Instance.topAwayAvatarTimer.fillAmount = isMyTurn ? 0 : 1;
        }
        else
        {
            // Non-master client ke screen par:
            // Home = Opponent, Away = Self
            BEKStudio.GameController.Instance.topHomeAvatarTimer.fillAmount = isMyTurn ? 0 : 1;
            BEKStudio.GameController.Instance.topAwayAvatarTimer.fillAmount = isMyTurn ? 1 : 0;
        }
    }

    [ClientRpc]
    void RpcOnTimerUpdate(string playerId, float current)
    {
        float fill = Mathf.InverseLerp(0, totalTime, current);
        //Debug.Log($"⏰ Timer Update - Player: {playerId}, Fill: {fill}, My ID: {staticVariables.UserProfiledata.user._id}");

        // ✅ SABHI CLIENTS KE LIYE SAME LOGIC
        bool isMyTurn = playerId == staticVariables.UserProfiledata.user._id.ToString();

        if (MirrorNetwork.Instance.isMasterClient)
        {
            // Master client
            BEKStudio.GameController.Instance.topHomeAvatarTimer.fillAmount = isMyTurn ? fill : 0;
            BEKStudio.GameController.Instance.topAwayAvatarTimer.fillAmount = isMyTurn ? 0 : fill;
        }
        else
        {
            // Non-master client  
            BEKStudio.GameController.Instance.topHomeAvatarTimer.fillAmount = isMyTurn ? 0 : fill;
            BEKStudio.GameController.Instance.topAwayAvatarTimer.fillAmount = isMyTurn ? fill : 0;
        }
    }
    [Command(requiresAuthority = false)]
    public void CmdGameStateWin(string PlayerId)
    {
        MatchFlow.SendResult(BEKStudio.GameController.currentHomeScore == BEKStudio.GameController.currentAwayScore ? "draw"
            : BEKStudio.GameController.currentHomeScore > BEKStudio.GameController.currentAwayScore ? NetworkGameManager.Instance?.creatorData?.playerId
            : NetworkGameManager.Instance?.joinerData?.playerId,
            $"game over — {MatchFlow.Who(PlayerId.ToString())} reported a win, higher board score wins", BEKStudio.GameController.FlowScores());
        ServerReportResult(ScoreWinner(), "game over by board score");
        StopAllTurnLogic();
        RpcGameStateWin(PlayerId);
        this.Delay(5, () =>
       {
           "Destroy After Delay".Show();
           NetworkGameManager.Instance.currentServerRequestId.Show("Current Server Id");
           MirrorNetwork.Instance.edgegapAPIClient.CleanupServer(NetworkGameManager.Instance.currentServerRequestId);
           //RpcCleanUp(NetworkGameManager.Instance.requestId);
       });
    }
     [ClientRpc]
    public void RpcGameStateWin(string PlayerId)
    {
        // ResultManagerForCarrom.instance.WinPlayer(true, PlayerId);
        if (ResultManager.GameSpawnedFinished == false)
        {
            ResultManager.GameSpawnedFinished = true;
            GameObject enemyPrefab = Resources.Load<GameObject>("WinLoseGameManager");

            if (enemyPrefab != null)
            {
                "1".Show();
                // Spawn at position (0,0,0)
                var gameObject = Instantiate(enemyPrefab, Vector3.zero, Quaternion.identity);
                var resultManager = gameObject.GetComponent<ResultManager>();
                Debug.Log("currentHomeScore"+BEKStudio.GameController.currentHomeScore);
                Debug.Log("currentAwayScore"+BEKStudio.GameController.currentAwayScore);
                if (BEKStudio.GameController.currentHomeScore == BEKStudio.GameController.currentAwayScore)
                {
                    resultManager.Draw();
                }
                else
                {
                    if (BEKStudio.GameController.currentHomeScore > BEKStudio.GameController.currentAwayScore)
                    {
                       BEKStudio.GameController.Instance.gameWinner = NetworkGameManager.Instance.creatorData.playerId;
                    }
                    else if (BEKStudio.GameController.currentAwayScore > BEKStudio.GameController.currentHomeScore)
                   {
                      BEKStudio.GameController.Instance.gameWinner = NetworkGameManager.Instance.joinerData.playerId;
                   }
                    resultManager.HandleGameResultAltMultiplayer(true, BEKStudio.GameController.Instance.gameWinner);
                }
                
            }
            else
            {
                Debug.LogError("WinLose GameManager prefab not found!");
            }
        }
    }
    [Command(requiresAuthority = false)]
    public void CmdGameStatelose(string PlayerId)
    {
        MatchFlow.SendResult(BEKStudio.GameController.currentHomeScore == BEKStudio.GameController.currentAwayScore ? "draw"
            : BEKStudio.GameController.currentHomeScore > BEKStudio.GameController.currentAwayScore ? NetworkGameManager.Instance?.creatorData?.playerId
            : NetworkGameManager.Instance?.joinerData?.playerId,
            $"game over — {MatchFlow.Who(PlayerId.ToString())} reported a loss, higher board score wins", BEKStudio.GameController.FlowScores());
        ServerReportResult(ScoreWinner(), "game over by board score");
        StopAllTurnLogic();
        RpcGameStatelose(PlayerId);
        this.Delay(5, () =>
       {
           "Destroy After Delay".Show();
           NetworkGameManager.Instance.currentServerRequestId.Show("Current Server Id");
           MirrorNetwork.Instance.edgegapAPIClient.CleanupServer(NetworkGameManager.Instance.currentServerRequestId);
           //RpcCleanUp(NetworkGameManager.Instance.requestId);
       });
    }

    [Command(requiresAuthority = false)]
    public void CmdSetPosition(float x, float y)
    {
        var pp = playerPuck.GetComponent<PlayerPuck>();
        pp.rb.linearVelocity = Vector2.zero;

        // The server owns the actual board position. The client may view the board from its
        // own side, so never trust an incoming Y blindly; derive the legal baseline from the
        // current turn holder and use the command only for lane X.
        float snappedY = GetAuthoritativeStrikerBaselineY(pp, PlayercurrentTurnId, y);
        float clampedX = ClampStrikerX(x);

        playerPuck.transform.localPosition = new Vector2(clampedX, snappedY);
        ApplyRigidbodyToCurrentStrikerTransform(pp);
        ClearStrikerNetworkTransformBuffers();
    }
    [ClientRpc]
    public void RpcGameStatelose(string PlayerId)
    {
        // ResultManagerForCarrom.instance.WinPlayer(false, PlayerId);
        if (ResultManager.GameSpawnedFinished == false)
        {
            ResultManager.GameSpawnedFinished = true;
            GameObject enemyPrefab = Resources.Load<GameObject>("WinLoseGameManager");

            if (enemyPrefab != null)
            {
                "1".Show();
                // Spawn at position (0,0,0)
                var gameObject = Instantiate(enemyPrefab, Vector3.zero, Quaternion.identity);
                var resultManager = gameObject.GetComponent<ResultManager>();
                Debug.Log("currentHomeScore"+BEKStudio.GameController.currentHomeScore);
                Debug.Log("currentAwayScore"+BEKStudio.GameController.currentAwayScore);
                if (BEKStudio.GameController.currentHomeScore == BEKStudio.GameController.currentAwayScore)
                {
                    resultManager.Draw();
                }
                else
                {
                    if (BEKStudio.GameController.currentHomeScore > BEKStudio.GameController.currentAwayScore)
                    {
                       BEKStudio.GameController.Instance.gameWinner = NetworkGameManager.Instance.creatorData.playerId;
                    }
                    else if (BEKStudio.GameController.currentAwayScore > BEKStudio.GameController.currentHomeScore)
                   {
                      BEKStudio.GameController.Instance.gameWinner = NetworkGameManager.Instance.joinerData.playerId;
                   }
                    resultManager.HandleGameResultAltMultiplayer(true, BEKStudio.GameController.Instance.gameWinner);
                }
                    
            }
            else
            {
                Debug.LogError("WinLose GameManager prefab not found!");
            }
        }
    }
    [ClientRpc]
    public void RpcResetStrikerPosition()
    {
        if (playerPuck == null && PlayerPuck.Instance != null) playerPuck = PlayerPuck.Instance.gameObject;   // QA 3 Nov
        if (playerPuck != null) playerPuck.GetComponent<PlayerPuck>().ResetPosition();
    }
}
