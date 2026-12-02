using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MelonLoader;
using Valve.VR;

namespace Sst.BoneworksFrameFix;

// Main-thread control only. OpenVR polling and frame snapshots remain native,
// so neither Mono GC nor a managed mutex can suspend the sampling thread.
internal sealed class NativeInputBackend {
  [StructLayout(LayoutKind.Sequential)]
  internal struct Descriptor {
    public ulong Action, Source;
    public uint Digital, Tracked;
  }
  [StructLayout(LayoutKind.Sequential)]
  internal struct ActionSample {
    public long Timestamp;
    public uint Index;
    public int Error;
    public DigitalActionData Data;
  }
  [StructLayout(LayoutKind.Sequential)]
  internal struct ActionStats {
    public long NativeGeneration, GameGeneration, Dropped;
    public uint Enabled, Primed, Pinned, Error;
  }
  [StructLayout(LayoutKind.Sequential)]
  internal struct HeadSample {
    public long Sequence, Timestamp;
    public float X, Y, Z;
    public int Valid;
  }
  [StructLayout(LayoutKind.Sequential)]
  internal struct PoseStats {
    public long Frequency, Produced, Dropped, MaximumGap;
    public uint ThreadId, Running;
  }
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  internal delegate int PrepareActions(
      IntPtr table, [In] Descriptor[] catalog, uint count,
      [In] ulong[] skeletons, uint skeletonCount
  );
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  internal delegate int
  ActionHook(uint slot, out IntPtr cell, out IntPtr replacement);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  internal delegate void EnableActions(int enabled);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  private delegate
      uint ReadActions(IntPtr samples, uint count, out ActionStats stats);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  internal delegate int StartRecorder(IntPtr pose, int rate);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  internal delegate int StopRecorder();
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  private delegate
      uint ReadHeads(IntPtr samples, uint count, out PoseStats stats);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  internal delegate int ReleaseActions();
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  internal delegate int TrackAction(uint index, int enabled);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  internal delegate void ClearTrackedActions();
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  private delegate void Clock(out long counter, out long frequency);
  [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
  private static extern IntPtr LoadLibrary(string path);
  [DllImport("kernel32", SetLastError = true)]
  private static extern IntPtr GetProcAddress(IntPtr module, string name);
  [DllImport("openvr_api", CallingConvention = CallingConvention.Cdecl)]
  private static extern IntPtr
  VR_GetGenericInterface(string version, ref int error);

  private static NativeInputBackend _instance;
  public static NativeInputBackend Instance => _instance ??=
      new NativeInputBackend();
  private readonly IntPtr _module;
  private readonly long _nativeFrequency;
  private readonly double _clockOffset;
  public readonly PrepareActions Prepare;
  public readonly ActionHook Hook;
  public readonly EnableActions Enable;
  private readonly ReadActions _read;
  public readonly StartRecorder Start;
  public readonly StopRecorder Stop;
  private readonly ReadHeads _readHead;
  public readonly ReleaseActions Release;
  public readonly TrackAction Track;
  public readonly ClearTrackedActions ClearTracked;

  private NativeInputBackend() {
    if (IntPtr.Size != 8 || OpenVR.IVRInput_Version != "IVRInput_006" ||
        Marshal.SizeOf<ActionSample>() != 40 ||
        Marshal.SizeOf<HeadSample>() != 32)
      throw new NotSupportedException("Unverified native input ABI.");
    using var stream =
        typeof(NativeInputBackend)
            .Assembly.GetManifestResourceStream("FrameFix.Input.dll");
    if (stream == null)
      throw new InvalidOperationException(
          "Native input backend is missing from the mod."
      );
    var bytes = new byte[checked((int)stream.Length)];
    var offset = 0;
    while (offset < bytes.Length) {
      var count = stream.Read(bytes, offset, bytes.Length - offset);
      if (count == 0)
        throw new EndOfStreamException();
      offset += count;
    }
    using var hash = SHA256.Create();
    var version =
        BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "");
    var directory = Path.Combine(
        MelonUtils.UserDataDirectory, "BoneworksFrameFix", "native", version
    );
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "FrameFix.Input.dll");
    if (!File.Exists(path))
      File.WriteAllBytes(path, bytes);
    _module = LoadLibrary(path);
    if (_module == IntPtr.Zero)
      throw new InvalidOperationException(
          "Native input load failed: " + Marshal.GetLastWin32Error()
      );
    Prepare = Function<PrepareActions>("FrameFixPrepareActions");
    Hook = Function<ActionHook>("FrameFixActionHook");
    Enable = Function<EnableActions>("FrameFixEnableActions");
    _read = Function<ReadActions>("FrameFixReadActionSamples");
    Start = Function<StartRecorder>("FrameFixStartPoseRecorder");
    Stop = Function<StopRecorder>("FrameFixStopPoseRecorder");
    _readHead = Function<ReadHeads>("FrameFixReadHeadSamples");
    Release = Function<ReleaseActions>("FrameFixReleaseActions");
    Track = Function<TrackAction>("FrameFixTrackAction");
    ClearTracked = Function<ClearTrackedActions>("FrameFixClearTrackedActions");
    var clock = Function<Clock>("FrameFixClock");
    // Select the narrowest of several P/Invoke brackets to bound epoch error.
    var best = long.MaxValue;
    for (var i = 0; i < 8; i++) {
      var before = Stopwatch.GetTimestamp();
      clock(out var native, out var frequency);
      var after = Stopwatch.GetTimestamp();
      if (frequency <= 0)
        throw new InvalidOperationException("Invalid native input clock.");
      if (after - before >= best)
        continue;
      best = after - before;
      _nativeFrequency = frequency;
      _clockOffset = before + (after - before) / 2.0 -
          native * (double)Stopwatch.Frequency / frequency;
    }
    // Module remains loaded for the process lifetime. Detours can never point
    // at an unloaded DLL, including when a worker cannot stop within the
    // deadline.
  }
  private T Function<T>(string name) {
    var pointer = GetProcAddress(_module, name);
    if (pointer == IntPtr.Zero)
      throw new MissingMethodException(name);
    return (T)(object)Marshal.GetDelegateForFunctionPointer(pointer, typeof(T));
  }
  public static IntPtr Interface(string version) {
    var error = 0;
    var table = VR_GetGenericInterface("FnTable:" + version, ref error);
    if (error != 0 || table == IntPtr.Zero)
      throw new InvalidOperationException(
          "Game OpenVR interface unavailable: " + error
      );
    return table;
  }
  public long Timestamp(long native) => (long)Math.Round(
      native * (double)Stopwatch.Frequency / _nativeFrequency + _clockOffset
  );
  public unsafe
      uint Read(ActionSample[] samples, uint count, out ActionStats stats) {
    if (count > samples.Length)
      throw new ArgumentOutOfRangeException(nameof(count));
    fixed(ActionSample *pointer = samples) return _read(
        (IntPtr)pointer, count, out stats
    );
  }
  public unsafe
      uint ReadHead(HeadSample[] samples, uint count, out PoseStats stats) {
    if (count > samples.Length)
      throw new ArgumentOutOfRangeException(nameof(count));
    fixed(HeadSample *pointer = samples) return _readHead(
        (IntPtr)pointer, count, out stats
    );
  }
}
