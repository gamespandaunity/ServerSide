# Tournament matches against an AI player

The match server plays the AI seat (2-player Ludo, game 2, and Snake & Ladder, game 6). The contract is the backend's
"Tournament AI players: player app and game server" (10 Dec 2026), part B. Everything comes in the deployment's
environment, next to `GameId`, `TransactionId`, ...

| Variable | What this server does with it |
|---|---|
| `AiSeat` | `0` or `1`: plays that seat itself. 0 sits as the creator, 1 as the joiner. Empty: waits for two phones |
| `AiTicket` | Verified once at the start (`POST /match-server/join-ticket/verify`); the answer's `user_id` is the AI's id |
| `SeatsJson` | The AI's `public_id`, used until the ticket is verified, or when it cannot be |
| `AiName` | The AI's name, as the player sees it |
| `AiLevel` | Which Ludo token the AI moves (below). Not set or unknown: `NORMAL` |
| `TurnSeconds` | The turn length (below). Not set: Snake & Ladder 8 s, Ludo 10 s |
| `MatchMinutes` | The match clock. Not set: Ludo 15, Snake & Ladder 10. Also used without an AI seat |

Two real players (`AiSeat` empty): seat 0, the creator, is seat 0 of `SeatsJson`, else `PlayerA`; seat 1 likewise with `PlayerB`
(`TournamentSeats`). `Mode` = `TOURNAMENT` (or a `RoundName`) marks the match: a Snake & Ladder tie at time-out goes to seat 0.

Not used: `HumanPlayers`, `Seat0…` / `Seat1…` (the variables above say the same), `LudoTokens`
(always 4), `RoundName`, `RoundStartsAt…` and `NoShowSeconds…` (the backend decides a no-show).

**`TurnSeconds`** (admin panel, since 11 Dec): the turn length of a tournament match, 3 to 60 s. Snake & Ladder: the
player has that long to roll. Ludo: the phone's bar is that long and the server plays the turn 2 s later, as with the
usual 10 s bar. The phones read the same value from the tournament's page (`timing.turn_seconds`); not set: Snake &
Ladder 8 s, Ludo 10 s. Phones from before app OTA of 11 Dec keep the fixed bar.

## What the server does

- Starts the match as soon as the real player is in; it does not wait for a second connection.
- Reports the result as for any match: `PATCH /session/session-winner/{tx}/user/{winner}`. When the AI wins, `{winner}`
  is its public id (`ai` only when neither the ticket nor `SeatsJson` gave one).
- The real player leaving, or staying away past the waiting time, makes the AI the winner.
- A ticket that is refused or cannot be verified is logged (`[AiSeat]`), and the match is played all the same.
- A phone that says it is the AI, or a second user, is disconnected.

## Levels

The dice are the same server dice for the player and the AI at every level. The level only changes which token moves:

| Level | Ludo move |
|---|---|
| `HARD` | Home, capture, out of the yard, away from danger, then the token furthest along |
| `NORMAL` | The same, without seeing danger |
| `EASY` | Any token that can move |

Snake & Ladder has no choice to make, so every level plays the same.

## Turns sent to the backend (Ludo, Snake & Ladder)

`Assets/_Network/TournamentTurns.cs` (backend spec of 11 Dec, part B 9). In a tournament match the server sends every
turn to `POST /tournaments/matches/{tx}/turns` (header `x-match-key`): about every 5 turns or 2 s, at most 50 a call, and
everything left before the winner is reported.

- `seat` 0 = PlayerA (the creator), 1 = PlayerB. `turn_token` is that seat's, from its join-ticket verify answer
  (`turn_token`, `seat`, top level or under `data`); the AI seat's comes from verifying `AiTicket`.
- Snake: `ROLL` with `die`, `auto`; state `positions` [seat 0, seat 1] (squares 0-100) and `turn`.
- Ludo (2 players): `ROLL`, `MOVE` (`token`, `steps`, `from`, `to`, `captured`, `home`), `PASS` (`no_move`,
  `third_six`, `timeout`); state `tokens` [[4], [4]] (-1 = base) and `turn`.
- The last turn's state has `winner_seat`; when every turn is already out, a `PASS` with `result: true` carries it.
- 409 `MATCH_NOT_RUNNING` stops sending; three refusals (400/403/413) stop it too. The result is reported anyway.
- `TurnsDryRun=1` (a local test, whose phones send no tickets) or no MatchKey: turns are written to the log, not sent.

