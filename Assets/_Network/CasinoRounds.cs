using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// The wallet round of one hand in 2-player Teen Patti and Poker, opened and settled by the match server.
///
/// SQA 26 Dec (staging): every hand ended with no round id, so nothing was settled - the wallets did not move, the result
/// said "Coins Won 0" and the history stayed empty. Both games asked with the app's old GET helper; Poker also built the
/// address from a challenge id that only a phone has. The tables for 5 / 6 players, which do settle, use
/// <see cref="MatchServerApi.Send"/> and POST (22 Oct contract), and so does this. The old GET stays as the second try,
/// for a backend that still has it, and every refusal is logged with the API's own words.
/// </summary>
public static class CasinoRounds
{
    public sealed class Round
    {
        public string Id;
        public bool Opening = true;
        public bool Settling, Settled;
        public bool Usable => Opening || !string.IsNullOrEmpty(Id);
    }

    /// <summary>The round of the hand being played. A hand keeps its own object, so a late answer never lands on the next.</summary>
    public static Round Current { get; private set; }

    /// <summary>Open the round of hand <paramref name="handNo"/>. done(round id) only when the backend gave one.</summary>
    public static void Open(string game, string transaction, int handNo, string creatorId, string joinerId, Action<string> done)
    {
        var round = new Round();
        Current = round;
        staticVariables.CurrentRoundID = null;   // never settle this hand on the last hand's round
        string tx = string.IsNullOrEmpty(MatchServerApi.TransactionId) ? transaction : MatchServerApi.TransactionId;
        if (string.IsNullOrEmpty(tx))
        {
            round.Opening = false;
            Report(game, $"hand {handNo}: round NOT opened - this server has no transaction id");
            return;
        }
        MatchServerApi.Run(OpenRoutine(game, round, tx, handNo, creatorId, joinerId, done));
    }

    static IEnumerator OpenRoutine(string game, Round round, string tx, int handNo, string creatorId, string joinerId, Action<string> done)
    {
        string path = ServerConnection.Start_Round_casino_Url + tx;
        var body = new Dictionary<string, object>
        {
            ["hand_no"] = handNo,
            ["players"] = new[] { PlayerId.Normalize(creatorId), PlayerId.Normalize(joinerId) },
        };
        bool post = true;
        for (int i = 1; i <= 4 && string.IsNullOrEmpty(round.Id); i++)
        {
            MatchServerApi.Reply r = default;
            yield return MatchServerApi.Send(post ? "POST" : "GET", path, post ? body : null, x => r = x);
            string id = r.Answered && r.code >= 200 && r.code < 300
                ? r.json?["_id"]?.ToString() ?? (r.json?["data"] as JObject)?["_id"]?.ToString()
                : null;
            if (!string.IsNullOrEmpty(id)) { round.Id = id; break; }

            Report(game, $"hand {handNo}: {(post ? "POST" : "GET")} create-new-round gave no round - {Words(r)}");
            if (r.Answered && r.code < 500)
            {
                if (!post) break;      // both ways refused
                post = false;
                continue;
            }
            yield return new WaitForSecondsRealtime(i);
        }
        round.Opening = false;
        if (string.IsNullOrEmpty(round.Id)) yield break;
        Report(game, $"hand {handNo}: round {round.Id} opened");
        if (Current != round) yield break;
        staticVariables.CurrentRoundID = round.Id;
        done?.Invoke(round.Id);
    }

    /// <summary>
    /// Settle a hand once. <paramref name="data"/> is the handle-rounds body without its round_id: a hand that ends while
    /// its round is still being opened waits for it. done(settled, the API's words).
    /// </summary>
    public static void Settle(string game, Round round, Dictionary<string, string> data, Action<bool, string> done = null)
    {
        if (round == null || round.Settling || round.Settled) return;
        round.Settling = true;
        MatchServerApi.Run(SettleRoutine(game, round, data, done));
    }

    /// <summary>A hand that moves no coins (equal hands): nothing is sent, and no later result of the hand can pay it.
    /// handle-rounds needs one winner, so it has no body for a shared pot.</summary>
    public static void CloseUnpaid(string game, Round round, string why)
    {
        if (round == null || round.Settling || round.Settled) return;
        round.Settled = true;
        Report(game, $"round {round.Id} closed without a payment: {why}");
    }

    static IEnumerator SettleRoutine(string game, Round round, Dictionary<string, string> data, Action<bool, string> done)
    {
        while (round.Opening) yield return null;
        if (string.IsNullOrEmpty(round.Id))
        {
            round.Settling = false;
            Report(game, "hand NOT settled - the backend gave it no round");
            done?.Invoke(false, "no round id");
            yield break;
        }
        data["round_id"] = round.Id;
        string said = null;
        for (int i = 1; i <= 4; i++)
        {
            MatchServerApi.Reply r = default;
            yield return MatchServerApi.Send("POST", ServerConnection.End_Round_casino_Url, data, x => r = x);
            said = Words(r);
            // A try whose answer got lost may have been saved: the backend then says so, and that is a success.
            bool ok = r.Answered && r.code >= 200 && r.code < 300 && (r.status || r.json?["status"] == null);
            if (ok || (i > 1 && r.Answered && (r.message ?? "").IndexOf("already", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                round.Settling = false;
                round.Settled = true;
                Report(game, $"round {round.Id} settled: winner {data["winner_id"]}, pot {data["winner_amount"]} ({data["first_player_amount"]} + {data["second_player_amount"]})");
                done?.Invoke(true, said);
                yield break;
            }
            Report(game, $"round {round.Id} NOT settled, try {i} - {said}");
            if (r.Answered && r.code < 500) break;   // refused: the same body would be refused again
            if (i < 4) yield return new WaitForSecondsRealtime(2f * i);
        }
        round.Settling = false;
        done?.Invoke(false, said);
    }

    static string Words(MatchServerApi.Reply r)
    {
        if (!r.Answered) return r.error;
        string body = r.body ?? "";
        return $"HTTP {r.code} {(body.Length > 300 ? body.Substring(0, 300) : body)}";
    }

    static void Report(string game, string line)
    {
        Debug.Log($"[CasinoRound] {game} {line}");
        if (MatchFlow.Enabled) MatchFlow.Log(game, line);
    }
}
