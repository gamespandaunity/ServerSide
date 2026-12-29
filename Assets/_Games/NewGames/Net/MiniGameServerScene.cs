using Mirror;
using UnityEngine;

namespace GamesPanda.MiniGames
{
    /// <summary>All there is in a new game's scene on the match server: spawns the game's network object.</summary>
    public class MiniGameServerScene : MonoBehaviour
    {
        public int kind;            // OnlineMatch.Dots, Soccer, Bubble, Bomb
        public MiniGameNet prefab;

        System.Collections.IEnumerator Start()
        {
            // Mirror finishes its own scene change (spawns the scene's objects, readies the phones) right after the load.
            while (NetworkServer.isLoadingScene) yield return null;
            if (!NetworkServer.active) yield break;
            var net = Instantiate(prefab);
            NetworkServer.Spawn(net.gameObject);
            net.ServerSetUp(kind);
        }
    }
}
