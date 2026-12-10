// Linux dedicated server builds, run with -executeMethod. BuildX64Mono makes the image the backend deploys; the others
// began as an 18 Nov comparison of the full build's RAM with a Snooker-only build. Same stripper and subtarget as ServerMemoryBuild; scene order keeps Loading 0, Login 1,
// Home 2 for code that loads by index. BuildArm64Both makes Linux ARM64 IL2CPP builds (to run natively in
// Docker on an Apple Silicon Mac) and restores the backend / architecture settings afterwards.
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class SnookerOnlyServerBuild
{
    static readonly string[] SnookerScenes =
    {
        "Assets/Scenes/LoadingScene.unity",
        "Assets/Scenes/LoginScene.unity",
        "Assets/_Games/8Ball pool/BallPoolGame/MultiplayerSystem/Scenes/Home.unity",
        "Assets/_Games/Snokker/_Scenes/SnokkerMultiplayer.unity",
    };

    public static void Build() => Run(SnookerScenes, "Builds/SnookerServer/ServerBuild");

    public static void BuildArm64Full() => Arm64(full: true, snooker: false);
    public static void BuildArm64Both() => Arm64(full: true, snooker: true);

    static void Arm64(bool full, bool snooker)
    {
        var target = NamedBuildTarget.Server;
        var oldBackend = PlayerSettings.GetScriptingBackend(target);
        string platform = BuildPipeline.GetBuildTargetName(BuildTarget.StandaloneLinux64);
        string oldArch = EditorUserBuildSettings.GetPlatformSettings(platform, "Architecture");
        Debug.Log($"[Arm64Build] backend was {oldBackend}, architecture was '{oldArch}' ({platform})");
        try
        {
            PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.IL2CPP);
            EditorUserBuildSettings.SetPlatformSettings(platform, "Architecture", "ARM64");
            if (snooker) Run(SnookerScenes, "Builds/Arm64Snooker/ServerBuild");
            if (full) Run(EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(), "Builds/Arm64Full/ServerBuild");
        }
        finally
        {
            PlayerSettings.SetScriptingBackend(target, oldBackend);
            EditorUserBuildSettings.SetPlatformSettings(platform, "Architecture", oldArch ?? "");
            AssetDatabase.SaveAssets();
            Debug.Log("[Arm64Build] settings restored");
        }
    }

    /// <summary>Full server, Linux x64 Mono, to Builds/&lt;-x64Out&gt; (default X64Mono). Restores backend and architecture.</summary>
    public static void BuildX64Mono()
    {
        string outDir = "X64Mono";
        var cli = System.Environment.GetCommandLineArgs();
        for (int i = 0; i + 1 < cli.Length; i++) if (cli[i] == "-x64Out") outDir = cli[i + 1];
        var target = NamedBuildTarget.Server;
        var oldBackend = PlayerSettings.GetScriptingBackend(target);
        string platform = BuildPipeline.GetBuildTargetName(BuildTarget.StandaloneLinux64);
        string oldArch = EditorUserBuildSettings.GetPlatformSettings(platform, "Architecture");
        try
        {
            EditorUserBuildSettings.SetPlatformSettings(platform, "Architecture", "x64");
            PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.Mono2x);
            Run(EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(), $"Builds/{outDir}/ServerBuild");
        }
        finally
        {
            PlayerSettings.SetScriptingBackend(target, oldBackend);
            EditorUserBuildSettings.SetPlatformSettings(platform, "Architecture", oldArch ?? "");
            AssetDatabase.SaveAssets();
            Debug.Log("[X64Build] settings restored");
        }
    }

    static void Run(string[] scenes, string output)
    {
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(output));
        var options = new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = output,
            target = BuildTarget.StandaloneLinux64,
            subtarget = (int)StandaloneBuildSubtarget.Server,
            options = BuildOptions.None
        };
        EditorUserBuildSettings.standaloneBuildSubtarget = StandaloneBuildSubtarget.Server;
        BuildReport report = BuildPipeline.BuildPlayer(options);
        if (report.summary.result != BuildResult.Succeeded)
            throw new BuildFailedException($"Server build failed ({output}): {report.summary.result}, {report.summary.totalErrors} errors.");
        Debug.Log($"[SnookerBuild] Succeeded: {report.summary.totalSize} bytes at {output}");
    }
}
