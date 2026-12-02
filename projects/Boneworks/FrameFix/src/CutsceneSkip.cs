using HarmonyLib;
using Sst.Common.Boneworks;
using UnityEngine.SceneManagement;

namespace Sst.BoneworksFrameFix;

[HarmonyPatch]
internal static class CutsceneSkip {
  private static bool Enabled {
    get {
      if (Mod.Instance?.StandardizeCutsceneSkips != true)
        return false;
      var scene = SceneManager.GetActiveScene().buildIndex;
      return scene == SceneIndices.IntroCutscene ||
          scene == SceneIndices.SecondCutscene;
    }
  }

  [HarmonyPatch(typeof(GameControl_Theatrigon), "Start")]
  [HarmonyPostfix]
  private static void Started(GameControl_Theatrigon __instance) {
    if (Enabled)
      __instance._updateCount = 101;
  }

  [HarmonyPatch(
      typeof(GameControl_Theatrigon), nameof(GameControl_Theatrigon.Stop)
  )]
  [HarmonyPrefix]
  private static bool Prefix(GameControl_Theatrigon __instance) {
    if (!Enabled)
      return true;

    var routine = __instance._playPlaylistCoroutine;
    if (!SceneLoader.loading && routine != null &&
        __instance.videoPlayer.isPlaying)
      return true;

    __instance._preShow = false;
    __instance._hasPlayed = true;
    if (routine != null) {
      __instance.StopCoroutine(routine);
      __instance._playPlaylistCoroutine = null;
      __instance.videoPlayer.Stop();
      __instance._hasLoadedLevel = true;
    }
    return false;
  }
}
