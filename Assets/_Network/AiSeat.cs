using System;
using System.Collections;
using System.Globalization;
using Mirror;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// A tournament match against an AI player: one phone connects and this server plays the other seat. Nothing ever
/// connects for an AI seat, so the match used to wait for a second phone until the backend gave it up (staging test
/// 10 Dec: TRN100150264, TRN100150274).
///
/// The backend's contract (tournament AI players, 10 Dec; docs/Tournament-AI-Seat.md), in the deployment's environment:
///   AiSeat        "0" or "1": the seat this server plays (0 = the creator's place, 1 = the joiner's). Empty = two phones.
///   AiTicket      that seat's join ticket. Verified once at the start; the answer carries the AI's public id.
///   SeatsJson     both seats; the AI's public id again, used until (or unless) the ticket is verified.
///   AiName        its name, as the player sees it.
///   AiLevel       EASY, NORMAL or HARD: how well it picks its Ludo moves. Its dice are the same at every level.
///   MatchMinutes  the tournament's match time. Not set = the game's own. Also used without an AI seat.
///
/// The AI counts as a connected player everywhere the 2-player code asks "are both here" (<see cref="Players"/>,
/// <see cref="Connections"/>), so a phone that drops or leaves is handled exactly as against a person. Its turns:
/// LudoNetworkManager.ServerAiTurns, SnakeMirrorNetworkManager.ServerAiTurn. Only 2-player Ludo and Snake &amp; Ladder.
/// </summary>
public static class AiSeat
{
    public enum Skill { Easy, Normal, Hard }

    const int Ludo = 2, Snake = 6;
    const int TicketTries = 5;
    const float TicketRetrySeconds = 3f;

    static bool read, active, walkover, seated;
    static string id, name;
    static int seat, matchMinutes;
    static Skill level;

