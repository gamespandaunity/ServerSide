using Mirror;
using Twelve;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityExtensions;

public class MirrorPlayerPrefab : NetworkBehaviour
{
    [SyncVar] public string playerId;
    [SyncVar] public NetworkPlayerData playerData = new();

    public static MirrorPlayerPrefab Instance;

    [Command(requiresAuthority = false)]
    public void CmdSetPlayerData(NetworkPlayerData playerData, NetworkConnectionToClient sender = null)
    {
        Debug.Log("Setting Player Data :" + playerData.playerId);

        // Case B lazy load: JSON was written after OnStartServer() ran (LocalTestManager flow)
        if (string.IsNullOrEmpty(NetworkGameManager.Instance.creatorUserId))
            NetworkGameManager.Instance.LoadLocalConfig();

        // More than 2 players: the seat comes from the deployment's Seats list (F2: a third player no longer
        // overwrites the joiner). Seats 0 and 1 still fill creator / joiner so the shared 2-player code keeps working.
        if (MatchSeats.Active)
        {
            int seat = MatchSeats.Current.Bind(sender.connectionId, playerData.playerId, playerData.playerName);
            JoinTicketGate.OnClaim(sender, playerData.playerId);
            if (seat < 0)
            {
                Debug.LogError($"[Seats] conn={sender.connectionId} says it is {playerData.playerId}, who has no seat in this match - disconnecting.");
                MatchFlow.Flag(MatchFlow.CurrentGame, playerData.playerId, "unknown_user", "not in the match's Seats");
                sender.Disconnect();
                return;
            }
            Debug.Log($"[Seats] conn={sender.connectionId} {playerData.playerName} ({playerData.playerId}) -> seat {seat} ({MatchSeats.Current.ConnectedCount}/{MatchSeats.Current.Count} connected)");
            playerData.isCreator = seat == 0;
            if (seat <= 1) AssignPlayerRole(sender, playerData, seat == 0);
            TargetConfirmRole(sender, seat == 0);
            MultiSeatTable.ServerSeatConnected(seat);
            return;
        }

        // This server plays the other player: nobody may connect as them, and only one user plays against them.
        string refused = AiSeat.Refuses(playerData.playerId);
        if (refused != null)
        {
            Debug.LogError($"[AiSeat] conn={sender.connectionId} says it is {playerData.playerId} - {refused}, disconnecting.");
            MatchFlow.Flag(MatchFlow.CurrentGame, playerData.playerId, "unknown_user", refused);
            sender.Disconnect();
            return;
        }
        AiSeat.Seat();

        string envCreatorId = NetworkGameManager.Instance.creatorUserId;
        bool isCreator;

        if (AiSeat.Active)
        {
            isCreator = !AiSeat.IsCreator;
        }
        else if (!string.IsNullOrEmpty(envCreatorId))
        {
            // Edgegap production or manual local JSON: authoritative creator ID
            isCreator = playerData.playerId == envCreatorId;
        }
        else
        {
            // A tournament match names its seats (SeatsJson / PlayerA, PlayerB); with no config at all, the role this
            // player already has, then the isMasterClient hint + arrival order.
            NetworkGameManager ngm = NetworkGameManager.Instance;
            isCreator = TournamentSeats.IsCreator(playerData.playerId, TournamentSeats.Creator, TournamentSeats.Joiner,
                                                  ngm.creatorData?.playerId, ngm.joinerData?.playerId, playerData.isCreator);
        }

        // The join ticket (CmdJoinTicket) must belong to this player.
        JoinTicketGate.OnClaim(sender, playerData.playerId);

        playerData.isCreator = isCreator;
        AssignPlayerRole(sender, playerData, isCreator);
        TargetConfirmRole(sender, isCreator);

        // A tournament AI seat in a game this server cannot play: the player who came wins by walkover (AiSeat).
        if (AiSeat.WalkoverPending) NetworkGameManager.Instance.ServerWalkoverAgainstAi(playerData.playerId, sender);
    }

    /// <summary>
    /// The app sends the one-use join ticket the backend gave it for this match (JoinTicketGate checks it).
    /// Same signature in the app's copy of this class, so Mirror matches the two.
    /// </summary>
    [Command(requiresAuthority = false)]
    public void CmdJoinTicket(string ticket, NetworkConnectionToClient sender = null)
    {
        JoinTicketGate.OnTicket(sender, ticket);
    }

    const int PokerGameId = 8;

    /// <summary>
    /// The stake of a 2-player Poker challenge, from its creator's phone: the backend keeps no stake on a casino challenge, so
    /// this server started with 0 and every match played 500/1000 (staging, 29 Dec 2026). Only the creator, only before the
    /// first hand, only when the deployment named none, and never above the usual big blind - the joiner's invite shows no
    /// amount, so a phone must not be able to raise the blinds on them.
    /// Same signature in the app's copy of this class, so Mirror matches the two.
    /// </summary>
    [Command(requiresAuthority = false)]
    public void CmdChallengeStake(int stake, NetworkConnectionToClient sender = null)
    {
        NetworkGameManager ngm = NetworkGameManager.Instance;
        if (ngm == null || sender == null || ngm.CreatorRef != sender) return;
        if (ngm.currentGameId != PokerGameId || ngm.Prize != 0 || TournamentChips.Active || TableEnv.IsTable) return;
        if (POKER.PokerFlow.Hand > 0) return;
        if (stake < 2 || stake > POKER.LocalSettings.UsualBigBlind)
        {
            Debug.Log($"[Poker] stake {stake} from the creator is out of range - the usual blinds stay.");
            return;
        }
        ngm.Prize = stake;
        Debug.Log($"[Poker] stake {stake} from the creator's phone (the deployment named none).");
    }

