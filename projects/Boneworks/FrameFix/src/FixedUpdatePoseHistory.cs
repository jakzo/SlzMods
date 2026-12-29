using System;
using System.Diagnostics;
using HarmonyLib;
using MelonLoader;
using StressLevelZero.Rig;
using UnhollowerBaseLib;
using UnityEngine;
using Valve.VR;
using RigController = StressLevelZero.Rig.Controller;

namespace Sst.BoneworksFrameFix;

internal sealed partial class FixedUpdatePoseHistory {
  private const int HistoryCapacity = 4096;

  private static FixedUpdatePoseHistory _instance;

  private readonly bool _enabled;
  private readonly int _sampleRate;
  private readonly int _delayTicks;
  private readonly bool _protectRisingHeadFromCatchUp;
  private readonly float _jumpRiseSpeedThreshold;
  private readonly long _jumpRiseWindowTicks;
  private readonly long _maximumCatchUpHistoryTicks;
  private readonly PoseHistoryBuffer _history =
      new PoseHistoryBuffer(HistoryCapacity);
  private readonly FixedTimeMapper _timeMapper = new FixedTimeMapper();
  private readonly FixedTickTimeline _tickTimeline;
  private readonly InputStartupGrace _startupGrace = new InputStartupGrace();
  private CVRSystem _system;
  private readonly HeadwearRenderPose _headwear = new HeadwearRenderPose();
  private Il2CppStructArray<TrackedDevicePose_t> _extendedPoses;
  private volatile bool _running;
  private bool _startFailed;
  private NativeInputBackend _native;
  private bool _ownsNativeRecorder;
  private readonly NativeInputBackend.HeadSample[] _headSamples =
      new NativeInputBackend.HeadSample[8192];
  private long _headSamplesDropped;

  private int _lastUnityFrame = -1;
  private bool _jumpCatchUpDebt;
  private readonly BackgroundButtonSampler _buttonSampler =
      new BackgroundButtonSampler();
  private readonly ButtonHistory _jumpButtons = new ButtonHistory();
  private readonly ButtonHistory _slowMotionButtons = new ButtonHistory();
  private bool _deliveringQueuedJump;
  private readonly SlowMotionReplayState _slowMotionReplay =
      new SlowMotionReplayState(Stopwatch.Frequency);
  private bool _suppressLiveSlowMotion;
  private ControllerRig _slowMotionRig;
  private SteamControllerRig _currentSteamRig;
  private CurrentFixedPose _current;
  private bool IsActive => _enabled && _running && !_startupGrace.IsActive;

  private partial struct CurrentFixedPose {
    public bool Attempted, Available, HeadApplied, FixedJumpButtonHeld;
    public float FixedDeltaTime, TimeScale;
    public long TargetTimestamp;
    public bool JumpProtectionActive;
    public TrackedPoseValue Head;
  }

  public FixedUpdatePoseHistory(
      bool enabled, int sampleRate, int delayTicks, float catchUpSpeed,
      float catchUpHistorySeconds, bool protectRisingHeadFromCatchUp,
      float jumpRiseSpeedThreshold, float jumpRiseDetectionWindowSeconds
  ) {
    _enabled = enabled;
    _sampleRate = Math.Max(1, Math.Min(1000, sampleRate));
    _delayTicks = Math.Max(1, Math.Min(8, delayTicks));
    _protectRisingHeadFromCatchUp = protectRisingHeadFromCatchUp;
    _jumpRiseSpeedThreshold =
        Math.Max(0.05f, Math.Min(5f, jumpRiseSpeedThreshold));
    _jumpRiseWindowTicks = (long)Math.Round(
        Math.Max(0.02f, Math.Min(0.5f, jumpRiseDetectionWindowSeconds)) *
        Stopwatch.Frequency
    );
    _maximumCatchUpHistoryTicks = (long)Math.Round(
        Math.Max(0.1f, Math.Min(5f, catchUpHistorySeconds)) *
        Stopwatch.Frequency
    );
    _tickTimeline = new FixedTickTimeline(_timeMapper, catchUpSpeed);
    _instance = this;
  }

