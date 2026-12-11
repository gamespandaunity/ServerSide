using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// Every turn of a tournament match, sent to the backend (backend "Tournament changes of 11 Dec 2026: integration",
/// part B 9): POST /tournaments/matches/{tx}/turns with x-match-key, in batches of up to 50, about every 5 turns or
/// 2 s, and always before the result. Each turn carries the acting seat's turn_token from its join-ticket verify (the
/// phone's ticket, or AiTicket for the AI seat). seq runs 1, 2, 3 ... with no gap; the last turn's state has
/// winner_seat, the reported winner. Seat 0 = PlayerA (the creator), 1 = PlayerB.
///
/// Only in a tournament match (TournamentSeats.Active). Without a MatchKey, or with TurnsDryRun=1 (a local test: its phones
/// send no tickets, so there are no turn tokens), the turns are logged, not sent.
/// A match without turns is still accepted by the backend, so a failure here never holds up the result.
/// </summary>
public static class TournamentTurns
{
    const int BatchTurns = 5, MaxPerCall = 50, MaxFailures = 3;
    const float BatchSeconds = 2f, FinishWaitSeconds = 8f;

    static readonly string[] tokens = new string[2];
    static readonly string[] users = new string[2];
    static readonly List<JObject> queue = new List<JObject>();
    static int seq, failures, waitLoggedFor;
    static JObject lastState;
    static float firstQueuedAt = -1f;
    static bool running, sending, finished, stopped;

    public static bool Active => TournamentSeats.Active;

    // ── seats and their turn tokens ────────────────────────────────────────────────────────────

    /// <summary>A join ticket was verified: keep its seat's turn_token (the answer's seat, else the seat of its user).</summary>
    public static void RememberVerify(JObject answer, string userId)
    {
        if (!Active || answer == null) return;
        var d = answer["data"] as JObject;
        string token = Str(d, "turn_token") ?? Str(answer, "turn_token");
        string seatText = Str(d, "seat") ?? Str(answer, "seat");
        int seat = int.TryParse(seatText, out int s) ? s : SeatOfUser(userId);
        if (seat < 0 || seat > 1)
        {
            Debug.LogWarning($"[Turns] ticket of {userId ?? "?"}: no seat in the answer and not a seat of this match - no turn token kept");
            return;
        }
        if (!string.IsNullOrEmpty(userId)) users[seat] = userId;
        if (string.IsNullOrEmpty(token)) { Debug.LogWarning($"[Turns] ticket of seat {seat} ({userId}) came without a turn_token"); return; }
        tokens[seat] = token;
        Debug.Log($"[Turns] seat {seat} ({userId}) has its turn token");
    }

    /// <summary>The seat (0 / 1) of a player id: from the verified tickets, else SeatsJson / PlayerA, PlayerB; -1 if neither.</summary>
    public static int SeatOfUser(string id)
    {
        if (string.IsNullOrEmpty(id)) return -1;
        for (int i = 0; i < 2; i++) if (PlayerId.Same(id, users[i])) return i;
        if (PlayerId.Same(id, TournamentSeats.Creator)) return 0;
        if (PlayerId.Same(id, TournamentSeats.Joiner)) return 1;
        return -1;
    }

    // ── recording ──────────────────────────────────────────────────────────────────────────────

