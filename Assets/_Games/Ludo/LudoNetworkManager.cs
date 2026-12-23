
using Mirror;
using Newtonsoft.Json.Linq;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityExtensions;

public class LudoNetworkManager : NetworkBehaviour, IMultiSeatTable
{



    public static LudoNetworkManager instance;

    public List<NetworkConnectionToClient> players = new List<NetworkConnectionToClient>();


    #region Game Timer Syncing
    [Header("UI Timer")]
    // public TextMeshProUGUI countDownGameTimer;

    [Header("Countdown Settings")]
    [SyncVar(hook = nameof(OnTimeChanged))]
    public int remainingTime = 900;

    public int remainingminutes;
    public int remainingseconds;

    private Coroutine countdownCoroutine;

    // 15 minutes for 2 players; a table of 3-4 gets 25 (QA 19 Oct: 15 minutes was too short for 4 players).
    // Owner 15 Dec 12:29 PM ("ludo four player pe match timer ek ghante ka ... sirf four token ke liye, jo of course gold
    // wale honge"): a 3-4 seat table played to ALL 4 TOKENS HOME gets an hour.
    static int MatchSeconds => MatchSeats.Active && MatchSeats.Current.Count > 2 ? (WinTokens == 4 ? 60 * 60 : 25 * 60) : AiSeat.MatchSeconds(15 * 60);

    /// <summary>
    /// The table's win rule, from the deployment's environment (the backend passes the challenge's win_tokens as
    /// WinTokens): 4 = ALL 4 TOKENS HOME, the Select Win Rule pick of a 3-4 seat friends table (QuickPlayPanel.WinTokens,
    /// Gold only); anything else = the first token home wins (QA 7 Dec). Two seats always play to 4 tokens home.
    /// </summary>
    static int WinTokens => winTokens ??= EnvInt("WinTokens") == 4 ? 4 : 1;
    static int? winTokens;

    // The API stops a match server 25 minutes after it started (MatchServerApi), result or not. The clock must run out
    // before that, with time left to send the result (MatchServerApi.ResultDelaySeconds) - QA 22 Oct: a 4-player
    // clock of 25 minutes that only started once all seats had joined never reached 0; the server was stopped first,
    // the phones sat on the board and no winner was reported (everyone was charged).
    // A table that needs longer (the hour of ALL 4 TOKENS HOME) is told by the backend how long it keeps this server:
    // env ServerMinutes. Not set = 25, as before, so the clock never outlives the server.
    static float ServerLifetimeSeconds => MatchLifetime.Minutes * 60f;

    static int EnvInt(string name)
    {
        try { return int.TryParse(System.Environment.GetEnvironmentVariable(name)?.Trim(), out int v) ? v : 0; }
        catch (System.Exception) { return 0; }
    }

    /// <summary>Seconds of server life left for the match clock (measured from this server's start).</summary>
    static int LifetimeLeft => MatchLifetime.SecondsLeft;

    [Server]
    private IEnumerator ServerCountdown()
    {
        // A challenge: the panel's minutes for this game (MatchLifetime.Clock), whatever MatchSeconds says.
        remainingTime = TournamentSeats.Active ? Mathf.Min(MatchSeconds, LifetimeLeft) : MatchLifetime.Clock(MatchSeconds);
        int clock = remainingTime;
        Debug.Log("Server Countdown Started." + remainingTime);
        if (MatchSeats.Active && MatchSeats.Current.Count > 2)
            MatchFlow.Log("Ludo", $"match clock {remainingTime / 60}:{remainingTime % 60:00}, " +
                                  $"{(WinTokens == 4 ? "all 4 tokens home" : "first token home")} wins, server life {ServerLifetimeSeconds / 60:0} min");
        while (remainingTime > 0)
        {
            // Pause the 5-min game clock whenever a player has dropped — wait until both
            // players are present again before ticking. Without this, the timer keeps
            // draining while one side is in the reconnect window and can end the game
            // even though the disconnected player still has time to come back.
            // ...but never past the server's lifetime: a pause eats into the clock once the end of that is near.
            // QA 6 Nov: also while a player is away but not yet dropped (AwayClock: 5 s of silence until the transport's
            // ~20 s timeout) - the phones freeze their bars from the moment the Waiting-for-opponent panel shows.
            while ((TableShort() || AwayClock.Running) && LifetimeLeft > remainingTime)
            {
                yield return new WaitForSeconds(0.5f);
            }

            remainingTime = Mathf.Min(remainingTime - 1, LifetimeLeft); // SyncVar updates all clients automatically
            yield return new WaitForSeconds(1f);
        }
        //while (remainingTime > 0)
        //{
        //   // if (!NetworkGameManager.Instance.IsPaused)
        //        remainingTime--;

        //    yield return new WaitForSeconds(1f);
        //}
        if (NetworkGameManager.ServerMatchDecided) yield break;   // already won, or decided by a disconnect
        MatchFlow.Log("Ludo", $"match timer ran out ({clock / 60}:{clock % 60:00}) — winner by tokens home");
        if (serverAuthority && board != null)
        {
            ServerTimeOver();
            yield break;
        }
        // Who is ahead comes from the last board the players reported (SaveBoardState). The dedicated server is not
        // a player: its own playerObjects[].finishedPawns never count up, so they always said "tie" → creator won.
        int creatorFinished, joinerFinished, creatorProgress, joinerProgress;
        bool fromBoard = GameGUIController.TryReportedBoardScore(out creatorFinished, out joinerFinished,
                                                                 out creatorProgress, out joinerProgress);
        if (!fromBoard)
        {
            var players = LudoGame.GameManager.Instance != null ? LudoGame.GameManager.Instance.playerObjects : null;
            creatorFinished = players != null && players.Count > 0 ? players[0].finishedPawns : 0;
            joinerFinished = players != null && players.Count > 1 ? players[1].finishedPawns : 0;
            creatorProgress = joinerProgress = 0;
        }

        string winnerID;

        // More tokens home wins; level → further along the track wins; still level → the creator (as before).
        if (creatorFinished != joinerFinished)
            winnerID = creatorFinished > joinerFinished ? NetworkGameManager.Instance.creatorData.playerId : NetworkGameManager.Instance.joinerData.playerId;
        else if (creatorProgress != joinerProgress)
            winnerID = creatorProgress > joinerProgress ? NetworkGameManager.Instance.creatorData.playerId : NetworkGameManager.Instance.joinerData.playerId;
        else
            winnerID = NetworkGameManager.Instance.creatorData.playerId;

        MatchFlow.SendResult(winnerID,
            $"match time over — tokens home {creatorFinished}–{joinerFinished}, progress {creatorProgress}–{joinerProgress}" +
            (fromBoard ? " (reported board)" : " (no reported board — server count)") +
            (creatorFinished == joinerFinished && creatorProgress == joinerProgress ? ", level — creator wins the tie" : ""),
            GameGUIController.FlowHomeCounts());
        RpcTimerEnded(winnerID);
    }

