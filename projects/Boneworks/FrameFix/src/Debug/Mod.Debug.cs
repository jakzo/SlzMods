using System;
using System.Diagnostics;
using System.Linq;
using MelonLoader;
using StressLevelZero.Rig;
using UnityEngine;

namespace Sst.BoneworksFrameFix;

public partial class Mod {
  private PerformanceCapture _capture;
  private SuperJumpDiagnostics _superJumpDiagnostics;
  private FixedPoseSmoothnessTest _poseSmoothnessTest;
  private MelonPreferences_Entry<string> _profilingMode,
      _il2CppDumperScriptPath;
  private MelonPreferences_Entry<float> _maximumCaptureSeconds,
      _autoProfileMainMenuSeconds;
  private MelonPreferences_Entry<bool> _enableCpuSampling,
      _enableCompletionWaits, _enableGraphics, _enableUnityBinaryProfiler,
      _enableMonoGcEvents, _enableTargetedDiagnostics, _enablePoseHistory,
      _showIndicator, _autoProfileMainMenu, _enableSuperJumpDiagnostics;
  private BaseController _rightController;
  private bool _wasThumbstickDown;
  private float _nextControllerSearchAt;
  private float _autoStartAt = -1f, _autoStopAt = -1f,
                _poseSmoothnessStartAt = -1f;
  private GameObject _vrIndicator;
  private Material _vrIndicatorMaterial;
  private GUIStyle _indicatorStyle;
  private GUIContent _indicatorContent;
  private readonly Rect _indicatorRect = new Rect(20f, 20f, 420f, 44f);

  private void DebugBeforeInitialize() {
    if (Environment.GetCommandLineArgs().Any(
            argument => string.Equals(
                argument, "--bw-fixed-pose-smoothness-test",
                StringComparison.OrdinalIgnoreCase
            )
        ))
      _poseSmoothnessTest = new FixedPoseSmoothnessTest();
  }

  private void DebugInitialize(MelonPreferences_Category preferences) {
    _profilingMode = preferences.CreateEntry(
        "ProfilingMode", "Basic", "Profiling mode",
        "MetricsOnly records frame timings. Basic samples the main thread. Detailed also samples worker stacks and native waits."
    );
    _maximumCaptureSeconds = preferences.CreateEntry(
        "MaximumCaptureSeconds", 180f, "Maximum capture duration"
    );
    _enableCpuSampling = preferences.CreateEntry(
        "EnableCpuSampling", true, "Enable statistical CPU sampling"
    );
    _enableCompletionWaits = preferences.CreateEntry(
        "EnableCompletionWaitInstrumentation", true,
        "Instrument Unity completion waits"
    );
    _enableGraphics = preferences.CreateEntry(
        "EnableGraphicsInstrumentation", true,
        "Instrument graphics pending work and GPU engines"
    );
    _enableUnityBinaryProfiler = preferences.CreateEntry(
        "EnableUnityBinaryProfiler", false, "Enable Unity's binary profiler"
    );
    _enableMonoGcEvents = preferences.CreateEntry(
        "EnableMonoGcEvents", true, "Record Mono GC lifecycle events"
    );
    _enableTargetedDiagnostics = preferences.CreateEntry(
        "EnableTargetedDiagnostics", true,
        "Record collider and exception diagnostics"
    );
    _enablePoseHistory = preferences.CreateEntry(
        "EnablePoseHistoryRecorder", true, "Record OpenVR pose history"
    );
    _showIndicator = preferences.CreateEntry(
        "ShowProfilingIndicator", true, "Show the profiling indicator"
    );
    _autoProfileMainMenu = preferences.CreateEntry(
        "AutoProfileMainMenu", false, "Automatically profile the main menu"
    );
    _autoProfileMainMenuSeconds = preferences.CreateEntry(
        "AutoProfileMainMenuSeconds", 5f, "Main-menu capture duration"
    );
    _il2CppDumperScriptPath = preferences.CreateEntry(
        "Il2CppDumperScriptPath", string.Empty,
        "Optional IL2CppDumper script.json path"
    );
    _enableSuperJumpDiagnostics = preferences.CreateEntry(
        "EnableSuperJumpDiagnostics", true, "Record super-jump input timing",
        "Right-stick click starts or stops jump recording. Disable this to toggle the profiler instead."
    );
    _superJumpDiagnostics =
        new SuperJumpDiagnostics(_enableSuperJumpDiagnostics.Value);
    DebugConfigurePoseHistory();
    _indicatorStyle = new GUIStyle {
      alignment = TextAnchor.MiddleCenter,
      fontSize = 18,
      fontStyle = FontStyle.Bold,
    };
    _indicatorStyle.normal.textColor = Color.white;
    _indicatorStyle.normal.background = Texture2D.whiteTexture;
    _indicatorContent = new GUIContent("PROFILING ACTIVE");
    NativeMethodCatalog.BeginBuild(_il2CppDumperScriptPath.Value);
    PlayerLoopPhaseProfiler.Install();
    GraphicsProfiler.Initialize();
    _capture = new PerformanceCapture(CpuSampler.GetCurrentNativeThreadId());
    MelonLogger.Msg(
        "Debug tools ready. Right-stick click toggles jump recording; disable jump diagnostics to toggle the profiler."
    );
  }

