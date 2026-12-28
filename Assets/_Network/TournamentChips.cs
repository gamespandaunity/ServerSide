using System;
using System.Collections;
using System.Globalization;
using System.Numerics;
using Mirror;
using UnityEngine;

/// <summary>
/// The tournament mode of Teen Patti (game 3) and Poker (game 8), owner 14 Dec 2026. Their ordinary 2-player game settles
/// every hand in the players' wallets and has no match winner. A tournament match plays for match chips only (doc of
/// 11 Dec, part A 1, "Chips are not coins"): both players start with the same chips, no hand ever moves a wallet coin
/// (TournamentSeats.BlocksWalletRound), and the match has one winner, reported like every other tournament game
/// (ApiAndRoomManager.WinnerLossChallenge, PATCH /session/session-winner).
///
/// The game itself is unchanged: the phones still play each hand. This server keeps the match's own chip count (the
/// ledger) from what it already knows at the end of every hand - the winner, and what each seat put in (Teen Patti:
/// TeenPattiNNetworkManager.SeatStake, Poker: PlayerInfo.syncedPokerHandBet) - and sends it to both phones
/// (NetworkGameManager.RpcTournamentChips). A phone starts each hand from that number, the way an ordinary match starts
/// it from the wallet.
///
/// The match ends:
///   - when a player has fewer chips than the smallest stake of a hand (Teen Patti: the boot, Poker: the big blind):
///     the other player wins;
///   - at the match time (env MatchMinutes, else 10 min): the hand on the table is played out (at most 90 s), then the
///     player with more chips wins, a tie goes to seat 0 (the creator), as in the other games;
///   - when a player leaves (Teen Patti: exit or 30 s away, TeenPattiNNetworkManager.ServerPlayerQuit; Poker: 30 s away):
///     the other player wins.
/// An AI seat (env AiSeat) is a walkover like in the other games without a server AI (AiSeat.WalkoverPending).
///
/// Settings (TournamentSeats.Setting: env variable, else the key of GameSettingsJson): StartingChips / starting_chips,
/// Boot / boot, ChaalLimit / chaal_limit (Teen Patti), SmallBlind / small_blind, BigBlind / big_blind (Poker). Not sent:
/// the defaults below, which the app uses too (TournamentChips in the app).
/// </summary>
public static class TournamentChips
{
    public const int TeenPattiGame = 3, PokerGame = 8;
    public const int DefaultStartingChips = 1000, DefaultBoot = 10, DefaultSmallBlind = 10, DefaultBigBlind = 20;
    public const int DefaultMatchSeconds = 10 * 60;

    const float DropGraceSeconds = 30f;      // a dropped Poker player has this long to come back
    const float TimeUpHandGrace = 90f;       // at the match time, the hand on the table may run this long

    static bool read, active, timeUp, over, clockStarted;
    static int game, handNo, settledHandNo = -1, secondsLeft = -1;
    static readonly long[] chips = new long[2];
    static Runner runner;