    // This runs on all clients whenever remainingTime changes
    private void OnTimeChanged(int oldTime, int newTime)
    {
        if (GameGUIController.insta.countDownGameTimer == null) return;
        int minutes = newTime / 60;
        int seconds = newTime % 60;

        GameGUIController.insta.countDownGameTimer.text = $"{minutes:00}:{seconds:00}";

        if (newTime > 180)
            GameGUIController.insta.countDownGameTimer.color = Color.green;
        else if (newTime > 60)
            GameGUIController.insta.countDownGameTimer.color = Color.white;
        else
            GameGUIController.insta.countDownGameTimer.color = Color.red;
    }

    [ClientRpc]
    private void RpcTimerEnded(string winnerID)
    {
        GameGUIController.insta.countDownGameTimer.text = "00:00";
        GameGUIController.insta.countDownGameTimer.color = Color.red;
        if (IsMultiSeat)
        {
            LudoFourPlayerResult.Show(winnerID, LudoFourPlayerResult.TimeOver);
            return;
        }

        NetworkGameManager.Instance.CmdPlayerFinished(true, winnerID);
    }
    #endregion
    void Awake()
    {
        instance = this;
        MultiSeatTable.Register(this);

    }





    public override void OnStartServer()
    {
        base.OnStartServer();
        Debug.Log("✅ OnStartServer called - Server started");
        ServerInitSeats();

        if (NetworkServer.active)
        {
            Debug.Log("🔄 Waiting for players to connect...");
            this.DelayUntil(() => AiSeat.Connections >= SeatCount || JoinWindowOver, () =>
            {

                Debug.Log($"✅ {NetworkServer.connections.Count} players connected, setting players...");
                GameGUIController.FlowMatchStarted();
                if (ServerAuthorityEnabled)
                    this.DelayUntil(() => MatchSeats.Active
                                          ? MatchSeats.Current.AllConnected || JoinWindowOver
                                          : NetworkGameManager.Instance != null
                                            && !string.IsNullOrEmpty(NetworkGameManager.Instance.creatorData.playerId)
                                            && !string.IsNullOrEmpty(NetworkGameManager.Instance.joinerData.playerId),
                                    ServerStartBoard);
                this.Delay(4, () =>
                {

                    if (countdownCoroutine != null)
                        StopCoroutine(countdownCoroutine);
                    countdownCoroutine = StartCoroutine(ServerCountdown());
                    MatchFlow.Log("Ludo", $"match timer started ({remainingTime / 60}:{remainingTime % 60:00}) — {GameGUIController.FlowWho(0)} vs {GameGUIController.FlowWho(1)}");
                });
            });
        }
    }






    // ═══════════════════════ SERVER-AUTHORITATIVE LUDO (behind a switch) ═══════════════════════
    // With the switch on, the match server rolls every die, checks every move against its own board
    // (LudoServerBoard), passes the turn and decides the result. Phones only ASK (CmdRequestRoll / CmdRequestMove)
    // and play back what the server sends (RpcServerDice / RpcServerMove / RpcServerTurn / RpcMatchWon) — only the
    // server can send a ClientRpc, so a modified phone can no longer pick its dice, move for the opponent, skip turns
    // or announce a win. The old relayed DiceRoll / PawnMove / turn events are ignored while it is on.
    //
    // OFF until tested on two phones against a match server built with it. To switch on: set ServerAuthorityEnabled
    // = true in BOTH repos (ClientSide + ServerSide), deploy the match server and publish the code together — the RPCs
    // and the SyncVar below must be identical on both sides.
    public const bool ServerAuthorityEnabled = true;

    /// <summary>Set by the server when it runs the board; clients read it to decide whose rules they follow.</summary>
    [SyncVar] public bool serverAuthority;

    public static bool ServerAuthority => instance != null && instance.serverAuthority;

    // The phone's own turn bar is 10 s (LudoGame.GameManager.playerTime; owner, 4 Dec: turn times halved); the server
    // waits a little longer and then plays the turn itself (ServerAutoPlay). It was 24 against that 10 s bar - the
    // "turn change takes long / looks stuck" of QA 7 Dec (Ludo 4P): 14 s of a full board doing nothing.
    const float DefaultTurnSeconds = 10f;   // bar 8 s (Tabish GP-286, 16 Dec: like Snake & Ladder); was 12 against a 10 s bar
    const float BarSeconds = 8f;            // the phones' bar: LudoGame.GameManager.playerTime
    // A tournament's own turn length (admin panel, env TurnSeconds) is the phones' bar there (they read it from the
    // tournament's page); the server again waits the same 2 s longer than the bar.
    static float turnSeconds = -1f;
    static float TurnSeconds => turnSeconds > 0f ? turnSeconds
        : turnSeconds = TournamentSeats.TurnSeconds(BarSeconds) + (DefaultTurnSeconds - BarSeconds);
    // A seat that is away (dropped, or silent - ServerWatchSilence) gets its turns played after this, not after a full
    // turn: QA 7 Dec, "when one player disconnects the other 3 are stuck".
    const float AwayTurnSeconds = 2f;
    const float AfterDiceSeconds = 1.6f;    // dice animation (0.6 s) + the 1 s the phone waits before passing
    const float MoveSecondsPerSquare = 0.13f;   // LudoPawnController.singlePathSpeed

