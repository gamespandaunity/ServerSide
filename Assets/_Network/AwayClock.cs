using System.Collections.Generic;
using Mirror;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// One 30 s clock for a 2-player match while a player is away, from the moment the server notices (5 s of silence,
/// SilentConnectionWatch, or the transport drop if that comes first) until the player is back or the match is settled.
///
/// QA 28 Oct, Snooker / Ludo / 8 Ball / Snake:
///  - the waiting player saw two counts: the silent-player panel counted UP (1..15), then the transport's 20 s drop
///    started a second count DOWN from 30. Now the phones get the seconds left of this one clock (RpcAwayClock);
///  - a phone coming back takes a few seconds to reload the game scene before the server adds its player again, and
///    the 30 s could run out meanwhile ("reconnect hoty hoty win/lose"). A new connection during the clock shows
///    "Opponent is reconnecting" at once and the result waits up to <see cref="ReconnectHoldSeconds"/> more for it;
///  - the disconnection limit was never applied: it counted in MirrorNetwork.OnPlayerReconnected, which Mirror calls
///    only for a second AddPlayer on the SAME connection, and a phone that lost the network always comes back on a new
///    one. Every time away (a silence of 5 s or a drop) now counts here, once per time away.
/// The match is settled by NetworkGameManager's abandon watch at the end of this clock, not by the waiting phone.
/// Casino tables and 3-4 seat matches have their own away handling and are left alone.
/// </summary>
public static class AwayClock
{
    // QA 1 Dec: the waiting panel must count 30 s, not 45 (Snooker, 8 Ball, 12 Beads, Snake). A killed and reopened app
    // needs 27-32 s (reconnect test 30 Nov): its connection is up before its player is added, and the result waits
    // ReconnectHoldSeconds more for a connection that is still loading the game, so a slow phone keeps its match.
    public const float GraceSeconds = 30f;
    public const float ReconnectHoldSeconds = 20f;

    static string awayId;
    static float deadline;
    static bool reconnecting;
    static readonly Dictionary<string, int> timesAway = new Dictionary<string, int>();
    static readonly HashSet<string> absent = new HashSet<string>();   // away right now, this time already counted

    public static bool Running => awayId != null;
    public static string AwayPlayerId => awayId;
    public static bool IsReconnecting => Running && reconnecting;

    /// <summary>Seconds until the away player loses the match, or -1 when nobody is away.</summary>
    public static float SecondsLeft => Running ? Mathf.Max(0f, deadline - Time.realtimeSinceStartup) : -1f;

    /// <summary>The time away that loses the match: the 5th, Snooker included (QA 5 Nov: "Disconnection limit must be
    /// 5 time not 7"; Snooker used to allow 7). Snake &amp; Ladder: the 2nd (QA 7 Dec: "after first disconnection a player
    /// can join back within allowed time. for 2nd time disconnection he is considered lost").</summary>
    /// <remarks>The panel's disconnect limit for the game and the creator's country (env DisconnectLimit, Arjun 16 Dec) comes first:
    /// N times away are allowed and the next one loses. The numbers above are for a game without a value ("0" or none).</remarks>
    public static int Limit => PanelLimit > 0 && !TournamentSeats.Active ? PanelLimit + 1 : SceneManager.GetActiveScene().name == "SnakeMultiplayer" ? 2 : 5;

    /// <summary>The panel's disconnect limit (env DisconnectLimit), 0 without one.</summary>
    static int PanelLimit
    {
        get
        {
            try { return int.TryParse(System.Environment.GetEnvironmentVariable("DisconnectLimit")?.Trim(), out int n) ? n : 0; }
            catch (System.Exception) { return 0; }
        }
    }

    static bool Applies()
    {
        var ngm = NetworkGameManager.Instance;
        return NetworkServer.active && ngm != null && !TableEnv.IsTable && !MatchSeats.Active
               && MirrorNetwork.hasJoinedGame && !ngm.ServerMatchAlreadySettled
               && NetworkGameManager.IsTwoPlayerMatchScene(SceneManager.GetActiveScene().name);
    }