    static void Read()
    {
        if (read) return;
        read = true;
        int.TryParse(Env("GameId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out game);
        active = (game == TeenPattiGame || game == PokerGame) && TournamentSeats.Active && !TableEnv.IsTable && !MatchSeats.Active;
        if (!active) return;
        chips[0] = chips[1] = StartingChips;
        Debug.Log($"[TournamentChips] {(IsPoker ? "Poker" : "Teen Patti")} tournament match: {StartingChips} chips each, " +
                  (IsPoker ? $"blinds {SmallBlind}/{BigBlind}" : $"boot {Boot}" + (ChaalLimit > 0 ? $", chaal limit {ChaalLimit}" : "")) +
                  $", {MatchSeconds / 60} min. No wallet coin moves.");
    }

    static string Env(string key)
    {
        try { return Environment.GetEnvironmentVariable(key)?.Trim(); }
        catch (Exception) { return null; }
    }

    /// <summary>This server runs a Teen Patti or Poker tournament match: match chips, one winner.</summary>
    public static bool Active { get { Read(); return active; } }
    public static bool IsPoker { get { Read(); return active && game == PokerGame; } }

    public static long StartingChips => TournamentSeats.Setting("StartingChips", "starting_chips", DefaultStartingChips);
    public static long Boot => TournamentSeats.Setting("Boot", "boot", DefaultBoot);
    /// <summary>0 = the game's own limit (boot x 256).</summary>
    public static long ChaalLimit => TournamentSeats.Setting("ChaalLimit", "chaal_limit", 0);
    public static long SmallBlind => TournamentSeats.Setting("SmallBlind", "small_blind", DefaultSmallBlind);
    public static long BigBlind => TournamentSeats.Setting("BigBlind", "big_blind", DefaultBigBlind);

    /// <summary>The smallest stake of a hand: with less a player cannot play on and loses the match.</summary>
    public static long MinStake => IsPoker ? BigBlind : Boot;

    public static int MatchSeconds => AiSeat.MatchSeconds(DefaultMatchSeconds);

    public static bool Over => over;

    /// <summary>Seat 0 (the creator) or 1 (the joiner): its chips now.</summary>
    public static long Chips(int seat) { Read(); return chips[seat == 0 ? 0 : 1]; }

    static string SeatId(int seat)
    {
        var ngm = NetworkGameManager.Instance;
        if (ngm == null) return "";
        var data = seat == 0 ? ngm.creatorData : ngm.joinerData;
        return data != null && !string.IsNullOrEmpty(data.playerId) ? data.playerId : seat == 0 ? TournamentSeats.Creator : TournamentSeats.Joiner;
    }

    static string Who(int seat) => MatchFlow.Who(SeatId(seat));
    static string Game => IsPoker ? "Poker" : "Teen Patti";

    /// <summary>A hand was dealt (Teen Patti: TeenPattiNNetworkManager.ServerBeginHand; Poker: GameStartManager.GameStarted
    /// on the server). The first one starts the match clock.</summary>
    [Server]
    public static void HandBegan()
    {
        if (!Active || over) return;
        handNo++;
        if (!clockStarted)
        {
            clockStarted = true;
            Host().StartCoroutine(Clock());
        }
        Push();
    }

    /// <summary>
    /// A hand is over: <paramref name="winnerSeat"/> (0 = creator, 1 = joiner) takes what both put in. Once per hand (a
    /// split pot or a second result of the same hand changes nothing). Ends the match when the loser cannot pay the next
    /// hand's stake, or the match time is over.
    /// </summary>
    [Server]
    public static void HandSettled(int winnerSeat, BigInteger stake0, BigInteger stake1, string why)
    {
        if (!Active || over) return;
        if (settledHandNo == handNo && handNo > 0)
        {
            Debug.Log($"[TournamentChips] hand {handNo} is already counted - '{why}' changes nothing.");
            return;
        }
        settledHandNo = handNo;
        winnerSeat = winnerSeat == 0 ? 0 : 1;
        int loser = 1 - winnerSeat;
        long s0 = Clamp(stake0, chips[0]), s1 = Clamp(stake1, chips[1]);
        chips[0] -= s0;
        chips[1] -= s1;
        chips[winnerSeat] += s0 + s1;
        Debug.Log($"[TournamentChips] hand {handNo}: {Who(winnerSeat)} wins {s0 + s1} ({why}) -> chips {chips[0]} / {chips[1]}");
        if (MatchFlow.Enabled) MatchFlow.Log(Game, $"tournament chips after hand {handNo}: {Who(0)} {chips[0]}, {Who(1)} {chips[1]}");
        Push();

        if (chips[loser] < MinStake)
            End(winnerSeat, chips[loser] <= 0 ? "out of chips" : $"only {chips[loser]} chips left (less than {MinStake})");
        else if (timeUp)
            End(Leader(), "match time over");
    }

    /// <summary>A hand with a shared pot: both keep their chips. Counted once, like <see cref="HandSettled"/>.</summary>
    [Server]
    public static void HandShared(string why)
    {
        if (!Active || over || (settledHandNo == handNo && handNo > 0)) return;
        settledHandNo = handNo;
        Debug.Log($"[TournamentChips] hand {handNo}: pot shared ({why}) -> chips {chips[0]} / {chips[1]}");
        Push();
        if (timeUp) End(Leader(), "match time over");
    }

    static long Clamp(BigInteger stake, long have)
    {
        if (stake <= 0) return 0;
        return stake >= have ? have : (long)stake;
    }

    /// <summary>The player of <paramref name="seat"/> left the match (exit, or away too long): the other one wins -
    /// unless no hand was dealt and the other seat is not here. Its id comes from the deployment (SeatId), so it
    /// would win a match it never joined (Poker final eb950bec, 14 Dec: the player who came waited, gave up when the
    /// join time ended, and the absent one was made champion). The backend's no-show rule decides that match.</summary>
    [Server]
    public static void SeatLeft(int seat, string why)
    {
        if (!Active || over) return;
        int other = seat == 0 ? 1 : 0;
        if (handNo == 0 && !SeatConnected(other))
        {
            Debug.Log($"[TournamentChips] {Who(seat)} {why} before the first hand, and {Who(other)} never sat down - " +
                      "nothing reported; the no-show rule decides this match.");
            if (MatchFlow.Enabled) MatchFlow.Log(Game, $"{Who(seat)} {why} before the first hand; {Who(other)} not here - no result from the server");
            return;
        }
        End(other, why);
    }

    /// <summary>A player is connected on <paramref name="seat"/> right now.</summary>
    static bool SeatConnected(int seat)
    {
        var ngm = NetworkGameManager.Instance;
        if (ngm == null) return false;
        var conn = seat == 0 ? ngm.CreatorRef : ngm.JoinerRef;
        return conn != null && NetworkServer.connections.ContainsKey(conn.connectionId);
    }

    /// <summary>Poker: a connection dropped. Its seat has <see cref="DropGraceSeconds"/> to come back, else it leaves
    /// (Teen Patti has its own drop grace, TeenPattiNNetworkManager.ServerSeatDisconnected).</summary>
    [Server]
    public static void ServerSeatDisconnected(NetworkConnectionToClient conn)
    {
        if (!Active || over || conn == null) return;
        var ngm = NetworkGameManager.Instance;
        if (ngm == null) return;
        int seat = ngm.CreatorRef == conn ? 0 : ngm.JoinerRef == conn ? 1 : -1;
        if (seat < 0) return;
        Debug.Log($"[TournamentChips] {Who(seat)} dropped; leaves the match in {DropGraceSeconds:0} s unless back.");
        Host().StartCoroutine(LeaveIfNotBack(seat, conn));
    }

    static IEnumerator LeaveIfNotBack(int seat, NetworkConnectionToClient dropped)
    {
        yield return new WaitForSecondsRealtime(DropGraceSeconds);
        var ngm = NetworkGameManager.Instance;
        if (over || ngm == null) yield break;
        var current = seat == 0 ? ngm.CreatorRef : ngm.JoinerRef;
        bool back = current != null && current != dropped && NetworkServer.connections.ContainsKey(current.connectionId);
        if (back) { Debug.Log($"[TournamentChips] {Who(seat)} came back."); yield break; }
        SeatLeft(seat, "left the match (away too long)");
    }

    /// <summary>Most chips; a tie goes to seat 0 (the creator), as in the other tournament games.</summary>
    static int Leader() => chips[0] >= chips[1] ? 0 : 1;

    static IEnumerator Clock()
    {
        secondsLeft = MatchSeconds;
        Debug.Log($"[TournamentChips] match clock: {secondsLeft / 60} min {secondsLeft % 60} s");
        if (MatchFlow.Enabled) MatchFlow.Log(Game, $"tournament match clock started: {secondsLeft / 60} min");
        while (secondsLeft > 0 && !over)
        {
            // Held while a player is missing or the match is paused (the phones show the waiting panel).
            while (!over && NetworkGameManager.Instance != null && (NetworkGameManager.Instance.currentPlayerCount < 2 || NetworkGameManager.Instance.IsPaused))
                yield return new WaitForSecondsRealtime(0.5f);
            yield return new WaitForSecondsRealtime(1f);
            secondsLeft--;
            if (secondsLeft % 30 == 0) Push();
        }
        if (over) yield break;
        timeUp = true;
        Debug.Log("[TournamentChips] match time over - the hand on the table is played out.");
        if (MatchFlow.Enabled) MatchFlow.Log(Game, "match time over — the hand on the table is played out");
        Push();
        if (settledHandNo == handNo) { End(Leader(), "match time over"); yield break; }
        float waited = 0f;
        while (!over && waited < TimeUpHandGrace) { yield return new WaitForSecondsRealtime(0.5f); waited += 0.5f; }
        // The hand did not finish: its chips go back, the count from before it decides.
        if (!over) End(Leader(), "match time over");
    }

    /// <summary>One result per match: report the winner and tell both phones (the backend stops the server once it has the result).</summary>
    [Server]
    static void End(int winnerSeat, string reason)
    {
        if (over) return;
        over = true;
        var ngm = NetworkGameManager.Instance;
        string decided = ngm != null ? ngm.ServerDisconnectWinnerId : null;
        if (!string.IsNullOrEmpty(decided))
        {
            Debug.Log($"[TournamentChips] the match was already decided for {decided}; '{reason}' changes nothing.");
            return;
        }
        string winnerId = SeatId(winnerSeat);
        if (string.IsNullOrEmpty(winnerId))
        {
            Debug.LogError($"[TournamentChips] seat {winnerSeat} wins ({reason}) but has no player id - nothing reported.");
            return;
        }
        string scores = $"chips {Who(0)} {chips[0]} – {chips[1]} {Who(1)}";
        Debug.Log($"[TournamentChips] match over: {Who(winnerSeat)} wins ({reason}); {scores}");
        if (MatchFlow.Enabled)
        {
            MatchFlow.Log(Game, $"tournament match over — {Who(winnerSeat)} wins ({reason}); {scores}");
            MatchFlow.SendResult(winnerId, reason, scores);
        }
        ApiAndRoomManager._instance.WinnerLossChallenge(winnerId);
        if (ngm != null)
        {
            ngm.ServerMarkMatchSettled("tournament chips: " + reason);
            ngm.RpcTournamentChipsOver(winnerId, reason, SeatId(0), chips[0], SeatId(1), chips[1]);
        }
    }

    /// <summary>Both seats' chips and the match time left (-1 before the clock starts) to both phones.</summary>
    static void Push()
    {
        var ngm = NetworkGameManager.Instance;
        if (ngm == null || !NetworkServer.active) return;
        ngm.RpcTournamentChips(SeatId(0), chips[0], SeatId(1), chips[1], secondsLeft);
    }

    static MonoBehaviour Host()
    {
        if (runner == null)
        {
            var go = new GameObject("TournamentChips");
            UnityEngine.Object.DontDestroyOnLoad(go);
            runner = go.AddComponent<Runner>();
        }
        return runner;
    }

    sealed class Runner : MonoBehaviour { }
}
