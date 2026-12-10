# Tournament matches against an AI seat

The match server plays the AI seat (2-player Ludo, game 2, and Snake & Ladder, game 6). The backend tells it which
player that is through the deployment's environment, next to `GameId`, `TransactionId`, `Creator`, ...

| Variable | Value | When |
|---|---|---|
| `AiPlayerId` | The AI player's user id, exactly as in the bracket and the ticket (e.g. `K7M2QX9BTA`) | Only for a match with an AI seat |
| `AiPlayerName` | Its name, as in the bracket | With `AiPlayerId` |
| `MatchMinutes` | The tournament's match time limit, whole minutes | Every tournament match; without it Ludo runs 15 and Snake & Ladder 10 |

Example: `GameId=2 TransactionId=... Creator=RXPE8QVSYS AiPlayerId=K7M2QX9BTA AiPlayerName="Ayesha Malik" MatchMinutes=10`

## What the server does

- Starts the match as soon as the real player is in; it no longer waits for a second connection.
- The AI sits as the joiner, or as the creator when `Creator` is its id.
- Reports the result as for any match: `PATCH /session/session-winner/{tx}/user/{winner}`. When the AI wins, `{winner}`
  is `AiPlayerId`, so the API must accept that id for the match.
- The real player leaving, or staying away past the waiting time, makes the AI the winner.
- If the real player never joins, nothing is played or reported: the backend's no-show rule decides.
- A phone that says it is `AiPlayerId`, or a second user, is disconnected.

Without `AiPlayerId` nothing changes: the server waits for two players. A match of two AI seats needs no server; the
backend decides it.

The AI rolls the same server dice as the player. The app is never told which player is the AI.

## Local test

On the launcher machine put the variables in `~/.gamespanda/local-launcher/table-2.env` (Ludo) or `table-6.env`
(Snake & Ladder), create a 2-player challenge and delete the file afterwards.

Code: `Assets/_Network/AiSeat.cs`, `Assets/_Games/Ludo/LudoAi.cs`, `LudoNetworkManager.ServerAiTurns`,
`SnakeMirrorNetworkManager.ServerAiTurn`.