    /// <summary>A turn of <paramref name="seat"/> (played by <paramref name="userId"/>, so the winner's seat is known
    /// without tickets too): ROLL, MOVE, PASS ... with what was done and the whole game after it.</summary>
    public static void Add(int seat, string userId, string action, JObject data, JObject state)
    {
        if (!Active || finished || stopped || seat < 0 || seat > 1 || state == null) return;
        if (string.IsNullOrEmpty(users[seat]) && !string.IsNullOrEmpty(userId)) users[seat] = PlayerId.Normalize(userId);
        var t = new JObject
        {
            ["seq"] = ++seq, ["seat"] = seat, ["action"] = action,
            ["state"] = state, ["at_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        if (data != null) t["data"] = data;
        lastState = state;
        queue.Add(t);
        if (firstQueuedAt < 0f) firstQueuedAt = Time.realtimeSinceStartup;
        if (!running) { running = true; MatchServerApi.Run(Loop()); }
    }

    static IEnumerator Loop()
    {
        while (!finished && !stopped)
        {
            if (!sending && queue.Count > 0 && (queue.Count >= BatchTurns || Time.realtimeSinceStartup - firstQueuedAt >= BatchSeconds))
                yield return Send();
            yield return new WaitForSecondsRealtime(0.5f);
        }
        running = false;
    }

    /// <summary>
    /// Before the result: the last turn's state gets winner_seat (a PASS of the winner carries it when every turn is out
    /// already), then everything left is sent. Waits at most a few seconds; the result goes on regardless.
    /// </summary>
    public static IEnumerator Finish(string winnerUserId)
    {
        if (!Active || seq == 0 || finished) yield break;
        finished = true;
        float until = Time.realtimeSinceStartup + FinishWaitSeconds;
        while (sending && Time.realtimeSinceStartup < until) yield return null;

        int winner = SeatOfUser(winnerUserId);
        if (winner < 0) Debug.LogWarning($"[Turns] the winner {winnerUserId} is no seat of this match - no winner_seat");
        else if (queue.Count > 0) queue[queue.Count - 1]["state"]["winner_seat"] = winner;
        else if (!stopped && lastState != null)
        {
            var state = (JObject)lastState.DeepClone();
            state["winner_seat"] = winner;
            queue.Add(new JObject
            {
                ["seq"] = ++seq, ["seat"] = winner, ["action"] = "PASS", ["data"] = new JObject { ["result"] = true },
                ["state"] = state, ["at_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            });
        }
        while (queue.Count > 0 && !stopped && Time.realtimeSinceStartup < until)
        {
            int before = queue.Count;
            yield return Send();
            if (queue.Count == before) yield return new WaitForSecondsRealtime(0.5f);   // refused: once more, then give up
        }
        Debug.Log($"[Turns] before the result: {seq} turns, {queue.Count} not sent{(winner >= 0 ? $", winner seat {winner}" : "")}");
    }

    // ── sending ────────────────────────────────────────────────────────────────────────────────

    static IEnumerator Send()
    {
        if (sending || queue.Count == 0) yield break;
        sending = true;
        try
        {
            int n = Math.Min(MaxPerCall, queue.Count);
            var batch = new JArray();
            for (int i = 0; i < n; i++)
            {
                var t = queue[i];
                string token = tokens[(int)t["seat"]];
                if (string.IsNullOrEmpty(token)) break;   // that seat's ticket is not verified yet: the turns wait
                t["turn_token"] = token;
                batch.Add(t);
            }
            string range = batch.Count > 0 ? $"seq {batch[0]["seq"]}–{batch[batch.Count - 1]["seq"]}" : "";
            if (!MatchServerApi.IsMatchServer || DryRun)
            {
                // A local test: nothing the backend would take. The turns are shown and dropped.
                int shown = batch.Count > 0 ? batch.Count : n;
                for (int i = 0; i < shown; i++)
                    Debug.Log("[Turns] (dry run, not sent) " + queue[i].ToString(Newtonsoft.Json.Formatting.None));
                queue.RemoveRange(0, shown);
                firstQueuedAt = queue.Count > 0 ? Time.realtimeSinceStartup : -1f;
                yield break;
            }
            if (batch.Count == 0)
            {
                if (waitLoggedFor != (int)queue[0]["seq"])
                    Debug.LogWarning($"[Turns] seq {queue[0]["seq"]}: seat {queue[0]["seat"]} has no turn token yet - waiting");
                waitLoggedFor = (int)queue[0]["seq"];
                yield break;
            }

            MatchServerApi.Reply r = default;
            yield return MatchServerApi.Send("POST", $"/tournaments/matches/{MatchServerApi.TransactionId}/turns", new { turns = batch }, x => r = x);
            if (r.Ok)
            {
                queue.RemoveRange(0, batch.Count);
                failures = 0;
                firstQueuedAt = queue.Count > 0 ? Time.realtimeSinceStartup : -1f;
                var d = r.json?["data"];
                Debug.Log($"[Turns] sent {range}: saved {d?["saved"]}, ignored {d?["ignored"]}, last_seq {d?["last_seq"]}");
                yield break;
            }
            string code = r.json?["code"]?.ToString() ?? r.json?["error"]?.ToString() ?? "";
            Debug.LogWarning($"[Turns] {range} refused: HTTP {r.code} {code} {r.message ?? r.error ?? r.body}");
            if (r.code == 409 || code == "MATCH_NOT_RUNNING") { stopped = true; queue.Clear(); yield break; }
            // A transport error is tried again; a wrong batch (400 / 403 / 413) would only be refused again.
            if (r.Answered && ++failures >= MaxFailures)
            {
                Debug.LogError($"[Turns] turns stopped after {failures} refusals - the match will be reviewed by an admin");
                stopped = true;
                queue.Clear();
            }
        }
        finally { sending = false; }
    }

    static bool? dryRun;
    static bool DryRun
    {
        get
        {
            if (dryRun == null)
                try { dryRun = Environment.GetEnvironmentVariable("TurnsDryRun")?.Trim() == "1"; } catch (Exception) { dryRun = false; }
            return dryRun.Value;
        }
    }

    static string Str(JToken t, string key)
    {
        var v = t?[key];
        return v == null || v.Type == JTokenType.Null ? null : v.ToString();
    }
}