    LudoServerBoard board;
    int creatorPl;                          // creator's index in the phones' playerObjects (sorted by user id)
    bool passingTurn, matchOver;
    float turnDeadline;
    int rollSerial;                         // bumps on every roll: a delayed automatic move checks it is still that roll

    /// <summary>Seconds <paramref name="pl"/> gets for a turn: a full turn, or AwayTurnSeconds while away.</summary>
    float TurnFor(int pl) => seatAway.Contains(pl) ? AwayTurnSeconds : TurnSeconds;
    Coroutine turnClock;

    [Server]
    void ServerStartBoard()
    {
        if (MatchSeats.Active)
        {
            // N players: player index = seat (MatchSeats, from the deployment's Seats list); seat 0 starts.
            creatorPl = 0;
            board = new LudoServerBoard(0, System.Environment.TickCount, MatchSeats.Current.Count);
        }
        else
        {
            var ngm = NetworkGameManager.Instance;
            // Phones bubble-sort playerObjects with string.CompareOrdinal(a, b) > 0 → swap; the first one starts (firstPlayerInGame = 0).
            creatorPl = string.CompareOrdinal(ngm.creatorData.playerId, ngm.joinerData.playerId) > 0 ? 1 : 0;
            board = new LudoServerBoard(0, System.Environment.TickCount);
        }
        serverAuthority = true;
        boardStarted = true;
        if (MatchSeats.Active)
            for (int s = 0; s < board.Seats; s++) ServerSetSeat(s, connected: MatchSeats.Current.IsConnected(s));
        ServerPublishBoard();
        // Only a seat that is not connected now never came. seatFirstSeen fills from the Ludo scene's seat events, and
        // phones that connected before the server changed to the Ludo scene are not in it yet: testing it here put
        // three connected players out at the start and handed the 4th the win (Ludo 4P, 27 Oct, 77ec5602).
        if (MatchSeats.Active)
            for (int s = 0; s < board.Seats; s++)
                if (!MatchSeats.Current.IsConnected(s) && !seatFirstSeen.Contains(s))
                    ServerSeatGone(s, SeatAbandoned, $"did not join within {JoinWindowSeconds:0} s");
        if (matchOver) return;   // only one player ever joined: they won
        turnDeadline = Time.time + TurnSeconds + 10f;   // first turn: the phones are still setting up
        if (turnClock != null) StopCoroutine(turnClock);
        turnClock = StartCoroutine(ServerTurnClock());
        if (AiSeat.Active) StartCoroutine(ServerAiTurns());
        MatchFlow.Log("Ludo", $"server runs the board — {FlowPlayers()}, {FlowName(board.Turn)} starts");
    }

    /// <summary>Players this match waits for: the deployment's seat count, else 2.</summary>
    static int SeatCount => MatchSeats.Active ? MatchSeats.Current.Count : 2;

    /// <summary>Fewer than 2 players connected: the clocks wait (2 players: one of them dropped).</summary>
    static bool TableShort()
    {
        if (MatchSeats.Active) return MatchSeats.Current.ConnectedCount < 2;
        return NetworkGameManager.Instance != null && NetworkGameManager.Instance.currentPlayerCount < 2;
    }

    string FlowPlayers()
    {
        var names = new List<string>();
        for (int s = 0; s < board.Seats; s++) names.Add(FlowName(s));
        return string.Join(" vs ", names);
    }

    string IdOfPl(int pl)
    {
        if (MatchSeats.Active) return MatchSeats.Current.IdOf(pl);
        var ngm = NetworkGameManager.Instance;
        return pl == creatorPl ? ngm.creatorData.playerId : ngm.joinerData.playerId;
    }

    string FlowName(int pl) => MatchFlow.Who(IdOfPl(pl));

    int PlOf(NetworkConnectionToClient conn)
    {
        if (MatchSeats.Active) return conn == null ? -1 : MatchSeats.Current.SeatOfConnection(conn.connectionId);
        var ngm = NetworkGameManager.Instance;
        string id = MatchFlow.IdOf(conn);
        if (ngm == null || string.IsNullOrEmpty(id)) return -1;
        if (id == ngm.creatorData.playerId) return creatorPl;
        if (id == ngm.joinerData.playerId) return 1 - creatorPl;
        return -1;
    }

    /// <summary>A phone asks to roll its die.</summary>
    [Command(requiresAuthority = false)]
    public void CmdRequestRoll(NetworkConnectionToClient sender = null)
    {
        if (!serverAuthority || board == null || matchOver || passingTurn) return;
        int pl = PlOf(sender);
        if (pl < 0) return;
        if (pl != board.Turn)
        {
            MatchFlow.Flag("Ludo", sender, "out_of_turn", "asked to roll on the opponent's turn");
            return;
        }
        if (board.PendingSteps != 0)
        {
            MatchFlow.Flag("Ludo", sender, "roll_twice", $"asked to roll again before moving the {board.PendingSteps}");
            return;
        }

        ServerRoll(pl, false);
    }