  public bool IsJumpDetected => IsActive && _current.JumpProtectionActive;

  public float InputTicksBehindCurrent {
    get {
      if (!_enabled || !_running || !_current.Attempted ||
          _current.TargetTimestamp == 0 || _current.FixedDeltaTime <= 0f ||
          _current.TimeScale <= 0.000001f)
        return -1f;
      var interval =
          _current.FixedDeltaTime / _current.TimeScale * Stopwatch.Frequency;
      if (interval <= 0.0)
        return -1f;
      var age =
          Math.Max(0L, Stopwatch.GetTimestamp() - _current.TargetTimestamp);
      return (float)(age / interval);
    }
  }

  public void ObserveRenderedFrame() {
    if (!_enabled)
      return;
    var now = Stopwatch.GetTimestamp();
    var ready = SteamVR_Input.initialized && !SteamVR_Input.isStartupFrame;
#if DEBUG
    DebugAllowSyntheticUpdates(ref ready);
#endif
    if (SceneLoader.loading || !ready) {
      if (_running || !_startupGrace.IsActive) {
        StopSampler();
        ResetInputPlayback();
      }
      _startupGrace.ObserveFrame(now / (double)Stopwatch.Frequency, true);
#if DEBUG
      DebugObserveFrame(now);
#endif
      return;
    }
    EnsureStarted();
    DrainHeadSamples();
    if (IsActive && _system != null && Mod.Instance.CaptureBackgroundButtons)
      _buttonSampler.Start();
    _headwear.FindSlot();
    _timeMapper.ObserveFrame(now, Time.time, Time.timeScale);
    if (_startupGrace.ObserveFrame(now / (double)Stopwatch.Frequency, false))
      ResetInputPlayback();
#if DEBUG
    DebugObserveFrame(now);
#endif
  }

  public void ResetScene() {
    _headwear.Reset();
    ResetInputPlayback();
    _startupGrace.Reset();
#if DEBUG
    DebugResetScene();
#endif
  }

  private void ResetInputPlayback() {
    ReleaseSlowMotionOwnership();
    _current = new CurrentFixedPose();
    _lastUnityFrame = -1;
    _jumpCatchUpDebt = false;
    _buttonSampler.Reset();
    ResetButtonHistory();
    _suppressLiveSlowMotion = false;
    _currentSteamRig = null;
    _tickTimeline.Reset();
  }

  public void Shutdown() {
    _headwear.Reset();
    ReleaseSlowMotionOwnership();
    StopSampler();
#if DEBUG
    EndDiagnosticRun();
#endif
    if (ReferenceEquals(_instance, this))
      _instance = null;
  }

  private void StopSampler() {
    _running = false;
    if (_ownsNativeRecorder) {
      if (_native.Stop() == 1)
        _ownsNativeRecorder = false;
      else
        MelonLogger.Warning(
            "Native input sampler did not stop within two seconds; its module and resources remain loaded."
        );
    }
    _buttonSampler.Dispose();
#if DEBUG
    DebugStopSampler();
#endif
  }

