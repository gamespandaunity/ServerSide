using System;

/// <summary>
/// Who is the creator (seat 0) and who the joiner (seat 1) of a 2-player tournament match. The backend does not send
/// Creator for these: the seats are in SeatsJson, and in PlayerA / PlayerB (public ids, A = seat 0).
///
/// Staging, 11 Dec (TRN100172462, Snake &amp; Ladder, two phones): without Creator the roles were guessed from the phones'
/// own hint and who came first. Each phone sends its data again when the game scene loads, and the second time the creator
/// found "its" place taken and became the joiner: one player on both seats, the other on none. The first dice never moved
/// a token and the match ended as a draw.
/// </summary>
public static class TournamentSeats
{
    static bool read, active;
    static string creator = "", joiner = "";

    static void Read()
    {
        if (read) return;
        read = true;
        string seats = Env("SeatsJson"), a = Env("PlayerA"), b = Env("PlayerB");
        // Only what a tournament alone has: a tie in an ordinary challenge stays a draw, with the stakes returned.
        active = string.Equals(Env("Mode"), "TOURNAMENT", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(Env("RoundName"));
        creator = SeatId(seats, 0, a);
        joiner = SeatId(seats, 1, b);
    }

    static string Env(string key)
    {
        try { return Environment.GetEnvironmentVariable(key)?.Trim(); }
        catch (Exception) { return null; }
    }

    /// <summary>This server runs a tournament match: it needs a winner, never a draw.</summary>
    public static bool Active { get { Read(); return active; } }

    /// <summary>Seat 0's public id, "" when the deployment does not name a person there.</summary>
    public static string Creator { get { Read(); return creator; } }

    /// <summary>Seat 1's public id, "" when the deployment does not name a person there.</summary>
    public static string Joiner { get { Read(); return joiner; } }

    /// <summary>
    /// The turn length the admin set for this tournament (env TurnSeconds, timing.turn_seconds in the API; the phones read
    /// the same value from the tournament's page). <paramref name="fallback"/> outside a tournament or when it is not set.
    /// </summary>
    public static float TurnSeconds(float fallback) => Active ? ParseTurnSeconds(Env("TurnSeconds"), fallback) : fallback;

    public const float MinTurnSeconds = 3f, MaxTurnSeconds = 60f;

    /// <summary>Whole or decimal seconds, kept within 3 to 60; <paramref name="fallback"/> when empty or not a number.</summary>
    public static float ParseTurnSeconds(string value, float fallback)
    {
        if (!float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float s)
            || float.IsNaN(s) || s <= 0f) return fallback;
        return Math.Min(MaxTurnSeconds, Math.Max(MinTurnSeconds, s));
    }

    /// <summary>The public id of <paramref name="seat"/>: from SeatsJson, else <paramref name="player"/> (PlayerA / PlayerB).</summary>
    public static string SeatId(string seatsJson, int seat, string player)
    {
        string id = AiSeat.PublicId(seatsJson, seat);
        if (!PlayerId.IsPublicId(id)) id = PlayerId.Normalize(player);
        return PlayerId.IsPublicId(id) ? id : "";
    }

    /// <summary>
    /// Is <paramref name="id"/> the creator? In this order: the seats the deployment names, the role this player already has
    /// in the match (a phone sends its data more than once), then the phone's own hint if that place is still free.
    /// </summary>
    public static bool IsCreator(string id, string seat0, string seat1, string storedCreator, string storedJoiner, bool wantsCreator)
    {
        if (PlayerId.Same(id, seat0)) return true;
        if (PlayerId.Same(id, seat1)) return false;
        if (PlayerId.Same(id, storedCreator)) return true;
        if (PlayerId.Same(id, storedJoiner)) return false;
        bool creatorFree = string.IsNullOrEmpty(storedCreator), joinerFree = string.IsNullOrEmpty(storedJoiner);
        if (wantsCreator && creatorFree) return true;
        if (!wantsCreator && joinerFree) return false;
        return creatorFree;
    }
}