    /// <summary>Roll for <paramref name="pl"/> (asked by the phone, or <paramref name="auto"/>: the server plays a turn
    /// that ran out). Returns the roll waiting for a move, or 0 when the turn passed (no legal move / third 6).</summary>
    [Server]
    int ServerRoll(int pl, bool auto)
    {
        int steps = board.Roll(pl);
        rollSerial++;
        board.SixesThisTurn = steps == 6 ? board.SixesThisTurn + 1 : 0;
        MatchFlow.Log("Ludo", $"{FlowName(pl)} rolled a {steps} (server dice{(auto ? ", automatic" : "")})");
        RpcServerDice(pl, steps);
        RecordTurn(pl, "ROLL", new JObject { ["die"] = steps, ["auto"] = auto }, pl);

        if (board.SixesThisTurn == 3)
        {
            MatchFlow.Log("Ludo", $"third 6 in a row — {FlowName(pl)} loses the turn");
            RecordTurn(pl, "PASS", new JObject { ["reason"] = "third_six" }, OtherPl(pl));
            ServerPassTurn(AfterDiceSeconds);
            return 0;
        }
        var legal = board.LegalPawns(pl, steps);
        if (legal.Count == 0)
        {
            MatchFlow.Log("Ludo", $"{FlowName(pl)} has no legal move with a {steps}");
            RecordTurn(pl, "PASS", new JObject { ["reason"] = "no_move" }, OtherPl(pl));
            ServerPassTurn(AfterDiceSeconds);
            return 0;
        }
        board.PendingSteps = steps;
        turnDeadline = Time.time + TurnFor(pl);
        // QA 3 Nov: the reconnect snapshot carries this roll, so a phone that drops before the dice reach it can still
        // move after it is back (before, it showed the dice to roll again and the server refused: "roll_twice").
        ServerPublishBoard();
        return steps;
    }

    /// <summary>A phone asks to move one of its tokens by the server's last roll.</summary>
    [Command(requiresAuthority = false)]
    public void CmdRequestMove(int pawn, NetworkConnectionToClient sender = null)
    {
        if (!serverAuthority || board == null || matchOver || passingTurn) return;
        int pl = PlOf(sender);
        if (pl < 0) return;
        if (pl != board.Turn)
        {
            MatchFlow.Flag("Ludo", sender, "out_of_turn", $"asked to move token {pawn + 1} on the opponent's turn");
            return;
        }
        int steps = board.PendingSteps;
        if (steps <= 0)
        {
            MatchFlow.Flag("Ludo", sender, "move_without_roll", $"asked to move token {pawn + 1} without a roll");
            return;
        }
        if (!board.CanMove(pl, pawn, steps))
        {
            int at = pawn >= 0 && pawn < 4 ? board.Pos[pl][pawn] : -99;
            MatchFlow.Flag("Ludo", sender, "illegal_move", $"token {pawn + 1} by {steps} from {(at < 0 ? "base" : "square " + at)}");
            return;
        }

        ServerMove(pl, pawn, false);
    }

    /// <summary>Move <paramref name="pawn"/> of <paramref name="pl"/> by the pending roll (already checked legal).</summary>
    [Server]
    void ServerMove(int pl, int pawn, bool auto)
    {
        int steps = board.PendingSteps;
        var r = board.Apply(pl, pawn, steps);
        board.PendingSteps = 0;
        MatchFlow.Log("Ludo", $"{FlowName(pl)} moved token {pawn + 1} by {steps}{(auto ? " (automatic, furthest token)" : "")}: {(r.From < 0 ? "base" : "square " + r.From)} → " +
                              (r.ReachedHome ? "home" : "square " + r.To));
        foreach (var c in r.Captures)
            MatchFlow.Log("Ludo", $"{FlowName(c.Seat)}'s token {c.Pawn + 1} was captured by {FlowName(pl)} — back to base");
        if (r.ReachedHome)
            MatchFlow.Log("Ludo", $"{FlowName(pl)}'s token {pawn + 1} is home ({board.HomeCount(pl)}/4)");
        RpcServerMove(pl, pawn, steps);
        ServerPublishBoard();
        RecordTurn(pl, "MOVE", new JObject { ["token"] = pawn, ["steps"] = steps, ["from"] = r.From, ["to"] = r.To,
                                             ["captured"] = r.Captured >= 0, ["home"] = r.ReachedHome },
                   r.ExtraRoll || r.Won ? pl : OtherPl(pl));

        if (r.Won)
        {
            ServerWin(pl, "all 4 tokens home");
            return;
        }
        // QA 7 Dec (Ludo 4P): "1st bead home will decide the game winner and game will end." 3-4 seats only; the
        // 2-player game still plays to 4 tokens home, and so does a table that picked ALL 4 TOKENS HOME (r.Won above).
        if (board.Seats > 2 && r.ReachedHome && WinTokens != 4)
        {
            ServerWin(pl, "first token home");
            return;
        }
        // The phone animates step by step (MoveBySteps: 0.13 s a square), then runs its own extra-roll / turn-end.
        // Was 1 + 0.35 a square and another 1 s before the turn passed: up to 4 s of nothing after a 6 (QA 19 Oct).
        float moveSeconds = 0.4f + steps * MoveSecondsPerSquare;
        if (r.ExtraRoll)
        {
            MatchFlow.Log("Ludo", $"{FlowName(pl)} rolls again ({(r.Captured >= 0 ? "capture" : r.ReachedHome ? "token home" : "rolled a 6")})");
            turnDeadline = Time.time + moveSeconds + TurnFor(pl);
        }
        else
        {
            ServerPassTurn(moveSeconds + 0.3f);
        }
    }

    // ── a tournament's turns (TournamentTurns, 2-player matches): seat 0 is the creator (PlayerA) ──────────────

    int SeatOf(int pl) => MatchSeats.Active || board == null || board.Seats != 2 ? -1 : pl == creatorPl ? 0 : 1;
    static int OtherPl(int pl) => 1 - pl;