  private void EnsureStarted() {
    if (_running || _startFailed)
      return;
    try {
#if DEBUG
      if (DebugStartSyntheticSampler())
        return;
#endif
      _system = OpenVR.System;
      if (_system == null)
        return;
      _native = NativeInputBackend.Instance;
      var table = NativeInputBackend.Interface(OpenVR.IVRSystem_Version);
      if (_native.Start(
              System.Runtime.InteropServices.Marshal.ReadIntPtr(
                  table, 11 * IntPtr.Size
              ),
              _sampleRate
          ) != 1)
        throw new InvalidOperationException("Native pose sampler refused start."
        );
      _ownsNativeRecorder = true;
      _headSamplesDropped = 0;
      _running = true;
#if DEBUG
      MelonLogger.Msg(
          "Fixed-update pose history active at " + _sampleRate + " Hz with " +
          _delayTicks + " tick interpolation delay."
      );
#endif
    } catch (Exception exception) {
      StopSampler();
      _system = null;
      _running = false;
      _startFailed = true;
      MelonLogger.Warning(
          "Could not start fixed-update pose history: " + exception.Message
      );
    }
  }
  private void DrainHeadSamples() {
    if (!_running || _native == null)
      return;
    var count = _native.ReadHead(
        _headSamples, (uint)_headSamples.Length, out var stats
    );
    for (var i = 0; i < count; ++i) {
      var sample = _headSamples[i];
      _history.Add(new PoseHistorySample {
        Timestamp = _native.Timestamp(sample.Timestamp),
        Head =
            new TrackedPoseValue {
              X = sample.X, Y = sample.Y, Z = sample.Z,
              IsValid = sample.Valid != 0
            },
      });
    }
    if (stats.Dropped != _headSamplesDropped) {
      _headSamplesDropped = stats.Dropped;
      ResetInputPlayback();
    }
#if DEBUG
    DebugNativeSamplerStats(stats);
#endif
    if (stats.Running == 0) {
      _running = false;
      _startFailed = true;
      _buttonSampler.Dispose();
      MelonLogger.Warning(
          "Native input sampler stopped unexpectedly; using current game inputs."
      );
    }
  }

  private void PrepareFixedTick(SteamControllerRig rig) {
    _headwear.BeginTick();
    DrainHeadSamples();
    _current = new CurrentFixedPose();
    _currentSteamRig = rig;
    if (!IsActive)
      return;
    var runFixedUpdates = rig._runFixedUpdates;
#if DEBUG
    DebugAllowSyntheticUpdates(ref runFixedUpdates);
#endif
    if (!runFixedUpdates)
      return;
    DrainButtonSamples();
    var frame = Time.frameCount;
    var firstTickInFrame = frame != _lastUnityFrame;
    _lastUnityFrame = frame;
    var fixedTime = Time.fixedTime;
    var fixedDelta = Time.fixedDeltaTime;
    var timeScale = Time.timeScale;
    _current = new CurrentFixedPose {
      Attempted = true,
      FixedDeltaTime = fixedDelta,
      TimeScale = timeScale,
    };
#if DEBUG
    DebugBeginFixedTick(frame, firstTickInFrame, fixedTime);
#endif
    var headVelocityAvailable = _history.TryGetHeadVerticalVelocity(
        _jumpRiseWindowTicks, Stopwatch.Frequency, out var headVerticalVelocity
    );
    var jumpProtectionActive = _protectRisingHeadFromCatchUp &&
        headVelocityAvailable &&
        headVerticalVelocity >= _jumpRiseSpeedThreshold;
    if (!_tickTimeline.TryAdvance(
            fixedTime, fixedDelta, timeScale, Stopwatch.Frequency,
            firstTickInFrame, jumpProtectionActive, out var simulationTimestamp,
            out var independentlyMappedTimestamp, out var reanchored
        )) {
#if DEBUG
      DebugUnavailable();
#endif
      return;
    }
    _current.JumpProtectionActive = jumpProtectionActive;
    if (_tickTimeline.LastForwardCorrectionSuppressed)
      _jumpCatchUpDebt = true;
    var targetTimestamp = simulationTimestamp -
        (long)Math.Round(
            _delayTicks * fixedDelta / Math.Max(0.000001f, timeScale) *
            Stopwatch.Frequency
        );
    var now = Stopwatch.GetTimestamp();
    var fixedIntervalTicks = (long)Math.Round(
        fixedDelta / Math.Max(0.000001f, timeScale) * Stopwatch.Frequency
    );
    var normalMaximumHistoryAgeTicks =
        fixedIntervalTicks * _delayTicks + Stopwatch.Frequency / 4;
    var extendedHistoryAge = jumpProtectionActive || _jumpCatchUpDebt;
    var maximumHistoryAgeTicks = extendedHistoryAge
        ? Math.Max(
              normalMaximumHistoryAgeTicks,
              fixedIntervalTicks * _delayTicks + _maximumCatchUpHistoryTicks
          )
        : normalMaximumHistoryAgeTicks;
    var targetAgeTicks = Math.Max(0, now - targetTimestamp);
    if (_jumpCatchUpDebt && !jumpProtectionActive &&
        targetAgeTicks <= normalMaximumHistoryAgeTicks)
      _jumpCatchUpDebt = false;
    _current.TargetTimestamp = targetTimestamp;
#if DEBUG
    DebugClockMapped(
        simulationTimestamp, independentlyMappedTimestamp, reanchored,
        headVelocityAvailable, headVerticalVelocity, targetAgeTicks,
        maximumHistoryAgeTicks
    );
#endif
    if (targetAgeTicks > maximumHistoryAgeTicks) {
#if DEBUG
      DebugUnavailablePose(now, default, default, PoseBracketStatus.Stale);
#endif
      return;
    }
    if (!_history.TryGetBracket(
            targetTimestamp, out var before, out var after, out var status
        )) {
#if DEBUG
      DebugUnavailablePose(now, before, after, status);
#endif
      return;
    }
    if (status == PoseBracketStatus.AfterHistory &&
        _history.TryGetLatestPair(out before, out after)) {
      var predictionTicks = targetTimestamp - after.Timestamp;
      var maximumPredictionTicks = Stopwatch.Frequency / 10;
      if (predictionTicks > 0 && predictionTicks <= maximumPredictionTicks) {
        status = PoseBracketStatus.Extrapolated;
      }
    }
    if (status != PoseBracketStatus.Exact &&
        status != PoseBracketStatus.Interpolated &&
        status != PoseBracketStatus.Extrapolated) {
#if DEBUG
      DebugUnavailablePose(now, before, after, status);
#endif
      return;
    }
    var span = after.Timestamp - before.Timestamp;
    var amount = span <= 0
        ? 0f
        : (float)((targetTimestamp - before.Timestamp) / (double)span);
    if (status != PoseBracketStatus.Extrapolated)
      amount = Math.Max(0f, Math.Min(1f, amount));
    var head = status == PoseBracketStatus.Extrapolated
        ? PoseHistoryMath.Extrapolate(before.Head, after.Head, amount)
        : PoseHistoryMath.Interpolate(before.Head, after.Head, amount);
    _current.Available = true;
    _current.Head = head;
#if DEBUG
    DebugSetBracket(before, after, status, amount);
#endif
  }