    /// <summary>A player went silent or dropped. Starts the clock, or does nothing while it already runs for them.</summary>
    public static void Away(string playerId, string why)
    {
        if (!Applies() || string.IsNullOrEmpty(playerId)) return;
        // Reconnect test 30 Nov (Ludo): a clock left running after its player came back (its deadline long gone) made the
        // next drop an instant loss - no waiting panel, opponent declared winner 20 s after the cut. A clock whose time
        // is up and whose match was not settled is stale: start a fresh one.
        if (Running && SecondsLeft <= 0f)
        {
            MatchFlow.Log($"{MatchFlow.Who(awayId)}'s away clock was left running after it ran out - starting a fresh one");
            absent.Remove(awayId);
            awayId = null;
            reconnecting = false;
        }
        // A tournament match counts as it always did (owner, 18 Dec: no change for tournaments).
        if (TournamentSeats.Active) { if (Running) { LogAwayToo(playerId, why); return; } }
        else if (!absent.Add(playerId)) return;   // silent first, then dropped: one time away
        // Counted before looking at the running clock: it may be the other player's (both away at once).
        int n = timesAway.TryGetValue(playerId, out int before) ? before + 1 : 1;
        timesAway[playerId] = n;
        var ngm = NetworkGameManager.Instance;
        if (n >= Limit)
        {
            string winner = ngm.OtherPlayerId(playerId);
            MatchFlow.Log($"{MatchFlow.Who(playerId)} away ({why}) for the {n}th time - limit {Limit}, {MatchFlow.Who(winner)} wins");
            if (!string.IsNullOrEmpty(winner))
                ngm.SetDisconnectWinner(winner, null, NetworkGameManager.DISCONNECT_WIN_RECONNECT_LIMIT);
            return;
        }
        if (Running)
        {
            LogAwayToo(playerId, why);
            return;
        }
        awayId = playerId;
        reconnecting = false;
        deadline = Time.realtimeSinceStartup + GraceSeconds;
        MatchFlow.Log($"{MatchFlow.Who(playerId)} away ({why}) - time away {n} of {Limit - 1} allowed, {GraceSeconds:0} s to come back");
        Broadcast();
    }

    static void LogAwayToo(string playerId, string why)
    {
        if (awayId != playerId) MatchFlow.Log($"{MatchFlow.Who(playerId)} is away too ({why}) while {MatchFlow.Who(awayId)}'s clock runs");
    }

    /// <summary>One player is here again, whoever else is still away: the next time they go counts as a new one.</summary>
    public static void Returned(string playerId)
    {
        if (!string.IsNullOrEmpty(playerId)) absent.Remove(playerId);
    }

    /// <summary><paramref name="playerId"/> already plays on another open connection than <paramref name="dropped"/>: the
    /// old connection of a phone that came back on a new one is closing, which is not another time away.</summary>
    public static bool PlaysOnAnother(string playerId, NetworkConnectionToClient dropped)
    {
        var ngm = NetworkGameManager.Instance;
        if (TournamentSeats.Active || ngm == null || string.IsNullOrEmpty(playerId)) return false;
        var live = PlayerId.Same(playerId, ngm.creatorData?.playerId) ? ngm.CreatorRef
                 : PlayerId.Same(playerId, ngm.joinerData?.playerId) ? ngm.JoinerRef : null;
        return live != null && live != dropped && NetworkServer.connections.TryGetValue(live.connectionId, out var open) && open == live;
    }

    /// <summary>A new connection arrived while a player is away: most likely them, loading the game scene again.</summary>
    public static void ConnectionArrived()
    {
        if (!Running || reconnecting) return;
        reconnecting = true;
        MatchFlow.Log($"{MatchFlow.Who(awayId)} is reconnecting ({SecondsLeft:0} s left)");
        Broadcast();
    }

    /// <summary>The connection that was coming back dropped again before its player was added.</summary>
    public static void ReconnectFailed()
    {
        if (!IsReconnecting) return;
        reconnecting = false;
        MatchFlow.Log($"{MatchFlow.Who(awayId)}'s reconnect dropped ({SecondsLeft:0} s left)");
        Broadcast();
    }

    /// <summary>Both players are here again (network back, or the player added again after a reconnect).</summary>
    public static void Back(string why)
    {
        absent.Clear();
        if (!Running) return;
        MatchFlow.Log($"{MatchFlow.Who(awayId)} is back ({why}) after {GraceSeconds - SecondsLeft:0} s");
        awayId = null;
        reconnecting = false;
        if (NetworkGameManager.Instance != null) NetworkGameManager.Instance.RpcAwayClock(-1f, false);
    }

    /// <summary>The match was settled or a new one starts: stop the clock (and, for a new match, forget the counts).</summary>
    public static void Stop(bool newMatch)
    {
        awayId = null;
        reconnecting = false;
        absent.Clear();
        if (newMatch) timesAway.Clear();
    }

    static void Broadcast()
    {
        if (NetworkGameManager.Instance != null) NetworkGameManager.Instance.RpcAwayClock(SecondsLeft, reconnecting);
    }
}