    static void Read()
    {
        if (read) return;
        read = true;
        int.TryParse(Env("MatchMinutes"), NumberStyles.Integer, CultureInfo.InvariantCulture, out matchMinutes);
        string aiSeat = Env("AiSeat");
        if (string.IsNullOrEmpty(aiSeat)) return;
        int.TryParse(Env("GameId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int game);
        active = (aiSeat == "0" || aiSeat == "1") && (game == Ludo || game == Snake) && !MatchSeats.Active && !TableEnv.IsTable;
        // Staging 13 Dec (8 Ball, Snooker, Cricket, Carrom tournaments): the backend fills an empty bracket place with an
        // AI player in every game, but this server can play it only in Ludo and Snake & Ladder. The phone waited for an
        // opponent that never came and the semi-final stayed "playing" for good. Elsewhere the AI does not play: the
        // player who turns up wins by walkover (WalkoverPending, MirrorPlayerPrefab).
        walkover = !active && (aiSeat == "0" || aiSeat == "1") && !MatchSeats.Active && !TableEnv.IsTable;
        if (!active && !walkover)
        {
            Debug.LogError($"[AiSeat] AiSeat={aiSeat}, but this server cannot play that seat of game {game} (seat 0 or 1 of 2-player Ludo and Snake & Ladder only) - waiting for two phones.");
            return;
        }
        seat = aiSeat == "0" ? 0 : 1;
        name = Env("AiName");
        level = ParseLevel(Env("AiLevel"));
        id = PublicId(Env("SeatsJson"), seat);
        if (walkover) Debug.LogWarning($"[AiSeat] Game {game} has no AI player: {Name} ({id}) in seat {seat} does not play, the phone's player wins by walkover.");
        else Debug.Log($"[AiSeat] This server plays seat {seat}: {Name} ({id}), level {level}.");
    }

    static string Env(string key)
    {
        try { return Environment.GetEnvironmentVariable(key)?.Trim(); }
        catch (Exception) { return null; }
    }

    public static Skill ParseLevel(string value) =>
        Enum.TryParse(value, true, out Skill l) && Enum.IsDefined(typeof(Skill), l) ? l : Skill.Normal;

    /// <summary>The public id of <paramref name="seat"/> in SeatsJson, or "ai" (which the API also takes as the winner).</summary>
    public static string PublicId(string seatsJson, int seat)
    {
        try
        {
            if (!string.IsNullOrEmpty(seatsJson))
                foreach (JToken s in JArray.Parse(seatsJson))
                    if ((int?)s["seat"] == seat && PlayerId.Of(s["public_id"]?.ToString()) is { Length: > 0 } found) return found;
        }
        catch (Exception e) { Debug.LogError($"[AiSeat] SeatsJson could not be read: {e.Message}"); }
        return PlayerId.Ai;
    }

    /// <summary>Verify the AI's join ticket, as a phone's is. A ticket that cannot be verified does not stop the match:
    /// the player has paid, and the id from SeatsJson plays on.</summary>
    [Server]
    public static void VerifyTicket()
    {
        if (!Active || !MatchServerApi.IsMatchServer) return;
        string ticket = Env("AiTicket");
        if (string.IsNullOrEmpty(ticket)) Debug.LogError("[AiSeat] AiSeat is set but AiTicket is not - playing without it.");
        else MatchServerApi.Run(Verify(ticket));
    }

    static IEnumerator Verify(string ticket)
    {
        for (int i = 1; i <= TicketTries; i++)
        {
            bool ok = false, answered = false;
            string user = null, message = null;
            yield return MatchServerApi.VerifyJoinTicket(ticket, (o, a, u, m) => { ok = o; answered = a; user = PlayerId.Normalize(u); message = m; });
            if (ok && user.Length > 0)
            {
                // The phone already has the first id on its screen: both are accepted as the winner, so it is kept.
                if (seated && !PlayerId.Same(user, id)) Debug.LogWarning($"[AiSeat] Ticket verified for {user} after the AI sat down as {id} - keeping {id}.");
                else { id = user; Debug.Log($"[AiSeat] Ticket verified: {Name} is {id}."); }
                yield break;
            }
            if (answered) { Debug.LogError($"[AiSeat] AiTicket refused ({message}) - playing on as {id}."); yield break; }
            Debug.LogWarning($"[AiSeat] AiTicket not verified, try {i} of {TicketTries}: {message}");
            yield return new WaitForSecondsRealtime(TicketRetrySeconds);
        }
    }

    /// <summary>This server plays one of the two players.</summary>
    public static bool Active { get { Read(); return active; } }
    public static string Id { get { Read(); return id; } }
    public static string Name { get { Read(); return string.IsNullOrEmpty(name) ? "Player" : name; } }
    public static Skill Level { get { Read(); return level; } }

    /// <summary>A tournament AI seat in a game this server cannot play (8 Ball, Snooker, Cricket, Carrom, ...): the phone's
    /// player wins by walkover once connected (MirrorPlayerPrefab.WalkoverAgainstAi).</summary>
    public static bool WalkoverPending { get { Read(); return walkover; } }

    /// <summary>The AI seat's public id in a walkover match (who loses), else null.</summary>
    public static string WalkoverLoserId { get { Read(); return walkover ? id : null; } }

    /// <summary>The player <paramref name="playerId"/> is the one this server plays.</summary>
    public static bool Is(string playerId) => Active && PlayerId.Same(playerId, id);

    /// <summary>The AI sits in the creator's place (seat 0), else in the joiner's.</summary>
    public static bool IsCreator => Active && seat == 0;

    /// <summary>Players in the match: the phones with a player, and the AI.</summary>
    public static int Players(int phones) => Active ? phones + 1 : phones;

    /// <summary>Open connections, the AI counted as one.</summary>
    public static int Connections => Players(NetworkServer.connections.Count);

    /// <summary>The match clock: the tournament's time limit when the deployment has one, else the game's own. From 21 Dec
    /// the backend sends MatchMinutes to every challenge too, as the server's life (MatchLifetime), not as a match clock:
    /// only a tournament match (Mode TOURNAMENT / RoundName) takes it here, so tournaments keep exactly the clock they had
    /// and a challenge keeps its game's own, capped by MatchLifetime (owner, 21 Dec 2:24 PM).</summary>
    public static int MatchSeconds(int gameSeconds)
    {
        Read();
        return matchMinutes > 0 && TournamentSeats.Active ? matchMinutes * 60 : gameSeconds;
    }

    /// <summary>Why a phone may not play as <paramref name="playerId"/> in this match, or null. The AI's id is public in
    /// the bracket, and the one phone's place is not given to a second user.</summary>
    [Server]
    public static string Refuses(string playerId)
    {
        if (!Active) return null;
        if (string.IsNullOrEmpty(playerId)) return "no user id";
        if (Is(playerId) || PlayerId.Same(playerId, PlayerId.Ai)) return "claims the player this server plays";
        var ngm = NetworkGameManager.Instance;
        string phone = IsCreator ? ngm.joinerData?.playerId : ngm.creatorData?.playerId;
        return string.IsNullOrEmpty(phone) || PlayerId.Same(phone, playerId) ? null : "another user already plays this match";
    }

    /// <summary>Put the AI in its place (once; a phone's reconnect finds it there).</summary>
    [Server]
    public static void Seat()
    {
        if (!Active) return;
        var ngm = NetworkGameManager.Instance;
        bool creator = IsCreator;
        seated = true;
        if ((creator ? ngm.creatorData : ngm.joinerData)?.playerId == id) return;
        var data = new NetworkPlayerData { playerId = id, playerName = Name, isCreator = creator };
        if (creator) ngm.creatorData = data;
        else ngm.joinerData = data;
        Debug.Log($"[AiSeat] {Name} ({id}) sits as the {(creator ? "creator" : "joiner")}.");
    }
}