  private long ButtonMaximumAge => Math.Max(
      Stopwatch.Frequency / 20, Stopwatch.Frequency * 3L / _sampleRate
  );

  private void ResetButtonHistory() {
#if DEBUG
    InputReplayCapture.Reset();
#endif
    _jumpButtons.Reset();
    _slowMotionButtons.Reset();
  }

  private void DrainButtonSamples() {
    var inputAvailable = _system != null && _system.IsInputAvailable();
    while (_buttonSampler.TryRead(inputAvailable, out var buttons, out var lost)
    ) {
      if (lost) {
        _jumpButtons.Reset();
        _slowMotionButtons.Reset();
#if DEBUG
        DebugButtonHistoryLost();
#endif
      }
      if (buttons.Generation != _buttonSampler.Generation)
        continue;
      var jumpChanged = (buttons.Updated & 1) != 0 &&
          _jumpButtons.Observe(buttons.Timestamp, buttons.Jump);
      var slowChanged = (buttons.Updated & 2) != 0 &&
          _slowMotionButtons.Observe(buttons.Timestamp, buttons.SlowMotion);
#if DEBUG
      DebugObserveButtons(buttons, jumpChanged, slowChanged);
#endif
    }
  }

  private void ObserveJumpButton(SteamControllerRig rig) {
    if (!IsActive || !rig)
      return;
    if (!rig._runFixedUpdates) {
      _buttonSampler.Reset();
      ResetButtonHistory();
      return;
    }
    if (_buttonSampler.Configure(rig)) {
      ResetButtonHistory();
#if DEBUG
      DebugButtonConfiguration(rig);
#endif
    }
    DrainButtonSamples();
    var controller = JumpButtonTiming.Controller(rig);
    var now = Stopwatch.GetTimestamp();
    if (!JumpButtonTiming.UsesAButton(controller))
      return;
    var timestamp =
        JumpButtonTiming.ReadEdgeTimestamp(rig, now, Time.realtimeSinceStartup);
    ObserveLiveButton(
        _jumpButtons, timestamp, now,
        controller.GetAButton() ? SampledButton.Held : SampledButton.Released,
        "jump"
    );
  }

