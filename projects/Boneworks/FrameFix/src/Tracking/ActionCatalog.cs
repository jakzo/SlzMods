using System.Collections.Generic;
using Valve.VR;

namespace Sst.BoneworksFrameFix;

internal struct ActionDescriptor {
  public ActionKey Key;
  public bool Digital;
}

internal static class ActionCatalog {
  // Main-thread discovery only. Querying handles does not add action sources to
  // the SDK update lists or bypass the user's SteamVR binding resolution.
  public static ActionDescriptor[] Discover() {
    var sources = new HashSet<ulong>();
    foreach (var source in SteamVR_Input_Source.GetAllSources()) {
      var handle = SteamVR_Input_Source.GetHandle(source);
      if (handle != 0 || source == SteamVR_Input_Sources.Any)
        sources.Add(handle);
    }
    var entries = new List<ActionDescriptor>();
    foreach (var action in SteamVR_Input.actionsBoolean)
      Add(entries, sources, action.handle, true);
    foreach (var action in SteamVR_Input.actionsSingle)
      Add(entries, sources, action.handle, false);
    foreach (var action in SteamVR_Input.actionsVector2)
      Add(entries, sources, action.handle, false);
    foreach (var action in SteamVR_Input.actionsVector3)
      Add(entries, sources, action.handle, false);
    return entries.ToArray();
  }

  private static void
  Add(List<ActionDescriptor> entries, HashSet<ulong> sources, ulong action,
      bool digital) {
    if (action == 0)
      return;
    foreach (var source in sources)
      entries.Add(new ActionDescriptor {
        Key = new ActionKey { Action = action, Source = source },
        Digital = digital
      });
  }
}