    [Server]
    private void AssignPlayerRole(NetworkConnectionToClient sender, NetworkPlayerData data, bool isCreator)
    {
        string role = isCreator ? "Creator" : "Joiner";

        // Always update the connection ref (reconnect restores the live conn)
        if (isCreator) NetworkGameManager.Instance.CreatorRef = sender;
        else           NetworkGameManager.Instance.JoinerRef  = sender;
        AwayClock.Returned(data.playerId);

        // Reconnect: same player already stored — preserve accumulated game state
        NetworkPlayerData existing = isCreator
            ? NetworkGameManager.Instance.creatorData
            : NetworkGameManager.Instance.joinerData;

        if (existing != null && existing.playerId == data.playerId)
        {
            Debug.Log($"[SERVER] {role} reconnected | conn={sender?.connectionId} | player={data.playerName} — state preserved");
            return;
        }

        // Fresh connection: store initial data
        NetworkPlayerData stored = new()
        {
            playerId    = data.playerId,
            playerName  = data.playerName,
            isCreator   = isCreator,
            goldCoins   = data.goldCoins,
            silverCoins = data.silverCoins
        };

        if (isCreator) NetworkGameManager.Instance.creatorData = stored;
        else           NetworkGameManager.Instance.joinerData  = stored;

        Debug.Log($"[SERVER] {role} assigned | conn={sender?.connectionId} | player={data.playerName}");
    }

    [TargetRpc]
    private void TargetConfirmRole(NetworkConnection conn, bool isCreator)
    {
        MirrorNetwork.Instance.isMasterClient = isCreator;
        Debug.Log($"[CLIENT] Role confirmed by server: {(isCreator ? "Creator" : "Joiner")}");
        if (!isCreator)
            ApiAndRoomManager._instance.winLoseChallengeId = NetworkGameManager.Instance.transactionId;
    }

    // ─── Client: Startup ───────────────────────────────────────────────────────

    public override void OnStartClient()
    {
        base.OnStartClient();

        PopupMessageManager.instance.SetPanelStaus(false, "Reconnect");
        PopupMessageManager.instance.ReconnectionPanelStatus(false);
        SnokerNetwork.IsMultiplayer = true;
        GameConstants.isWithAI     = false;

        string balance = staticVariables.isgoldcoins
            ? ApiAndRoomManager.LastFetchedCoins.data.gold_balance.ToString()
            : ApiAndRoomManager.LastFetchedCoins.data.silver_balance.ToString();
        PlayerPrefs.SetString(LocalSettings.TotalChips, balance);
        PlayerPrefs.Save();

        LocalSettings.SetPlayername(staticVariables.userNickName);
        MirrorNetwork.hasJoinedGame = true;

        if (!isLocalPlayer) return;

        Instance = this;

        var user = staticVariables.UserProfiledata.user;
        string userId = user._id.ToString();

        playerId = userId;
        MirrorNetwork.Instance.currentDisconnectReason = DisconnectReason.Connected;
        NetworkGameManager.Instance.CmdSendDisconnectType((int)DisconnectReason.Connected);

        playerData = new NetworkPlayerData
        {
            playerId    = userId,
            playerName  = $"{user.first_name} {user.last_name}",
            goldCoins   = user.gold_balance,
            silverCoins = user.silver_balance,
            isCreator   = MirrorNetwork.Instance.isMasterClient
        };

      //  if (SceneManager.GetActiveScene().name != "Home") return;
      Debug.Log("Setting Player Data :"+ playerData.playerId);
        CmdSetPlayerData(playerData);
        NetworkGameManager.Instance.CmdSetCurrentServerRequestId1();
    }


    private void OnApplicationPause(bool pause)
    {
        if (!isLocalPlayer) return;

        string userId = staticVariables.UserProfiledata.user._id.ToString();

        if (NetworkGameManager.Instance)
            NetworkGameManager.Instance.CmdSetPauseState(pause);

        if (pause)
        {
            MirrorNetwork.Instance.currentDisconnectReason = DisconnectReason.UserGoesBackground;
            if (NetworkGameManager.Instance)
                NetworkGameManager.Instance.CmdSendDisconnectType((int)DisconnectReason.UserGoesBackground);
            PlayerPauseEvents.OnPlayerPaused?.Invoke(playerId, userId);
        }
        else
        {
            // Resuming is NOT a disconnect. Calling the reconnect entry point here while the client is still
            // connected starts a phantom pass that takes the one-reconnect-at-a-time guard, so the REAL
            // disconnect arriving a moment later can only be DEFERRED behind it — and its decision then lands
            // a full status round-trip late, which is the window the reason-reset timer used to fire in
            // ("Mirror Client Disconnect - Reason: ApplicationPause" followed by "No reconnection attempt -
            // Reason: Connected", 17-08 report). Only ask when we are actually disconnected; if the drop
            // happened while backgrounded, OnStopClient has already dispatched it.
            if (!NetworkClient.isConnected)
                MirrorNetwork.Instance.ReconnectAfterDisconnect();
            if (NetworkGameManager.Instance)
                NetworkGameManager.Instance.CmdSendDisconnectType((int)DisconnectReason.Connected);
            PlayerPauseEvents.OnPlayerResumed?.Invoke(playerId, userId);
        }

        Debug.Log($"[MirrorPlayer] Local player pause={pause}");
    }
}

public static class PlayerPauseEvents
{
    public static System.Action<string, string> OnPlayerPaused;
    public static System.Action<string, string> OnPlayerResumed;
}