  private void BeginControllerEarlyUpdate(ControllerRig rig) {
    _suppressLiveSlowMotion = false;
    if (!IsActive || !rig || !rig._runFixedUpdates)
      return;
    var controller = SlowMotionButtonTiming.Controller(rig);
    if (!SlowMotionButtonTiming.IsSupported(controller))
      return;
    AcquireSlowMotionOwnership(rig);
    _suppressLiveSlowMotion = true;
  }

  private void AcquireSlowMotionOwnership(ControllerRig rig) {
    if (_slowMotionRig == rig)
      return;
    ReleaseSlowMotionOwnership();
    _slowMotionRig = rig;
    if (rig._timeInput) {
      // unscaledTime becomes the fixed clock inside FixedUpdate. These
      // deadlines need the context-independent clock, including during catch-up
      // batches.
      var clock = ReadUnityClock();
      _slowMotionReplay.AdoptPendingToggle(
          clock.Timestamp +
          (long)Math.Round(
              (rig._timeInputTimer - clock.Realtime) * Stopwatch.Frequency
          )
      );
      rig._timeInput = false;
    }
  }

  private void ReleaseSlowMotionOwnership() {
    if (_slowMotionRig && _slowMotionReplay.PendingToggleTimestamp != 0) {
      var clock = ReadUnityClock();
      _slowMotionRig._timeInputTimer = clock.Realtime +
          (float)((_slowMotionReplay.PendingToggleTimestamp - clock.Timestamp) /
                  (double)Stopwatch.Frequency);
      _slowMotionRig._timeInput = true;
    }
    _slowMotionRig = null;
    _slowMotionReplay.Reset();
  }

  private static (long Timestamp, float Realtime) ReadUnityClock() {
    var best = long.MaxValue;
    var result = (Timestamp: 0L, Realtime: 0f);
    for (var i = 0; i < 3; ++i) {
      var before = Stopwatch.GetTimestamp();
      var realtime = Time.realtimeSinceStartup;
      var after = Stopwatch.GetTimestamp();
      if (after - before >= best)
        continue;
      best = after - before;
      result = (before + best / 2, realtime);
    }
    return result;
  }

  private void EndControllerEarlyUpdate(ControllerRig rig) {
    if (!IsActive || !_suppressLiveSlowMotion || !rig)
      return;
    ObserveLiveSlowMotionButton(rig);
    rig._timeInput = false;
    _suppressLiveSlowMotion = false;
  }

  private void ObserveLiveSlowMotionButton(ControllerRig rig) {
    DrainButtonSamples();
    var controller = SlowMotionButtonTiming.Controller(rig);
    var now = Stopwatch.GetTimestamp();
    if (!SlowMotionButtonTiming.IsSupported(controller))
      return;
    var action = SlowMotionButtonTiming.Action(controller);
    var changedTime = action == null
        ? 0f
        : action.GetTimeLastChanged(SlowMotionButtonTiming.Source(rig));
    var timestamp = JumpButtonTiming.UnityRealtimeToStopwatch(
        changedTime, Time.realtimeSinceStartup, now
    );
    ObserveLiveButton(
        _slowMotionButtons, timestamp, now,
        SlowMotionButtonTiming.IsPressed(controller) ? SampledButton.Held
                                                     : SampledButton.Released,
        "slow-motion"
    );
  }

  private void ObserveLiveButton(
      ButtonHistory history, long timestamp, long now, SampledButton state,
      string name
  ) {
    var changed = history.ObserveLive(timestamp, now, ButtonMaximumAge, state);
#if DEBUG
    if (changed)
      InputReplayCapture.Live(timestamp, state, name == "jump");
#endif
  }