    /// <summary>One turn: what <paramref name="pl"/> did, the 4 tokens of each seat after it and whose turn is next.</summary>
    void RecordTurn(int pl, string action, JObject data, int nextPl)
    {
        if (!TournamentTurns.Active || SeatOf(pl) < 0) return;
        var tokens = new JArray();
        foreach (int seatPl in new[] { creatorPl, 1 - creatorPl }) tokens.Add(new JArray(board.Pos[seatPl]));
        TournamentTurns.Add(SeatOf(pl), IdOfPl(pl), action, data, new JObject { ["tokens"] = tokens, ["turn"] = SeatOf(nextPl) });
    }

    [Server]
    void ServerPassTurn(float delay)
    {
        passingTurn = true;
        board.PendingSteps = 0;
        this.Delay(delay, () =>
        {
            if (matchOver) return;
            int next = board.NextTurn();
            if (next >= 0) board.Turn = next;
            board.PendingSteps = 0;
            board.SixesThisTurn = 0;
            passingTurn = false;
            turnDeadline = Time.time + TurnFor(board.Turn);
            ServerPublishBoard();
            MatchFlow.Log("Ludo", $"turn → {FlowName(board.Turn)}");
            RpcServerTurn(board.Turn);
        });
    }

    // The server's own turn timer: a player who neither rolls nor moves has the turn played for them (the phone's bar
    // runs the same time locally; this one is the one that counts). Paused while a 2-player opponent is away.
    [Server]
    IEnumerator ServerTurnClock()
    {
        var wait = new WaitForSeconds(0.5f);
        while (!matchOver)
        {
            yield return wait;
            if (board.Seats > 2) ServerWatchSilence();
            if (matchOver) yield break;
            // QA 6 Nov: held while a player is away too (AwayClock), matching the phones' frozen turn bar.
            if (TableShort() || AwayClock.Running) { turnDeadline += 0.5f; continue; }
            if (passingTurn || Time.time < turnDeadline) continue;
            if (board.Seats > 2) { ServerAutoPlay(board.Turn); continue; }
            // 2 players: the turn passes, as before.
            MatchFlow.Log("Ludo", $"turn timer ran out for {FlowName(board.Turn)}" + (board.PendingSteps > 0 ? $" (rolled a {board.PendingSteps}, no move)" : " (did not roll)"));
            RecordTurn(board.Turn, "PASS", new JObject { ["reason"] = "timeout", ["rolled"] = board.PendingSteps }, OtherPl(board.Turn));
            ServerPassTurn(0f);
        }
    }

    // The AI seat's pace: a person looks at the board first, then taps. Well inside TurnSeconds.
    const float AiFirstTurnSeconds = 5f;   // the phone is still setting up the board
    static float AiThinks => Random.Range(0.8f, 2f);

    /// <summary>The server plays the AI seat (AiSeat): its roll, then LudoAi's move, through the same ServerRoll and
    /// ServerMove a phone's taps reach. Held, like the turn clock, while the phone is away.</summary>
    [Server]
    IEnumerator ServerAiTurns()
    {
        int pl = IdOfPl(0) == AiSeat.Id ? 0 : 1;
        bool waiting = false;   // act at actAt, this turn
        float actAt = 0f;
        yield return new WaitForSeconds(AiFirstTurnSeconds);
        var wait = new WaitForSeconds(0.1f);
        while (!matchOver)
        {
            yield return wait;
            if (matchOver) yield break;
            if (passingTurn || board.Turn != pl || TableShort() || AwayClock.Running) { waiting = false; continue; }
            if (!waiting) { waiting = true; actAt = Time.time + AiThinks; continue; }
            if (Time.time < actAt) continue;
            if (board.PendingSteps == 0)
            {
                ServerRoll(pl, false);
                actAt = Time.time + AfterDiceSeconds + Random.Range(0.2f, 1f);
            }
            else
            {
                int steps = board.PendingSteps;
                ServerMove(pl, LudoAi.Choose(board, pl, steps, AiSeat.Level), false);
                actAt = Time.time + 0.4f + steps * MoveSecondsPerSquare + AiThinks;   // a roll again: after this move is shown
            }
        }
    }

    /// <summary>QA 7 Dec (Ludo 4P): "If a turn is missed the dice will roll automatically and the farthest bead will
    /// play the dice amount automatically." It used to pass the turn with nothing played. Counted as a missed turn
    /// (the 4th time-over tie-break).</summary>
    [Server]
    void ServerAutoPlay(int pl)
    {
        board.Missed[pl]++;
        MatchFlow.Log("Ludo", $"turn timer ran out for {FlowName(pl)}" + (board.PendingSteps > 0 ? $" (rolled a {board.PendingSteps}, no move)" : " (did not roll)") +
                              $" — played automatically (missed turns {board.Missed[pl]})");
        if (board.PendingSteps > 0)
        {
            ServerMove(pl, board.FarthestLegalPawn(pl, board.PendingSteps), true);
            return;
        }
        int steps = ServerRoll(pl, true);
        if (steps <= 0) return;   // the turn passed (no legal move / third 6)
        int serial = rollSerial;
        turnDeadline = Time.time + AfterDiceSeconds + TurnSeconds;   // the move below comes first
        // The dice animation first, as for a roll the phone asked for; the player can still move it themselves meanwhile.
        this.Delay(AfterDiceSeconds, () =>
        {
            if (matchOver || passingTurn || board.Turn != pl || rollSerial != serial || board.PendingSteps != steps) return;
            ServerMove(pl, board.FarthestLegalPawn(pl, steps), true);
        });
    }

    /// <summary>A phone asked for the board after (re)joining the scene (GameGUIController, ReconnectGame). QA 3 Nov: the
    /// turn passed or the dice rolled while it was away, and its turn was then missed - it gets a fresh snapshot (turn
    /// and any roll not moved yet), and a full turn when it comes back on its own turn (its bar restarts at full).</summary>
    [Server]
    public void ServerPlayerRejoined(NetworkConnectionToClient conn)
    {
        if (!serverAuthority || board == null || matchOver) return;
        int pl = PlOf(conn);
        if (pl >= 0 && pl == board.Turn && !passingTurn)
        {
            turnDeadline = Mathf.Max(turnDeadline, Time.time + TurnFor(pl));
            MatchFlow.Log("Ludo", $"{FlowName(pl)} is back on their own turn" + (board.PendingSteps > 0 ? $" (rolled a {board.PendingSteps}, not moved yet)" : "") + " — turn timer restarted");
        }
        ServerPublishBoard();
    }

