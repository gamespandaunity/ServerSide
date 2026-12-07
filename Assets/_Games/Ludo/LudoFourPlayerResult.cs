using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Result of an N-seat Ludo table (ludo-4-player plan §3.5): rows from the seat list and the board this phone shows,
/// drawn by the shared MultiSeatResult panel (place, colour, name, tokens home, left/disconnected, coins).
/// </summary>
public static class LudoFourPlayerResult
{
    public const string AllHome = "All 4 tokens home", LastAtTable = "Last player at the table";
    /// <summary>QA 7 Dec (Ludo 4P): the first token home wins and ends the match.</summary>
    public const string FirstHome = "First token home wins";
    /// <summary>QA 7 Dec: time over is ranked by tokens out, then kills, then board position, then fewest missed turns.</summary>
    public const string TimeOver = "TIME OVER - ranked by: 1. tokens out  2. kills  3. board position  4. fewest missed turns";

    // The server's time-over ranking (LudoNetworkManager.RpcTimeOverRanking), sent just before the result.
    static int[] timeOverOrder, timeOverOuts, timeOverKills, timeOverProgress, timeOverMissed;

    public static void SetTimeOver(int[] order, int[] outs, int[] kills, int[] progress, int[] missed)
    {
        timeOverOrder = order; timeOverOuts = outs; timeOverKills = kills; timeOverProgress = progress; timeOverMissed = missed;
    }

    static int At(int[] a, int i) => a != null && i >= 0 && i < a.Length ? a[i] : 0;

    public static void Show(string winnerId, string reason)
    {
        var gui = GameGUIController.insta;
        var ludo = LudoNetworkManager.instance;
        if (gui == null || ludo == null) return;

        // The reason and the seats' states can lag: RpcMatchWon arrives before the seat list says a player left
        // ("All 4 tokens home", the player who quit still "playing", 28 Oct). The winner's board decides.
        int winnerSeat = ludo.seatList.FindIndex(i => i.playerId == winnerId);
        bool winnerAllHome = false;
        if (winnerSeat >= 0 && gui.playerObjects != null && winnerSeat < gui.playerObjects.Count && gui.playerObjects[winnerSeat].pawns != null)
        {
            int n = 0;
            foreach (var pawn in gui.playerObjects[winnerSeat].pawns)
                if (pawn.GetComponent<LudoPawnController>().CurrentPosition >= LudoServerBoard.Home) n++;
            winnerAllHome = n >= gui.playerObjects[winnerSeat].pawns.Length;
        }
        if (reason == AllHome && !winnerAllHome) reason = LastAtTable;

        bool timeOver = reason == TimeOver && timeOverOrder != null;
        var rows = new List<(MultiSeatResult.Row row, int home, int progress, bool gone)>();
        for (int s = 0; s < ludo.seatList.Count; s++)
        {
            var info = ludo.seatList[s];
            int home = 0, progress = 0;
            if (gui.playerObjects != null && s < gui.playerObjects.Count && gui.playerObjects[s].pawns != null)
                foreach (var pawn in gui.playerObjects[s].pawns)
                {
                    int p = pawn.GetComponent<LudoPawnController>().CurrentPosition;
                    if (p >= LudoServerBoard.Home) home++;
                    if (p > 0) progress += p;
                }
            bool gone = LudoNetworkManager.IsOut(info.state);
            rows.Add((new MultiSeatResult.Row
            {
                seat = s,
                id = info.playerId,
                name = string.IsNullOrEmpty(info.name) ? "Player " + (s + 1) : info.name,
                detail = timeOver
                    ? $"{At(timeOverOuts, s)} out · {At(timeOverKills, s)} kills · {At(timeOverProgress, s)} squares · {At(timeOverMissed, s)} missed"
                    : $"{home}/4 home",
                state = info.playerId == winnerId ? "winner"
                      : info.state == LudoNetworkManager.SeatLeft ? "left"
                      : info.state == LudoNetworkManager.SeatAbandoned ? "disconnected"
                      : info.state == LudoNetworkManager.SeatKicked ? "lost (too many disconnections)"
                      : reason == LastAtTable ? "left" : "playing",
            }, home, progress, gone));
        }
        rows.Sort((a, b) =>
        {
            if (timeOver)
            {
                // The server's order (the criteria above), the winner first.
                int ia = System.Array.IndexOf(timeOverOrder, a.row.seat), ib = System.Array.IndexOf(timeOverOrder, b.row.seat);
                if (a.row.id == winnerId) ia = -1;
                if (b.row.id == winnerId) ib = -1;
                if (ia != ib) return (ia < 0 ? int.MinValue : ia).CompareTo(ib < 0 ? int.MinValue : ib);
            }
            if (a.row.id == winnerId) return -1;
            if (b.row.id == winnerId) return 1;
            if (a.gone != b.gone) return a.gone ? 1 : -1;
            int c = b.home.CompareTo(a.home);
            if (c == 0) c = b.progress.CompareTo(a.progress);
            return c != 0 ? c : a.row.seat.CompareTo(b.row.seat);
        });
        MultiSeatResult.Show(rows.ConvertAll(r => r.row), winnerId, reason);
        timeOverOrder = null;
    }
}