  private void DeliverSlowMotionEvents(ControllerRig rig) {
    if (!IsActive || !_current.Attempted || _current.TargetTimestamp == 0 ||
        !rig)
      return;
    var manager = rig.manager;
    var health = manager && manager.playerHealth ? manager.playerHealth : null;
    var globalTime = health ? health.globalTimeControl : null;
    if (!globalTime)
      return;
    AcquireSlowMotionOwnership(rig);
    while (true) {
      var edgeTimestamp = _slowMotionButtons.NextTimestamp;
      var toggleTimestamp = _slowMotionReplay.PendingToggleTimestamp == 0
          ? long.MaxValue
          : _slowMotionReplay.PendingToggleTimestamp;
      var nextTimestamp = Math.Min(edgeTimestamp, toggleTimestamp);
      if (nextTimestamp > _current.TargetTimestamp)
        break;
      if (toggleTimestamp <= edgeTimestamp) {
        if (_slowMotionReplay.ConsumeToggleAt(_current.TargetTimestamp) ==
            SlowMotionReplayCommand.ToggleTimeScale)
          globalTime.TOGGLE_TIMESCALE();
#if DEBUG
        DebugSlowMotionToggled(toggleTimestamp);
#endif
        continue;
      }
      if (!_slowMotionButtons.TryConsume(
              _current.TargetTimestamp, out var edge
          ))
        break;
      if (edge.IsInitial)
        continue;
      var command = _slowMotionReplay.Apply(edge);
      if (command == SlowMotionReplayCommand.DecreaseTimeScale) {
        if (rig.slowMoEnabled)
          globalTime.DECREASE_TIMESCALE();
      }
#if DEBUG
      DebugSlowMotionEdge(command, edge.Timestamp);
#endif
    }
    rig._timeInput = false;
  }

  private bool
  ShouldSuppressLiveSlowMotion() => IsActive && _suppressLiveSlowMotion;

  private bool InterceptJump(ControllerRig rig) {
    if (_deliveringQueuedJump || !IsActive || !rig)
      return true;
    var controller = JumpButtonTiming.Controller(rig);
    if (!JumpButtonTiming.UsesAButton(controller) || !controller.GetAButtonUp())
      return true;
    var now = Stopwatch.GetTimestamp();
    var timestamp =
        JumpButtonTiming.ReadEdgeTimestamp(rig, now, Time.realtimeSinceStartup);
    ObserveLiveButton(
        _jumpButtons, timestamp, now, SampledButton.Released, "jump"
    );
    return false;
  }

  private void DeliverQueuedJump(ControllerRig rig) {
    if (!IsActive || !rig || !_current.Attempted ||
        _current.TargetTimestamp == 0)
      return;
    if (!JumpButtonTiming.UsesAButton(JumpButtonTiming.Controller(rig)))
      return;
    while (_jumpButtons.TryConsume(_current.TargetTimestamp, out var edge)) {
#if DEBUG
      if (!edge.IsInitial && edge.Pressed)
        _superJumpDiagnostics?.ObserveFixedJumpPress(edge.Timestamp);
#endif
      if (edge.IsInitial || edge.Pressed)
        continue;
#if DEBUG
      DebugJumpReleased(edge.Timestamp);
      _superJumpDiagnostics?.ObserveJumpRelease(
          rig, Stopwatch.GetTimestamp(), edge.Timestamp
      );
#endif
      _deliveringQueuedJump = true;
      try {
        rig.Jump();
      } finally {
        _deliveringQueuedJump = false;
      }
    }
    _current.FixedJumpButtonHeld = _jumpButtons.Held;
  }

  private void OverrideJumpCharge(ControllerRig rig, ref bool chargeInput) {
    if (!IsActive || !_current.Attempted || _current.TargetTimestamp == 0 ||
        !rig)
      return;
    if (!JumpButtonTiming.UsesAButton(JumpButtonTiming.Controller(rig)))
      return;
    chargeInput = _current.FixedJumpButtonHeld;
  }

  private void BeforeController(RigController controller) {
    var rig = _currentSteamRig;
    if (!_enabled || !rig || !controller)
      return;
    RefreshControllerIndex(rig, controller);
    if (_current.Available && !_current.HeadApplied)
      ApplyHead(rig);
  }