    // Keep the reconnect snapshot on the server's own board (phones' SaveBoardState reports are ignored while on).
    [Server]
    void ServerPublishBoard()
    {
        if (GameGUIController.insta != null)
            GameGUIController.insta.reconnectSnapshot = board.Seats > 2 ? board.SnapshotV2() : board.Snapshot(creatorPl);
    }

    [Server]
    void ServerWin(int pl, string reason)
    {
        matchOver = true;
        if (countdownCoroutine != null) StopCoroutine(countdownCoroutine);
        string winnerId = IdOfPl(pl);
        MatchFlow.SendResult(winnerId, reason, ServerBoardScore());
        // Settlement: on the match server (ServerSide) this submits the result with the deployment's auth; in a
        // player build it only logs. CHECK with the backend that Ludo is not also settled another way.
        ApiAndRoomManager._instance.WinnerLossChallenge(winnerId);
        RpcMatchWon(winnerId);
    }

    [Server]
    void ServerTimeOver()
    {
        if (board.Seats > 2)
        {
            // Rule A: the best-placed player wins (tokens home, then progress; a full tie keeps seat order).
            // QA 7 Dec: tokens out of the yard, then kills, then board position, then fewest missed turns (Ranking).
            var ranking = board.Ranking();
            matchOver = true;
            string topId = IdOfPl(ranking[0]);
            MatchFlow.SendResult(topId, "match time over — ranking " + string.Join(", ", ranking.ConvertAll(s =>
                $"{FlowName(s)} {board.OutCount(s)} out / {board.Kills[s]} kills / progress {board.Progress(s)} / {board.Missed[s]} missed")) + " (server board)", ServerBoardScore());
            ApiAndRoomManager._instance.WinnerLossChallenge(topId);
            int n = board.Seats;
            int[] outs = new int[n], kills = new int[n], progress = new int[n], missed = new int[n];
            for (int s = 0; s < n; s++) { outs[s] = board.OutCount(s); kills[s] = board.Kills[s]; progress[s] = board.Progress(s); missed[s] = board.Missed[s]; }
            RpcTimeOverRanking(ranking.ToArray(), outs, kills, progress, missed);   // before RpcTimerEnded: the result reads it
            RpcTimerEnded(topId);
            return;
        }
        int c = creatorPl, j = 1 - creatorPl;
        int ch = board.HomeCount(c), jh = board.HomeCount(j), cp = board.Progress(c), jp = board.Progress(j);
        int winnerPl = ch != jh ? (ch > jh ? c : j) : cp != jp ? (cp > jp ? c : j) : c;   // level → creator, as before
        matchOver = true;
        string winnerId = IdOfPl(winnerPl);
        MatchFlow.SendResult(winnerId, $"match time over — tokens home {ch}–{jh}, progress {cp}–{jp} (server board)" +
                                       (ch == jh && cp == jp ? ", level — creator wins the tie" : ""), ServerBoardScore());
        ApiAndRoomManager._instance.WinnerLossChallenge(winnerId);
        RpcTimerEnded(winnerId);
    }

    string ServerBoardScore()
    {
        if (board.Seats > 2)
        {
            var parts = new List<string>();
            for (int s = 0; s < board.Seats; s++) parts.Add($"{FlowName(s)} {board.HomeCount(s)}");
            return "tokens home " + string.Join(" – ", parts);
        }
        return $"tokens home {FlowName(creatorPl)} {board.HomeCount(creatorPl)} – {board.HomeCount(1 - creatorPl)} {FlowName(1 - creatorPl)}";
    }

    /// <summary>3-4 seats, time over: the server's ranking (seats best first) and each seat's numbers behind it, for
    /// the result (LudoFourPlayerResult). Sent just before RpcTimerEnded.</summary>
    [ClientRpc]
    void RpcTimeOverRanking(int[] order, int[] outs, int[] kills, int[] progress, int[] missed)
    {
        LudoFourPlayerResult.SetTimeOver(order, outs, kills, progress, missed);
    }

    [ClientRpc]
    void RpcServerDice(int pl, int steps)
    {
        var game = LudoGame.GameManager.Instance != null ? LudoGame.GameManager.Instance.miniGame as LudoGameController : null;
        if (game != null) game.ApplyDice(pl, steps);
    }

    [ClientRpc]
    void RpcServerMove(int pl, int pawn, int steps)
    {
        var game = LudoGame.GameManager.Instance != null ? LudoGame.GameManager.Instance.miniGame as LudoGameController : null;
        if (game != null) game.ApplyMove(pl, pawn, steps);
    }

    [ClientRpc]
    void RpcServerTurn(int pl)
    {
        if (GameGUIController.insta != null) GameGUIController.insta.ApplyServerTurn(pl);
    }

    [ClientRpc]
    void RpcMatchWon(string winnerId)
    {
        if (IsMultiSeat)
        {
            int othersPlaying = 0;
            foreach (var seat in seatList) if (seat.playerId != winnerId && seat.state == SeatPlaying) othersPlaying++;
            LudoFourPlayerResult.Show(winnerId, othersPlaying == 0 ? LudoFourPlayerResult.LastAtTable : LudoFourPlayerResult.FirstHome);
            return;
        }
        NetworkGameManager.Instance.CmdPlayerFinished(true, winnerId);
    }

