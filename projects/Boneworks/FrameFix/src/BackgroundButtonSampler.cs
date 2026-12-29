using System;
using MelonLoader;
using StressLevelZero.Rig;
using Valve.VR;

namespace Sst.BoneworksFrameFix;

// Main-thread configuration and draining of the native worker.
// Handles come from the game's logical actions and keep SteamVR custom
// bindings.
internal sealed class BackgroundButtonSampler : IDisposable {
  private ActionInputCoordinator _coordinator;
  private ActionKey _jump, _slowMotion;
  private long _jumpCoverage, _slowMotionCoverage;
  private bool _configured, _failed, _inputAvailable;
  public int Generation { get; private set; }

  public void Start() {
    if (_coordinator != null && _coordinator.IsCapturing || _failed)
      return;
    if (_coordinator != null) {
      _failed = true;
      return;
    }
    if (!ActionInputCoordinator.CanStart ||
        SteamVR_Input.actionsBoolean == null ||
        SteamVR_Input.actionsBoolean.Length == 0 || OpenVR.Input == null)
      return;
    try {
      _coordinator = new ActionInputCoordinator();
      Reset();
    } catch (Exception exception) {
      _failed = true;
      MelonLogger.Warning(
          "Background action capture unavailable; using game action history: " +
          exception.Message
      );
    }
  }

  public void Dispose() {
    var coordinator = _coordinator;
    _coordinator = null;
    coordinator?.RequestStop();
  }

  public void Reset() {
    Generation++;
    _configured = false;
    _inputAvailable = false;
    _jumpCoverage = _slowMotionCoverage = 0;
    _coordinator?.ResetTracked();
  }

  public bool Configure(ControllerRig rig) {
    var jump =
        Key(JumpButtonTiming.Action(JumpButtonTiming.Controller(rig)),
            JumpButtonTiming.Source(rig));
    var slow =
        Key(SlowMotionButtonTiming.Action(SlowMotionButtonTiming.Controller(rig)
            ),
            SlowMotionButtonTiming.Source(rig));
    if (_configured && jump.Equals(_jump) && slow.Equals(_slowMotion))
      return false;
    Reset();
    _jump = jump;
    _slowMotion = slow;
    try {
      TrackBindings();
    } catch (Exception exception) {
      // Controller initialization and binding reloads can change source
      // handles after discovery. Never abort the game's input update.
      _failed = true;
      Dispose();
      MelonLogger.Warning(
          "Using game button history after a binding change: " + exception.Message
      );
    }
    _configured = true;
    return true;
  }

  private static ActionKey
  Key(SteamVR_Action_Boolean action, SteamVR_Input_Sources source
  ) => action == null ? default
                      : new ActionKey {
                          Action = action.handle,
                          Source = SteamVR_Input_Source.GetHandle(source)
                        };

  private void TrackBindings() {
    var coordinator = _coordinator;
    if (coordinator == null || !coordinator.IsCapturing)
      return;
    if (_jump.Action != 0)
      coordinator.TrackDigital(_jump);
    if (_slowMotion.Action != 0)
      coordinator.TrackDigital(_slowMotion);
  }

  public bool
  TryRead(bool inputAvailable, out SampledButtons buttons, out bool lost) {
    buttons = new SampledButtons { Generation = Generation };
    lost = false;
    var coordinator = _coordinator;
    var available = inputAvailable && _configured && coordinator != null &&
        coordinator.IsCapturing;
    if (!available) {
      if (!_inputAvailable)
        return false;
      _inputAvailable = false;
      lost = true;
      return true;
    }
    if (!_inputAvailable) {
      // Input activity while a dashboard owns focus must never be replayed on
      // returning to the game. Reacquire a baseline, even if native bActive
      // remained true throughout the interruption.
      _inputAvailable = true;
      _jumpCoverage = _slowMotionCoverage = 0;
      coordinator.ResetTracked();
      TrackBindings();
      buttons.Generation = ++Generation;
      lost = true;
      return true;
    }
    if (Read(coordinator, _jump, ref _jumpCoverage, out var edge, out lost)) {
      buttons.Timestamp = edge.Timestamp;
      buttons.Jump = edge.State;
      buttons.Updated = 1;
      return true;
    }
    if (Read(
            coordinator, _slowMotion, ref _slowMotionCoverage, out edge,
            out lost
        )) {
      buttons.Timestamp = edge.Timestamp;
      buttons.SlowMotion = edge.State;
      buttons.Updated = 2;
      return true;
    }
    return false;
  }

  private static bool Read(
      ActionInputCoordinator coordinator, ActionKey key, ref long coverage,
      out ActionButtonEdge edge, out bool lost
  ) {
    if (key.Action != 0 && coordinator.TryReadEdge(key, out edge, out lost))
      return true;
    lost = false;
    if (key.Action != 0 &&
        coordinator.TryReadCoverage(key, out var state, out var timestamp) &&
        timestamp > coverage) {
      coverage = timestamp;
      edge = new ActionButtonEdge { Timestamp = timestamp, State = state };
      return true;
    }
    edge = default;
    return false;
  }
}