  private void DebugConfigurePoseHistory() {
    if (_poseSmoothnessTest != null)
      _fixedUpdatePoseHistory.SetSmoothnessTest(_poseSmoothnessTest);
    if (_superJumpDiagnostics != null)
      _fixedUpdatePoseHistory.SetSuperJumpDiagnostics(_superJumpDiagnostics);
  }

  private void DebugSceneInitialized(int buildIndex, string sceneName) {
    HideVrIndicator(true);
    _rightController = null;
    _nextControllerSearchAt = 0f;
    _wasThumbstickDown = false;
    _superJumpDiagnostics.ResetScene(sceneName);
    _autoStartAt = _autoStopAt = _poseSmoothnessStartAt = -1f;
    if (string.Equals(
            sceneName, "scene_mainMenu", StringComparison.OrdinalIgnoreCase
        )) {
      if (_autoProfileMainMenu.Value)
        _autoStartAt = Time.realtimeSinceStartup + 2f;
      if (_poseSmoothnessTest != null)
        _poseSmoothnessStartAt = Time.realtimeSinceStartup + 2f;
    }
    if (_capture.IsActive || _superJumpDiagnostics.IsRecording)
      ShowVrIndicator();
  }

  private void DebugFixedUpdate() {
    if (!_capture.IsActive)
      return;
    var started = Stopwatch.GetTimestamp();
    try {
      _capture.NoteFixedUpdate();
    } finally {
      ProfilerSelfMetrics.AddFixedUpdate(started);
    }
  }

  private void DebugUpdate() {
    var started = Stopwatch.GetTimestamp();
    var wasCapturing = _capture.IsActive;
    try {
      UpdateRuntime();
      HandlePoseSmoothnessTest();
      HandleThumbstick();
      var now = Time.realtimeSinceStartup;
      if (_autoStartAt >= 0f && now >= _autoStartAt) {
        _autoStartAt = -1f;
        StartProfiling();
        _autoStopAt = now + Math.Max(1f, _autoProfileMainMenuSeconds.Value);
      }
      if (_autoStopAt >= 0f && now >= _autoStopAt) {
        _autoStopAt = -1f;
        StopProfiling();
      }
    } finally {
      if (wasCapturing || _capture.IsActive)
        ProfilerSelfMetrics.AddUpdate(started);
    }
  }

  private void HandlePoseSmoothnessTest() {
    if (_poseSmoothnessTest == null)
      return;
    if (_poseSmoothnessStartAt >= 0f &&
        Time.realtimeSinceStartup >= _poseSmoothnessStartAt) {
      _poseSmoothnessStartAt = -1f;
      _fixedUpdatePoseHistory.ResetScene();
      _poseSmoothnessTest.Start();
    }
    if (!_poseSmoothnessTest.IsActive)
      return;
    _poseSmoothnessTest.Update();
    if (!_poseSmoothnessTest.IsComplete)
      return;
    _poseSmoothnessTest.CompleteAndWrite();
    Application.Quit();
  }

  private void DebugBeforeQuit() => StopProfiling();

  private void DebugAfterQuit() {
    InputReplayCapture.Stop();
    _superJumpDiagnostics?.Shutdown();
    HideVrIndicator(true);
    GraphicsProfiler.Shutdown();
  }

  public override void OnGUI() {
    var profiling = _capture.IsActive;
    if (!profiling && !_superJumpDiagnostics.IsRecording)
      return;
    var started = Stopwatch.GetTimestamp();
    var heapBefore = profiling ? MonoGcProfiler.UsedSize : 0;
    var eventType =
        Event.current == null ? EventType.Ignore : Event.current.type;
    try {
      if (profiling && !_capture.Options.ShowIndicator ||
          eventType != EventType.Repaint)
        return;
      var previousColor = GUI.color;
      GUI.color = new Color(0.75f, 0.05f, 0.05f, 0.92f);
      GUI.Box(_indicatorRect, _indicatorContent, _indicatorStyle);
      GUI.color = previousColor;
    } finally {
      if (profiling)
        ProfilerSelfMetrics.AddGui(
            started, heapBefore, MonoGcProfiler.UsedSize, eventType
        );
    }
  }

  internal static void OnProfilerFrameBoundary() {
    if (Instance?._capture == null || !Instance._capture.IsActive)
      return;
    if (Instance._capture.CaptureFrame())
      return;
    MelonLogger.Warning("Profiler buffer or duration limit reached.");
    StopProfiling();
  }

  private bool TryAcquireRightController() {
    var now = Time.realtimeSinceStartup;
    if (now < _nextControllerSearchAt)
      return false;
    _nextControllerSearchAt = now + 0.5f;
    var rig = UnityEngine.Object.FindObjectOfType<RigManager>();
    if (rig && rig.ControllerRig)
      _rightController = rig.ControllerRig.rightController;
    if (!_rightController)
      _rightController =
          UnityEngine.Object.FindObjectsOfType<BaseController>().FirstOrDefault(
              controller => controller.name == "Controller (right)"
          );
    if (!_rightController)
      return false;
    _wasThumbstickDown = _rightController.GetThumbStick();
    return true;
  }