    // ═══════════════════════ N-PLAYER SEATS (MaxPlayers > 2, ludo-4-player plan §4.2–4.4) ═══════════════════════
    // Every phone sees the table through seatList (who sits where, playing / finished / left / abandoned, connected).
    // A seat that leaves or is abandoned is skipped and its tokens go home; the others play on. The match is reported
    // once, when one seat is left playing (rule A: that seat wins) or someone gets all 4 tokens home.

    public const int SeatPlaying = 0, SeatFinished = 1, SeatLeft = 2, SeatAbandoned = 3;
    /// <summary>Out for disconnecting too often (<see cref="SeatDisconnectLimit"/>); SeatAbandoned is the 30 s drop.</summary>
    public const int SeatKicked = 4;

    /// <summary>The seat no longer plays: it left, dropped for too long, or reconnected too often.</summary>
    public static bool IsOut(int state) => state == SeatLeft || state == SeatAbandoned || state == SeatKicked;

    [System.Serializable]
    public struct SeatInfo
    {
        public int seat;
        public string playerId;
        public string name;
        public int state;
        public bool connected;
    }

    /// <summary>2 for a normal match; 3–4 when the deployment seats more players.</summary>
    [SyncVar] public int seatCount = 2;
    public readonly SyncList<SeatInfo> seatList = new SyncList<SeatInfo>();

    /// <summary>This table has more than 2 seats (readable on phones and on the server).</summary>
    public static bool IsMultiSeat => instance != null && instance.seatCount > 2;

    // 30 s, the same as 2 players: QA asked for a player away longer than that to be out (29 Oct), after a day at 90 s.
    // A killed phone that takes longer to open again is out by the time MatchResume brings it back.
    public const float SeatDropGraceSeconds = 30f;

    // A seat that never connects (QA 22 Oct: a phone that came in ~30 s late sat on a blank screen; one that never
    // comes kept the others waiting until the API stopped the server). Once the first player is in, the others have
    // this long; then the match starts with whoever is there (at least 2) and the missing seats are out
    // (SeatAbandoned) - a phone arriving after that is told so (ShowRemoved) instead of waiting on an empty board.
    const float JoinWindowSeconds = 45f;
    float firstJoinAt = -1;

    bool JoinWindowOver => MatchSeats.Active && firstJoinAt >= 0 && MatchSeats.Current.ConnectedCount >= 2 &&
                           Time.realtimeSinceStartup - firstJoinAt > JoinWindowSeconds;
    // QA 7 Dec (Ludo 4P): "Each player is allowed to disconnect only once. 2nd time disconnect = game lost with too
    // many disconnections message. Game will continue with the remaining 3 players." It was 5 reconnects. A time away
    // is a drop the transport saw, or a phone silent for SilentSeconds (ServerWatchSilence) - one count per time away.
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
    const float SilentSeconds = 5f, BackSteadySeconds = 1.5f;
    readonly Dictionary<int, Coroutine> seatDropTimers = new Dictionary<int, Coroutine>();
    readonly Dictionary<int, int> seatDrops = new Dictionary<int, int>();
    readonly HashSet<int> seatAway = new HashSet<int>();
    readonly Dictionary<int, float> seatHeardSince = new Dictionary<int, float>();
    readonly HashSet<int> seatFirstSeen = new HashSet<int>();
    bool boardStarted;