  [HarmonyPatch(typeof(Camera), "FireOnPreCull")]
  private static class HeadwearPreCull {
    [HarmonyPrefix]
    private static void Prefix(Camera __0) {
      if (_instance != null && _instance.IsActive)
        _instance._headwear.BeforeRender(__0);
    }
  }

  [HarmonyPatch(typeof(Camera), "FireOnPostRender")]
  private static class HeadwearPostRender {
    [HarmonyPrefix]
    private static void Prefix(Camera __0) =>
        _instance?._headwear.AfterRender(__0);
  }

  private void RefreshControllerIndex(
      SteamControllerRig rig, RigController controller
  ) {
    var role = (ETrackedControllerRole)controller.handedness;
    if (role != ETrackedControllerRole.LeftHand &&
        role != ETrackedControllerRole.RightHand)
      return;
    var system = _system ?? OpenVR.System;
    if (system == null)
      return;
    // The game resolves the role only when deviceIndex is invalid. A reconnect
    // can leave the old device connected but reporting an unrelated pose.
    var index = system.GetTrackedDeviceIndexForControllerRole(role);
    var poses = rig.poses;
    if (poses == null)
      return;
    if (index < OpenVR.k_unMaxTrackedDeviceCount && index >= poses.Length) {
      // SteamControllerRig requests only ten entries. Keep every pose the
      // game sampled (including its predicted HMD) and fill the missing tail.
      if (_extendedPoses == null)
        _extendedPoses = new Il2CppStructArray<TrackedDevicePose_t>(
            OpenVR.k_unMaxTrackedDeviceCount
        );
      system.GetDeviceToAbsoluteTrackingPose(
          ETrackingUniverseOrigin.TrackingUniverseStanding,
          0.014f + Time.fixedDeltaTime * 2f, _extendedPoses
      );
      for (var i = 0; i < poses.Length; ++i)
        _extendedPoses[i] = poses[i];
      rig.poses = _extendedPoses;
    }
    if (controller.deviceIndex != index) {
#if DEBUG
      MelonLogger.Msg(
          $"SteamVR {role} device changed from {controller.deviceIndex} to {index}."
      );
#endif
      controller.deviceIndex = index;
    }
  }

  private void ApplyHead(SteamControllerRig rig) {
    if (!_current.Available || !rig)
      return;
    var poses = rig.poses;
    var hmd = rig.hmdTransform;
    var target = hmd ? hmd.parent : null;
#if DEBUG
    if (DebugApplySyntheticHead(target))
      return;
#endif
    if (poses != null && poses.Length > 0 && target && _current.Head.IsValid) {
      var live = ReadPose(poses, 0);
      if (live.IsValid) {
        var predicted = target.localPosition;
        ApplyCalibratedPosition(live, _current.Head, predicted, out var position);
        _headwear.RecordOffset(target.parent, predicted - position);
        target.localPosition = position;
        _current.HeadApplied = true;
#if DEBUG
        DebugHeadApplied(position, target.localRotation);
#endif
      }
    }
  }

  private void FinishFixedTick() {
#if DEBUG
    if (_current.Attempted)
      DebugFinishFixedTick();
#endif
    ClearFixedTick();
  }

  private void ClearFixedTick() {
    _current.Available = false;
    _currentSteamRig = null;
  }

  internal static void ApplyCalibratedPosition(
      TrackedPoseValue live, TrackedPoseValue historical,
      Vector3 liveOutputPosition, out Vector3 position
  ) {
    position =
        liveOutputPosition +
        new Vector3(
            historical.X - live.X, historical.Y - live.Y, live.Z - historical.Z
        );
  }

  private static TrackedPoseValue
  ReadPose(Il2CppStructArray<TrackedDevicePose_t> poses, int deviceIndex) {
    if (poses == null || deviceIndex < 0 || deviceIndex >= poses.Length)
      return new TrackedPoseValue();
    var pose = poses[deviceIndex];
    var matrix = pose.mDeviceToAbsoluteTracking;
    var result = new TrackedPoseValue {
      X = matrix.m3,
      Y = matrix.m7,
      Z = matrix.m11,
      IsValid = pose.bPoseIsValid,
    };
#if DEBUG
    DebugReadRotation(
        ref result, matrix, pose.bDeviceIsConnected, (int)pose.eTrackingResult
    );
#endif
    return result;
  }

