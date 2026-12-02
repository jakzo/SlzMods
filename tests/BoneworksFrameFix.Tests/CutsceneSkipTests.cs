using System;
using System.Reflection;
using Sst.Common.Boneworks;

// Engine boundary doubles. Tests execute the production Harmony prefix itself.
namespace HarmonyLib {
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class HarmonyPatch : Attribute {
  public HarmonyPatch() {}
  public HarmonyPatch(Type type, string method) {}
}
[AttributeUsage(AttributeTargets.Method)]
internal sealed class HarmonyPrefix : Attribute {}
[AttributeUsage(AttributeTargets.Method)]
internal sealed class HarmonyPostfix : Attribute {}
}

namespace UnityEngine.SceneManagement {
internal struct Scene {
  public int buildIndex;
}
internal static class SceneManager {
  internal static int BuildIndex;
  public static Scene GetActiveScene() => new Scene { buildIndex = BuildIndex };
}
}

internal static class SceneLoader {
  public static bool loading;
}

internal sealed class GameControl_Theatrigon {
  public object _playPlaylistCoroutine, StoppedRoutine;
  public bool _preShow = true, _hasPlayed, _hasLoadedLevel;
  public readonly Video videoPlayer = new Video();
  public int Loads;
  public int _updateCount;
  public sealed class Video {
    public int Stops;
    public bool isPlaying;
    public void Stop() {
      Stops++;
      isPlaying = false;
    }
  }
  public void Stop() => throw new Exception(
      "Original Stop must be called by the game, not the prefix."
  );
  public void StopCoroutine(object routine) => StoppedRoutine = routine;
  public void NEXTLEVEL() {
    if (_hasLoadedLevel)
      return;
    _hasLoadedLevel = true;
    Loads++;
  }
}

namespace Sst.BoneworksFrameFix {
internal sealed class Mod {
  public static Mod Instance { get; set; }
  public bool StandardizeCutsceneSkips { get; set; }
}

internal static class CutsceneSkipTests {
  public static void Run() {
    var prefix =
        typeof(CutsceneSkip)
            .GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic);
    var started =
        typeof(CutsceneSkip)
            .GetMethod("Started", BindingFlags.Static | BindingFlags.NonPublic);
    void Start(GameControl_Theatrigon controller) =>
        started.Invoke(null, new object[] { controller });
    bool Press(GameControl_Theatrigon controller) =>
        (bool)prefix.Invoke(null, new object[] { controller });
    void Check(bool condition, string message) {
      if (!condition)
        throw new Exception("Cutscene skip: " + message);
    }

    Mod.Instance = null;
    var untouched = new GameControl_Theatrigon();
    Check(
        Press(untouched) && untouched._preShow,
        "uninitialized mod preserves native behavior"
    );
    Mod.Instance = new Mod { StandardizeCutsceneSkips = false };
    Start(untouched);
    Check(
        untouched._updateCount == 0,
        "disabled preference leaves the counter unchanged"
    );
    Check(
        Press(untouched) && untouched._preShow,
        "disabled preference preserves native behavior"
    );
    Mod.Instance.StandardizeCutsceneSkips = true;
    UnityEngine.SceneManagement.SceneManager.BuildIndex = 3;
    Start(untouched);
    Check(untouched._updateCount == 0, "other levels keep their counters");
    Check(Press(untouched) && untouched._preShow, "other levels are untouched");

    foreach (var scene in new[] {
               SceneIndices.IntroCutscene, SceneIndices.SecondCutscene
             }) {
      UnityEngine.SceneManagement.SceneManager.BuildIndex = scene;
      SceneLoader.loading = true;
      var early = new GameControl_Theatrigon();
      Start(early);
      Check(
          early._updateCount == 101 && early._preShow && !early._hasPlayed,
          "Start removes only the frame-count gate, preserving alignment and playback state"
      );
      Check(
          !Press(early) && !early._preShow && early._hasPlayed &&
              early.Loads == 0,
          "early press without video softlocks instead of queuing"
      );
      Check(
          !early._hasLoadedLevel,
          "no-playlist softlock preserves native latch state"
      );
      SceneLoader.loading = false;
      Check(
          early.Loads == 0,
          "finishing the loader does not dispatch an early request"
      );
      Check(
          !Press(early) && early.Loads == 0,
          "another callback after loading cannot recover the early no-video softlock"
      );

      SceneLoader.loading = true;
      var routine = new object();
      early = new GameControl_Theatrigon { _playPlaylistCoroutine = routine };
      early.videoPlayer.isPlaying = true;
      Check(
          !Press(early) && early._hasLoadedLevel && early.Loads == 0,
          "early press with video locks without issuing a racing async load"
      );
      Check(
          early.StoppedRoutine == routine &&
              early._playPlaylistCoroutine == null &&
              early.videoPlayer.Stops == 1 && !early._preShow &&
              early._hasPlayed,
          "early press preserves Stop cleanup"
      );

      SceneLoader.loading = false;
      var ready = new GameControl_Theatrigon();
      Check(
          !Press(ready) && ready.Loads == 0 && !ready._preShow &&
              ready._hasPlayed,
          "idle loader alone is insufficient without video playback"
      );
      Press(ready);
      Check(
          ready.Loads == 0,
          "repeated callback cannot recover a no-video softlock"
      );

      var preparing =
          new GameControl_Theatrigon { _playPlaylistCoroutine = routine };
      Check(
          !Press(preparing) && preparing.Loads == 0 &&
              preparing._hasLoadedLevel,
          "a preparing playlist cannot skip before video starts"
      );

      var playing =
          new GameControl_Theatrigon { _playPlaylistCoroutine = routine };
      playing.videoPlayer.isPlaying = true;
      Check(
          Press(playing) && playing._playPlaylistCoroutine == routine &&
              playing.Loads == 0,
          "ready normal playback uses the original Stop method"
      );
    }
    Mod.Instance = null;
  }
}
}