    [Server]
    void ServerInitSeats()
    {
        if (!MatchSeats.Active) return;
        var t = MatchSeats.Current;
        seatCount = t.Count;
        seatList.Clear();
        for (int s = 0; s < t.Count; s++)
            seatList.Add(new SeatInfo { seat = s, playerId = t.IdOf(s), name = t.NameOf(s) ?? "", state = SeatPlaying, connected = t.IsConnected(s) });
        var who = new List<string>();
        for (int s = 0; s < t.Count; s++) who.Add($"seat {s} {MatchFlow.Who(t.IdOf(s))}");
        MatchFlow.Log("Ludo", $"{t.Count}-player table: {string.Join(", ", who)}");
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

    // IMultiSeatTable: the shared networking reports seat events here while the Ludo scene runs (MultiSeatTable).
    public void ServerSeatConnected(int seat) => ServerSeatBack(seat);
    public void ServerSeatDisconnected(int seat) => ServerSeatDrop(seat);
    public void ServerSeatLeft(int seat, string why) => ServerSeatGone(seat, SeatLeft, why);
    bool IMultiSeatTable.IsMultiSeat => seatCount > 2;

    void OnDestroy() => MultiSeatTable.Unregister(this);

    [Server]
    void ServerSeatBack(int seat)
    {
        ServerSetSeat(seat, connected: true);
        bool first = seatFirstSeen.Add(seat);   // before or after the start: either way not a reconnect
        if (firstJoinAt < 0) firstJoinAt = Time.realtimeSinceStartup;
        if (!boardStarted) return;

        // A seat's first connection is not a reconnect. Every phone's first one after the board started was counted
        // as "reconnect 1, no drop seen" (QA 19 Oct), so the limit hit at the 4th real reconnect.
        if (first)
        {
            MatchFlow.Log("Ludo", $"{FlowName(seat)} connected");
            if (GameGUIController.insta != null && board != null) ServerPublishBoard();
            return;
        }
        // A real reconnect can come with no drop seen (the old connection had not timed out yet): that time away counts.
        if (!seatAway.Contains(seat) && !ServerSeatAway(seat, "reconnected, no drop seen")) return;
        ServerSeatReturned(seat, "reconnected");
    }

    [Server]
    void ServerSeatDrop(int seat)
    {
        ServerSetSeat(seat, connected: false);
        seatHeardSince.Remove(seat);
        if (seatAway.Contains(seat)) return;   // already away (went silent first): the same time away
        ServerSeatAway(seat, "dropped");
    }

    /// <summary>Seat <paramref name="seat"/> is away (dropped or silent): one time away more. The 2nd loses the match
    /// (SeatKicked); else the seat is kept for SeatDropGraceSeconds and its turns are played quickly meanwhile.
    /// False when the seat is out.</summary>
    [Server]
    bool ServerSeatAway(int seat, string why)
    {
        if (matchOver || board == null || seat < 0 || seat >= board.Seats || board.State[seat] != LudoServerBoard.SeatState.Playing) return false;
        if (!seatAway.Add(seat)) return true;
        int n = seatDrops.TryGetValue(seat, out int c) ? c + 1 : 1;
        seatDrops[seat] = n;
        ServerSetSeat(seat, connected: false);
        if (n >= SeatDisconnectLimit)
        {
            seatAway.Remove(seat);
            ServerSeatGone(seat, SeatKicked, $"{why} — disconnection {n}, limit {SeatDisconnectLimit}: too many disconnections");
            return false;
        }
        MatchFlow.Log("Ludo", $"{FlowName(seat)} {why} — disconnection {n} of {SeatDisconnectLimit - 1} allowed, seat kept for {SeatDropGraceSeconds:0} s");
        if (seatDropTimers.TryGetValue(seat, out Coroutine old) && old != null) StopCoroutine(old);
        seatDropTimers[seat] = StartCoroutine(SeatDropTimer(seat));
        // Its turn now: played after AwayTurnSeconds, the others do not wait out a full turn.
        if (board.Turn == seat && !passingTurn) turnDeadline = Mathf.Min(turnDeadline, Time.time + AwayTurnSeconds);
        return true;
    }

    [Server]
    void ServerSeatReturned(int seat, string why)
    {
        if (seatDropTimers.TryGetValue(seat, out Coroutine timer) && timer != null) StopCoroutine(timer);
        seatDropTimers.Remove(seat);
        if (!seatAway.Remove(seat)) return;
        if (MatchSeats.Current.IsConnected(seat)) ServerSetSeat(seat, connected: true);
        MatchFlow.Log("Ludo", $"{FlowName(seat)} is back ({why})");
        if (board != null && board.Turn == seat && !passingTurn) turnDeadline = Mathf.Max(turnDeadline, Time.time + TurnSeconds);
        if (GameGUIController.insta != null && board != null) ServerPublishBoard();   // the returning phone gets the server board
    }

    IEnumerator SeatDropTimer(int seat)
    {
        yield return new WaitForSecondsRealtime(SeatDropGraceSeconds);
        seatDropTimers.Remove(seat);
        if (seatAway.Remove(seat))
            ServerSeatGone(seat, SeatAbandoned, $"did not come back within {SeatDropGraceSeconds:0} s");
    }

    /// <summary>3-4 seats: a phone that stops talking (no network, app in the background) is away after SilentSeconds,
    /// long before the transport drops it (~20 s) - QA 7 Dec: "when one player disconnects the other 3 are stuck and no
    /// disconnection panel appears". It is back once heard steadily for BackSteadySeconds. Mirror's client pings every
    /// 0.1 s; a phone loading a scene is not ready and is skipped.</summary>
    [Server]
    void ServerWatchSilence()
    {
        if (!MatchSeats.Active || board == null || matchOver) return;
        foreach (var conn in NetworkServer.connections.Values)
        {
            if (conn == null || conn is LocalConnectionToClient || !conn.isReady || conn.identity == null) continue;
            int seat = MatchSeats.Current.SeatOfConnection(conn.connectionId);
            if (seat < 0 || seat >= board.Seats || board.State[seat] != LudoServerBoard.SeatState.Playing) continue;
            float quiet = Time.time - conn.lastMessageTime;
            if (quiet > SilentSeconds)
            {
                seatHeardSince.Remove(seat);
                if (!seatAway.Contains(seat)) ServerSeatAway(seat, $"silent {quiet:0} s");
            }
            else if (seatAway.Contains(seat))
            {
                if (quiet >= 1f) { seatHeardSince.Remove(seat); continue; }
                if (!seatHeardSince.TryGetValue(seat, out float since)) { seatHeardSince[seat] = Time.time; continue; }
                if (Time.time - since >= BackSteadySeconds) { seatHeardSince.Remove(seat); ServerSeatReturned(seat, "network back"); }
            }
        }
    }

    /// <summary>Seat <paramref name="seat"/> is out of the match: its tokens go home, its turns are skipped, the others
    /// play on. One seat left playing wins (rule A).</summary>
    [Server]
    void ServerSeatGone(int seat, int state, string why)
    {
        if (matchOver) return;
        if (board == null)
        {
            // Before the board starts nobody has moved: the backend refunds a leaver before the start (plan §5.3).
            MatchFlow.Log("Ludo", $"{MatchFlow.Who(MatchSeats.Current.IdOf(seat))} {why} before the start");
            ServerSetSeat(seat, state: state);
            RpcSeatState(seat, state);
            return;
        }
        if (seat < 0 || seat >= board.Seats || board.State[seat] != LudoServerBoard.SeatState.Playing) return;

        bool hadTurn = board.Turn == seat;
        board.Leave(seat);
        ServerSetSeat(seat, state: state);
        RpcSeatState(seat, state);
        MatchFlow.Log("Ludo", $"{FlowName(seat)} {why} — {(state == SeatLeft ? "left" : state == SeatKicked ? "removed" : "abandoned")}, tokens back to base ({board.PlayingCount} still playing)");
        ServerPublishBoard();

        if (board.PlayingCount == 1)
        {
            for (int s = 0; s < board.Seats; s++)
                if (board.State[s] == LudoServerBoard.SeatState.Playing) { ServerWin(s, "the last player still playing"); return; }
        }
        if (board.PlayingCount == 0) return;   // cannot happen: the match ends at one
        if (hadTurn) ServerPassTurn(0f);
    }

    [ClientRpc]
    void RpcSeatState(int seat, int state)
    {
        if (GameGUIController.insta != null) GameGUIController.insta.ApplySeatState(seat, state);
    }
}