## The other six games (12 Dec)

Owner, 12 Dec: tournaments for every game. A tournament match of 8 Ball Pool, Snooker, Cricket and Carrom is an ordinary
2-player match: seats (`TournamentSeats`, SeatsJson / PlayerA, PlayerB), the join tickets and the result report work as
for Ludo. What each game reads now:

| Game | TurnSeconds | MatchMinutes | Tie | Settings | AI seat | Turns |
|---|---|---|---|---|---|---|
| 8 Ball Pool (1) | yes (shot clock; the phones time it) | no match clock | no draw path | – | **no** | **no** |
| Snooker (15) | yes (`SnokerNetwork.ShotSeconds`) | yes | seat 0 | – | **no** | **no** |
| Cricket (13) | no turn clock (auto-bowl 10 s) | no clock (overs) | seat 0 | `Overs` / `overs` | **no** | **no** |
| Carrom (4) | yes (`totalTime`, sent to the phones) | yes | seat 0 | `Boards` **not played** (one board) | **no** | **no** |
| Teen Patti (3) | no (the game's own turn) | yes (default 10 min) | seat 0 | `StartingChips`, `Boot`, `ChaalLimit` | walkover | **no** |
| Poker (8) | no (the game's own turn) | yes (default 10 min) | seat 0 | `StartingChips`, `SmallBlind`, `BigBlind` | walkover | **no** |

- **Tie:** in a tournament `ApiAndRoomManager.DrawChallenge` never reports a draw: seat 0 (the creator) wins the tie, as in
  Ludo and Snake & Ladder. The backend's `TieBreak` (Carrom `EXTRA_BOARD`, Cricket `SUPER_OVER`, Snooker
  `RESPOTTED_BLACK`) is not played yet.
- **Settings:** `TournamentSeats.Setting(variable, json key)` reads `Overs`, `Boards`, ... or the same key of
  `GameSettingsJson`.
- **AI seat:** only Ludo and Snake & Ladder (`AiSeat`). With `AiSeat` set for another game the server logs an error and
  waits for two phones, so that match ends as the backend's no-show. Each game needs its own server AI (8 Ball and
  Snooker have an offline AI, Cricket an offline auto-play, Carrom none).
- **Teen Patti, Poker (14 Dec, `Assets/_Network/TournamentChips.cs`):** a tournament match plays for match chips only.
  No casino round is opened and no wallet coin moves (`TournamentSeats.BlocksWalletRound` stays as the backstop). Both
  players start with `StartingChips` (`starting_chips`, default 1000). Teen Patti: boot `Boot` (`boot`, default 10),
  chaal limit `ChaalLimit` (`chaal_limit`, default boot x 256). Poker: blinds `SmallBlind` / `BigBlind` (`small_blind` /
  `big_blind`, default 10 / 20; the game posts big blind / 2 as the small blind). The phones read the same values from the
  tournament page's `game_settings`. After each hand the server counts the pot to its winner (Teen Patti: the stakes of
  `SeatStake`, Poker: `syncedPokerHandBet`) and sends both counts to the phones (`NetworkGameManager.RpcTournamentChips`).
  The match ends when a player has less than the boot / big blind (the other wins), at `MatchMinutes` (default 10; the
  hand on the table is played out, at most 90 s, then most chips wins, tie seat 0), or when a player leaves (Teen Patti:
  exit or 30 s away; Poker: 30 s away). The winner is reported as in every game (`WinnerLossChallenge`) and the phones
  get `RpcTournamentChipsOver`. `AiSeat` set: walkover for the player who comes.

## Local test

On the launcher machine put the variables in `~/.gamespanda/local-launcher/table-2.env` (Ludo) or `table-6.env`
(Snake & Ladder), create a 2-player challenge and delete the file afterwards. The API refuses the ticket of a server it
did not start, so locally the AI plays with its `SeatsJson` id.

Code: `Assets/_Network/AiSeat.cs`, `Assets/_Games/Ludo/LudoAi.cs`, `LudoNetworkManager.ServerAiTurns`,
`SnakeMirrorNetworkManager.ServerAiTurn`.