  [HarmonyPatch(
      typeof(SteamControllerRig), nameof(SteamControllerRig.OnFixedUpdate)
  )]
  private static class SteamControllerRig_OnFixedUpdate_Patch {
    [HarmonyPrefix]
    private static bool Prefix(SteamControllerRig __instance) {
      var instance = _instance;
      if (instance == null)
        return true;
      instance.PrepareFixedTick(__instance);
      instance.DeliverSlowMotionEvents(__instance);
      instance.DeliverQueuedJump(__instance);
#if DEBUG
      if (instance.DebugRunSyntheticFixedTick())
        return false;
#endif
      return true;
    }

    [HarmonyPostfix]
    private static void Postfix() {
#if DEBUG
      if (_instance != null && _instance.DebugSkipFixedPostfix())
        return;
#endif
      _instance?.FinishFixedTick();
    }
    [HarmonyFinalizer]
    private static Exception Finalizer(Exception __exception) {
      _instance?.ClearFixedTick();
      return __exception;
    }
  }

  [HarmonyPatch(typeof(ControllerRig), nameof(ControllerRig.OnEarlyUpdate))]
  private static class ControllerRig_OnEarlyUpdate_Patch {
    [HarmonyPrefix]
    private static void Prefix(ControllerRig __instance
    ) => _instance?.BeginControllerEarlyUpdate(__instance);

    [HarmonyPostfix]
    private static void Postfix(ControllerRig __instance
    ) => _instance?.EndControllerEarlyUpdate(__instance);

    [HarmonyFinalizer]
    private static Exception Finalizer(Exception __exception) {
      if (_instance != null)
        _instance._suppressLiveSlowMotion = false;
      return __exception;
    }
  }

  [HarmonyPatch(
      typeof(Control_GlobalTime), nameof(Control_GlobalTime.DECREASE_TIMESCALE)
  )]
  private static class ControlGlobalTime_DecreaseTimeScale_Patch {
    [HarmonyPrefix]
    private static bool Prefix() => _instance == null ||
        !_instance.ShouldSuppressLiveSlowMotion();
  }

  [HarmonyPatch(
      typeof(Control_GlobalTime), nameof(Control_GlobalTime.TOGGLE_TIMESCALE)
  )]
  private static class ControlGlobalTime_ToggleTimeScale_Patch {
    [HarmonyPrefix]
    private static bool Prefix() => _instance == null ||
        !_instance.ShouldSuppressLiveSlowMotion();
  }

  [HarmonyPatch(
      typeof(SteamControllerRig), nameof(SteamControllerRig.OnEarlyUpdate)
  )]
  private static class SteamControllerRig_OnEarlyUpdate_Patch {
    [HarmonyPostfix]
    private static void Postfix(SteamControllerRig __instance
    ) => _instance?.ObserveJumpButton(__instance);
  }

  [HarmonyPatch(typeof(ControllerRig), nameof(ControllerRig.JumpCharge))]
  private static class ControllerRig_JumpCharge_Patch {
    [HarmonyPrefix]
    private static void Prefix(
        ControllerRig __instance, ref bool chargeInput
    ) => _instance?.OverrideJumpCharge(__instance, ref chargeInput);
  }

  [HarmonyPatch(typeof(ControllerRig), nameof(ControllerRig.Jump))]
  private static class ControllerRig_Jump_Patch {
    [HarmonyPrefix]
    private static bool Prefix(ControllerRig __instance) => _instance == null
        || _instance.InterceptJump(__instance);
  }

  [HarmonyPatch(typeof(RigController), nameof(RigController.OnVrFixedUpdate))]
  private static class Controller_OnVrFixedUpdate_Patch {
    [HarmonyPrefix]
    private static void Prefix(RigController __instance
    ) => _instance?.BeforeController(__instance);
  }
}