  private void HandleThumbstick() {
    if (!_rightController && !TryAcquireRightController())
      return;
    var isDown = _rightController.GetThumbStick();
    if (isDown && !_wasThumbstickDown) {
      if (_superJumpDiagnostics.IsEnabled) {
        if (_superJumpDiagnostics.IsRecording) {
          _superJumpDiagnostics.EndRecording();
          _indicatorContent.text = "PROFILING ACTIVE";
          HideVrIndicator();
        } else {
          _superJumpDiagnostics.BeginRecording();
          _indicatorContent.text = "SUPER-JUMP RECORDING ACTIVE";
          ShowVrIndicator();
        }
      } else
        ToggleProfiling();
    }
    _wasThumbstickDown = isDown;
  }

  private void ShowVrIndicator() {
    if (_vrIndicator ||
        !_capture.IsActive && !_superJumpDiagnostics.IsRecording ||
        _capture.IsActive && !_capture.Options.ShowIndicator &&
            !_superJumpDiagnostics.IsRecording)
      return;
    var rig = UnityEngine.Object.FindObjectOfType<RigManager>();
    var hmd = rig && rig.ControllerRig ? rig.ControllerRig.m_head : null;
    if (!hmd)
      return;
    _vrIndicator = GameObject.CreatePrimitive(PrimitiveType.Cube);
    _vrIndicator.name = "FrameFix capture indicator";
    UnityEngine.Object.Destroy(_vrIndicator.GetComponent<Collider>());
    _vrIndicator.transform.SetParent(hmd, false);
    _vrIndicator.transform.localPosition = new Vector3(0.12f, 0.08f, 0.35f);
    _vrIndicator.transform.localScale = new Vector3(0.025f, 0.025f, 0.006f);
    var renderer = _vrIndicator.GetComponent<Renderer>();
    var shader = Shader.Find("Unlit/Color");
    if (shader) {
      _vrIndicatorMaterial = new Material(shader) { color = Color.red };
      renderer.material = _vrIndicatorMaterial;
    } else
      renderer.material.color = Color.red;
    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    renderer.receiveShadows = false;
  }

  private void HideVrIndicator(bool force = false) {
    if (!force && (_capture.IsActive || _superJumpDiagnostics.IsRecording))
      return;
    if (_vrIndicator)
      UnityEngine.Object.Destroy(_vrIndicator);
    if (_vrIndicatorMaterial)
      UnityEngine.Object.Destroy(_vrIndicatorMaterial);
    _vrIndicator = null;
    _vrIndicatorMaterial = null;
  }

  private CaptureMode ReadConfiguredMode() =>
      Enum.TryParse<CaptureMode>(
          _profilingMode.Value, true, out var mode
      ) && Enum.IsDefined(typeof(CaptureMode), mode)
      ? mode
      : CaptureMode.Basic;

  private CaptureOptions CreateConfiguredOptions() => new CaptureOptions {
    Preset = "Configured",
    EnableCpuSampling = _enableCpuSampling.Value,
    EnableCompletionWaits = _enableCompletionWaits.Value,
    EnableGraphics = _enableGraphics.Value,
    EnableUnityBinaryProfiler = _enableUnityBinaryProfiler.Value,
    EnableMonoGcEvents = _enableMonoGcEvents.Value,
    EnableTargetedDiagnostics = _enableTargetedDiagnostics.Value,
    EnablePoseHistory = _enablePoseHistory.Value &&
        !_enableFixedUpdatePoseHistory.Value,
    PoseHistorySampleRate = _poseHistorySampleRate.Value,
    PoseHistoryInterpolationDelayTicks =
        _poseHistoryInterpolationDelayTicks.Value,
    ShowIndicator = _showIndicator.Value,
  };

  public static void StartProfiling() {
    var instance = Instance;
    if (instance?._capture == null || instance._capture.IsActive)
      return;
    var options = instance.CreateConfiguredOptions();
    var mode = instance.ReadConfiguredMode();
    if (mode == CaptureMode.MetricsOnly)
      options.EnableCpuSampling = false;
    instance._indicatorContent.text = "PROFILING ACTIVE";
    instance._capture.Start(
        mode, Math.Max(1f, instance._maximumCaptureSeconds.Value), options
    );
    instance._fixedUpdatePoseHistory.BeginDiagnosticRun();
    instance.ShowVrIndicator();
  }

  public static void StopProfiling() {
    var instance = Instance;
    if (instance?._capture == null || !instance._capture.IsActive)
      return;
    instance._capture.Stop();
    instance._fixedUpdatePoseHistory.EndDiagnosticRun();
    if (instance._superJumpDiagnostics.IsRecording)
      instance._indicatorContent.text = "SUPER-JUMP RECORDING ACTIVE";
    instance.HideVrIndicator();
  }

  public static void ToggleProfiling() {
    if (Instance?._capture != null && Instance._capture.IsActive)
      StopProfiling();
    else
      StartProfiling();
  }
}
