/// <summary>
/// The AI seat's move in 2-player Ludo (AiSeat): the token to move for a roll. It plays the board an attentive player
/// would - home, capture, out of the yard, away from danger, then forward - and never looks at dice still to come.
/// Pure C#, like LudoServerBoard.
/// </summary>
public static class LudoAi
{
    const int LastTrack = 50;

    /// <summary>The token <paramref name="pl"/> moves by <paramref name="steps"/>, or -1 when none can.</summary>
    public static int Choose(LudoServerBoard board, int pl, int steps)
    {
        int best = -1, bestScore = int.MinValue;
        foreach (int pawn in board.LegalPawns(pl, steps))
        {
            int score = Score(board, pl, pawn, steps);
            if (score > bestScore) { best = pawn; bestScore = score; }
        }
        return best;
    }

    static int Score(LudoServerBoard board, int pl, int pawn, int steps)
    {
        int from = board.Pos[pl][pawn];
        int to = from < 0 ? 0 : from + steps;
        int score = to;   // all else equal: the token furthest along
        if (to == LudoServerBoard.Home) score += 500;
        // Without a capture no token may enter the home column: the first one counts for more.
        if (Captures(board, pl, to)) score += (board.CanEnterHome[pl] ? 400 : 600) + to;
        if (from < 0) score += 300;
        if (Threatened(board, pl, pawn, from)) score += 150;
        if (Threatened(board, pl, pawn, to)) score -= 200;
        return score;
    }

    /// <summary>Landing on <paramref name="to"/> sends an opponent's token back (a lone one, not on a safe square).</summary>
    static bool Captures(LudoServerBoard board, int pl, int to)
    {
        if (to > LastTrack || LudoServerBoard.IsSafe(to)) return false;
        for (int opp = 0; opp < board.Seats; opp++)
        {
            if (opp == pl || board.State[opp] != LudoServerBoard.SeatState.Playing) continue;
            int count = 0;
            for (int q = 0; q < 4; q++) if (board.SameSquare(pl, to, opp, board.Pos[opp][q])) count++;
            if (count == 1) return true;
        }
        return false;
    }

    /// <summary>A lone token on <paramref name="at"/> that an opponent could reach with one roll.</summary>
    static bool Threatened(LudoServerBoard board, int pl, int pawn, int at)
    {
        if (at < 0 || at > LastTrack || LudoServerBoard.IsSafe(at)) return false;
        for (int q = 0; q < 4; q++) if (q != pawn && board.Pos[pl][q] == at) return false;   // two together are safe
        for (int opp = 0; opp < board.Seats; opp++)
        {
            if (opp == pl || board.State[opp] != LudoServerBoard.SeatState.Playing) continue;
            for (int q = 0; q < 4; q++)
            {
                int o = board.Pos[opp][q];
                if (o < 0) continue;
                for (int d = 1; d <= 6; d++) if (board.SameSquare(pl, at, opp, o + d)) return true;
            }
        }
        return false;
    }
}
