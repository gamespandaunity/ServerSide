using System;
using System.Globalization;
using Mirror;
using UnityEngine;

/// <summary>
/// A tournament match against an AI seat: one phone connects and this server plays the other player. The bracket fills
/// its empty seats with made-up players ("The match server plays it", tournaments with AI seats and the bracket, 8 Dec);
/// nothing ever connects for them, so the match used to wait for a second connection until the backend gave it up
/// (staging test 10 Dec: TRN100150264, TRN100150274).
///
/// Deployment environment (docs/Tournament-AI-Seat.md):
///   AiPlayerId    the AI player's user id, exactly as the bracket and the ticket show it. Not set = a normal match.
///   AiPlayerName  its name, as in the bracket.
///   MatchMinutes  the tournament's match time limit. Not set = the game's own. Also used without an AI seat.
///
/// The AI is the joiner, or the creator when Creator is its id. It counts as a connected player everywhere the 2-player
/// code asks "are both here" (<see cref="Players"/>, <see cref="Connections"/>), so a phone that drops or leaves is
/// handled exactly as against a person. Its turns: LudoNetworkManager.ServerAiTurns, SnakeMirrorNetworkManager.Update.
/// It rolls the same server dice as the phone. Only 2-player Ludo and Snake &amp; Ladder can be played by the server.
/// </summary>
public static class AiSeat
{
    const int Ludo = 2, Snake = 6;

    static bool read, active;
    static string id, name;
    static int matchMinutes;

    static void Read()
    {
        if (read) return;
        read = true;
        id = PlayerId.Normalize(Env("AiPlayerId"));
        name = Env("AiPlayerName");
        int.TryParse(Env("MatchMinutes"), NumberStyles.Integer, CultureInfo.InvariantCulture, out matchMinutes);
        if (string.IsNullOrEmpty(id)) return;
        int.TryParse(Env("GameId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int game);
        active = (game == Ludo || game == Snake) && !MatchSeats.Active && !TableEnv.IsTable;
        if (active) Debug.Log($"[AiSeat] This server plays {Name} ({id}).");
        else Debug.LogError($"[AiSeat] AiPlayerId is set but this server cannot play game {game} (2-player Ludo and Snake & Ladder only) - waiting for two phones.");
    }

    static string Env(string key)
    {
        try { return Environment.GetEnvironmentVariable(key)?.Trim(); }
        catch (Exception) { return null; }
    }

    /// <summary>This server plays one of the two players.</summary>
    public static bool Active { get { Read(); return active; } }
    public static string Id { get { Read(); return id; } }
    public static string Name { get { Read(); return string.IsNullOrEmpty(name) ? "Player" : name; } }

    /// <summary>The player <paramref name="playerId"/> is the one this server plays.</summary>
    public static bool Is(string playerId) => Active && PlayerId.Same(playerId, id);

    /// <summary>The AI sits in the creator's place (Creator is its id), else in the joiner's.</summary>
    public static bool IsCreator => Active && NetworkGameManager.Instance != null && PlayerId.Same(NetworkGameManager.Instance.creatorUserId, id);

    /// <summary>Players in the match: the phones with a player, and the AI.</summary>
    public static int Players(int phones) => Active ? phones + 1 : phones;

    /// <summary>Open connections, the AI counted as one.</summary>
    public static int Connections => Players(NetworkServer.connections.Count);

    /// <summary>The match clock: the tournament's time limit when the deployment has one, else the game's own.</summary>
    public static int MatchSeconds(int gameSeconds)
    {
        Read();
        return matchMinutes > 0 ? matchMinutes * 60 : gameSeconds;
    }

    /// <summary>Why a phone may not play as <paramref name="playerId"/> in this match, or null. The AI's id is public in
    /// the bracket, and the one phone's place is not given to a second user.</summary>
    [Server]
    public static string Refuses(string playerId)
    {
        if (!Active) return null;
        if (string.IsNullOrEmpty(playerId)) return "no user id";
        if (Is(playerId)) return "claims the player this server plays";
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
        if ((creator ? ngm.creatorData : ngm.joinerData)?.playerId == id) return;
        var data = new NetworkPlayerData { playerId = id, playerName = Name, isCreator = creator };
        if (creator) ngm.creatorData = data;
        else ngm.joinerData = data;
        Debug.Log($"[AiSeat] {Name} ({id}) sits as the {(creator ? "creator" : "joiner")}.");
    }
}
