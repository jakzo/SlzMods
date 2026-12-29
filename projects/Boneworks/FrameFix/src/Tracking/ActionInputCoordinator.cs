using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using MelonLoader;
using Valve.VR;

namespace Sst.BoneworksFrameFix;

// Main-thread adapter. Native hooks own the game's refresh boundary, while the
// unmanaged sampler publishes intermediate button observations for physics.
internal sealed partial class ActionInputCoordinator : IDisposable {
  private static ActionInputCoordinator _current;
  private readonly NativeInputBackend _native = NativeInputBackend.Instance;
  private readonly ActionDescriptor[] _catalog = ActionCatalog.Discover();
  private readonly Dictionary<ActionKey, int> _lookup =
      new Dictionary<ActionKey, int>();
  private readonly Dictionary<int, ActionEdgeHistory> _histories =
      new Dictionary<int, ActionEdgeHistory>();
  private readonly List<(IntPtr Cell, IntPtr Hook)> _hooks =
      new List<(IntPtr, IntPtr)>();
  private readonly NativeInputBackend.ActionSample[] _samples =
      new NativeInputBackend.ActionSample[8192];
  private NativeInputBackend.ActionStats _stats;
  private bool _wanted = true, _disposed;
  private long _stopAfterGeneration, _dropped;

  public ActionInputCoordinator() {
    if (_current != null)
      throw new InvalidOperationException(
          "An action coordinator already owns this client."
      );
    if (_catalog.Length == 0)
      throw new InvalidOperationException("SteamVR actions are not initialized."
      );
    var descriptors = new NativeInputBackend.Descriptor[_catalog.Length];
    for (var i = 0; i < _catalog.Length; ++i) {
      var item = _catalog[i];
      descriptors[i] = new NativeInputBackend.Descriptor {
        Action = item.Key.Action, Source = item.Key.Source,
        Digital = item.Digital ? 1u : 0
      };
      _lookup.Add(item.Key, i);
    }
    var skeletons = new List<ulong>();
    foreach (var action in SteamVR_Input.actionsSkeleton)
      if (action.handle != 0 && !skeletons.Contains(action.handle))
        skeletons.Add(action.handle);
    if (_native.Prepare(
            NativeInputBackend.Interface(OpenVR.IVRInput_Version), descriptors,
            (uint)descriptors.Length, skeletons.ToArray(), (uint)skeletons.Count
        ) != 1)
      throw new InvalidOperationException("Native input configuration rejected."
      );
    try {
      foreach (var slot in new uint[] { 4, 5, 6, 9, 15, 16 }) {
        if (_native.Hook(slot, out var cell, out var hook) != 1)
          throw new InvalidOperationException(
              "Missing native input hook " + slot
          );
        var original = Marshal.ReadIntPtr(cell);
        MelonUtils.NativeHookAttach(cell, hook);
        if (Marshal.ReadIntPtr(cell) == original)
          throw new InvalidOperationException(
              "Native input detour failed for " + slot
          );
        _hooks.Add((cell, hook));
      }
      _current = this;
      _native.Enable(1);
      RefreshStats();
    } catch {
      for (var i = _hooks.Count - 1; i >= 0; --i)
        MelonUtils.NativeHookDetach(_hooks[i].Cell, _hooks[i].Hook);
      _native.Release();
      throw;
    }
  }

  public static bool CanStart => _current == null;
  public bool IsCapturing {
    get {
      RefreshStats();
      return _wanted && !_disposed && _stats.Enabled != 0;
    }
  }
  public bool SafeToDispose {
    get {
      RefreshStats();
      return !_wanted && _stats.Pinned == 0 &&
          _stats.GameGeneration >= _stopAfterGeneration;
    }
  }
  private void RefreshStats() {
    if (!_disposed)
      _native.Read(_samples, 0, out _stats);
  }
  public static void UpdateHandoff() {
    var owner = _current;
    if (owner == null)
      return;
    if (owner._wanted && !owner.IsCapturing) {
      MelonLogger.Warning(
          "Background action capture stopped after OpenVR error " +
          owner._stats.Error + "; using game action history."
      );
      owner.RequestStop();
    }
    if (owner.SafeToDispose)
      owner.Dispose();
  }

  public void TrackDigital(ActionKey key) {
    if (!_lookup.TryGetValue(key, out var index) || !_catalog[index].Digital)
      throw new ArgumentException(
          "Unknown digital action/source.", nameof(key)
      );
    if (!_histories.ContainsKey(index))
      _histories.Add(index, new ActionEdgeHistory());
    if (_native.Track((uint)index, 1) != 1)
      throw new InvalidOperationException("Could not track logical action.");
  }
  public void ResetTracked() {
    if (_disposed)
      return;
    _native.ClearTracked();
    _histories.Clear();
  }
  private void Drain() {
    if (_disposed)
      return;
    uint count;
    do {
      count = _native.Read(_samples, (uint)_samples.Length, out _stats);
      if (_stats.Dropped != _dropped) {
        foreach (var history in _histories.Values)
          history.LoseCoverage();
        _dropped = _stats.Dropped;
      }
      for (var i = 0; i < count; ++i) {
        var sample = _samples[i];
        if (!_histories.TryGetValue((int)sample.Index, out var history))
          continue;
        var timestamp = _native.Timestamp(sample.Timestamp);
        history.Observe(
            sample.Data, sample.Error, timestamp, Stopwatch.Frequency
        );
#if DEBUG
        OnDigitalSample(
            _catalog[sample.Index].Key, sample.Data, sample.Error, true,
            timestamp
        );
#endif
      }
    } while (count == _samples.Length);
  }
  public bool
  TryReadEdge(ActionKey key, out ActionButtonEdge edge, out bool lost) {
    Drain();
    if (_lookup.TryGetValue(key, out var index) &&
        _histories.TryGetValue(index, out var history))
      return history.TryRead(out edge, out lost);
    edge = default;
    lost = false;
    return false;
  }
  public bool
  TryReadCoverage(ActionKey key, out SampledButton state, out long timestamp) {
    // Read the same batch as TryReadEdge. Draining again here can publish
    // the final state of a new batch before its queued transitions.
    if (_lookup.TryGetValue(key, out var index) &&
        _histories.TryGetValue(index, out var history)) {
      state = history.State;
      timestamp = history.LatestTimestamp;
      return timestamp != 0;
    }
    state = SampledButton.Unavailable;
    timestamp = 0;
    return false;
  }
  public void RequestStop() {
    if (!_wanted)
      return;
    _wanted = false;
    _native.Enable(0);
    RefreshStats();
    _stopAfterGeneration = _stats.GameGeneration + (_stats.Pinned != 0 ? 2 : 0);
    if (SafeToDispose)
      Dispose();
  }
  public void Dispose() {
    if (_disposed)
      return;
    if (!SafeToDispose)
      throw new InvalidOperationException(
          "Native input still requires a game refresh handoff."
      );
    for (var i = _hooks.Count - 1; i >= 0; --i)
      MelonUtils.NativeHookDetach(_hooks[i].Cell, _hooks[i].Hook);
    if (_native.Release() != 1)
      throw new InvalidOperationException(
          "Native input configuration could not be released."
      );
    _disposed = true;
    if (ReferenceEquals(_current, this))
      _current = null;
  }
#if DEBUG
  partial void OnDigitalSample(
      ActionKey key, DigitalActionData data, int error, bool worker,
      long timestamp
  );
#endif
}
