using System.Collections.Generic;
using System.Linq;
using GamesPanda.MiniGames;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Tools ▸ New Games ▸ Build server scenes: the eight games of MiniGameNet as the match server needs
/// them, one object that spawns MiniGameNet. The names are those of the app's scenes; the pictures stay in the app.
/// </summary>
public static class NewGamesServerScenes
{
    [MenuItem("Tools/New Games/Build server scenes")]
    public static void Build()
    {
        const string home = "Assets/_Games/NewGames/";
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(home + "Net/MiniGameNet.prefab").GetComponent<MiniGameNet>();
        var list = EditorBuildSettings.scenes.ToList();
        string[] names = { "DotsBoxes", "PandaSoccer", "BubbleBattle", "BombBattle", "CardClash", "IndianRummy", "GemBattle", "TankBattle" };      // OnlineMatch's kinds, in order
        for (int kind = 0; kind < names.Length; kind++)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var spawner = new GameObject("MiniGameServer").AddComponent<MiniGameServerScene>();
            spawner.kind = kind;
            spawner.prefab = prefab;
            string path = $"{home}Scenes/{names[kind]}.unity";
            EditorSceneManager.SaveScene(scene, path);
            if (!list.Exists(s => s.path == path)) list.Add(new EditorBuildSettingsScene(path, true));
        }
        EditorBuildSettings.scenes = list.ToArray();
        AssetDatabase.SaveAssets();
        Debug.Log("[NewGames] server scenes built");
    }
}
