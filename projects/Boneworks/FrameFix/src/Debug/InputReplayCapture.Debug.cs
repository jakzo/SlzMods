using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using MelonLoader;
using Valve.VR;

namespace Sst.BoneworksFrameFix;

// Explicit bounded integration test. Idle calls allocate nothing. No profiler,
// manifest, bindings or physical-button mappings are involved.
public static class InputReplayCapture {
  internal struct FrameRow {
    public long Observed, Target, TargetAge, MaximumAge, PendingSlowToggle;
    public int Frame, Bracket, Jump, Slow;
    public float GameTime, FixedTime, FixedDelta, Scale, RealDelta;
    public bool Loading, Grace, Available, JumpProtection, HeadValid,
        HeadApplied;
  }
  private enum Kind {
    Native,
    CapturedJump,
    CapturedSlow,
    LiveJump,
    LiveSlow,
    Fixed,
    JumpRelease,
    SlowEdge,
    SlowToggle,
    Reset,
    HitchBegin,
    HitchEnd
  }
  private struct Row {
    public Kind Kind;
    public long Observed, Event, Target;
    public ulong Action, Source;
    public int Value, Error, Frame;
    public float Offset;
  }
  private static readonly object Gate = new object();
  private static HashSet<ulong> _buttons = new HashSet<ulong>();
  private static volatile bool _active;
  private static Row[] _rows;
  private static int _count, _dropped, _session;
  private static FrameRow[] _frames;
  private static int _frameCount, _framesDropped;
  private static string _path;

  public static string Start() => Begin(false);
  internal static bool IsActive => _active;
  internal static string OutputDirectory => _path;
  public static string StartHitches() => Begin(true);
  public static string Status() => "active=" + _active + " rows=" + _count +
      " dropped=" + _dropped + " frames=" + _frameCount +
      " framesDropped=" + _framesDropped + " path=" + _path;

  private static string Begin(bool hitches) {
    if (_active)
      return Status();
    var buttons = new HashSet<ulong>();
    foreach (var action in SteamVR_Input.actionsBoolean)
      if (action.fullPath.EndsWith(
              "/AClick", StringComparison.OrdinalIgnoreCase
          ) ||
          action.fullPath.EndsWith(
              "/ApplicationClick", StringComparison.OrdinalIgnoreCase
          ))
        buttons.Add(action.handle);
    _buttons = buttons;
    _rows = new Row[65536];
    _count = _dropped = 0;
    _frames = new FrameRow[32768];
    _frameCount = _framesDropped = 0;
    _path = Path.Combine(
        Directory.GetCurrentDirectory(), "UserData", "BoneworksFrameFix",
        "input-tests", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")
    );
    Directory.CreateDirectory(_path);
    File.WriteAllText(
        Path.Combine(_path, "metadata.json"),
        "{\"stopwatchFrequency\":" + Stopwatch.Frequency +
            ",\"hitchMilliseconds\":" + (hitches ? 150 : 0) +
            ",\"utcStart\":\"" + DateTime.UtcNow.ToString("O") + "\"}"
    );
    _active = true;
    MelonCoroutines.Start(Deadline(++_session, hitches));
    return "Three-minute input replay capture active. " + _path;
  }

  private static IEnumerator Deadline(int session, bool hitches) {
    var end = Stopwatch.GetTimestamp() + 180 * Stopwatch.Frequency;
    var nextHitch = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
    while (_active && session == _session && Stopwatch.GetTimestamp() < end) {
      if (hitches && Stopwatch.GetTimestamp() >= nextHitch) {
        Add(new Row { Kind = Kind.HitchBegin });
        Thread.Sleep(150);
        Add(new Row { Kind = Kind.HitchEnd });
        nextHitch = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
      }
      yield return null;
    }
    if (_active && session == _session)
      Stop();
  }

  private static void Add(Row row) {
    if (!_active)
      return;
    lock (Gate) {
      if (!_active)
        return;
      row.Observed = Stopwatch.GetTimestamp();
      if (_count == _rows.Length) {
        _dropped++;
        return;
      }
      _rows[_count++] = row;
    }
  }
  internal static void Frame(FrameRow frame) {
    if (!_active)
      return;
    if (_frameCount == _frames.Length) {
      _framesDropped++;
      return;
    }
    _frames[_frameCount++] = frame;
  }

  internal static void Native(
      ActionKey key, DigitalActionData data, int error, bool worker,
      long timestamp
  ) {
    if (!_active || !_buttons.Contains(key.Action) ||
        error == 0 && data.Changed == 0)
      return;
    Add(new Row {
      Kind = Kind.Native,
      Event =
          timestamp + (long)Math.Round(data.UpdateTime * Stopwatch.Frequency),
      Action = key.Action, Source = key.Source, Offset = data.UpdateTime,
      Error = error,
      Value =
          data.Active | data.State << 1 | data.Changed << 2 | (worker ? 8 : 0)
    });
  }
  internal static void Captured(SampledButtons sample, bool jump, bool slow) {
    if (jump)
      Add(new Row {
        Kind = Kind.CapturedJump, Event = sample.Timestamp,
        Value = (int)sample.Jump
      });
    if (slow)
      Add(new Row {
        Kind = Kind.CapturedSlow, Event = sample.Timestamp,
        Value = (int)sample.SlowMotion
      });
  }
  internal static void
  Live(long timestamp, SampledButton state, bool jump) => Add(new Row {
    Kind = jump ? Kind.LiveJump : Kind.LiveSlow, Event = timestamp,
    Value = (int)state
  });
  internal static void Reset() => Add(new Row { Kind = Kind.Reset });
  internal static void
  Fixed(int frame, long target, bool held, bool available) => Add(new Row {
    Kind = Kind.Fixed, Frame = frame, Target = target, Value = held ? 1 : 0,
    Error = available ? 0 : 1
  });
  internal static void Jump(long timestamp, long target) => Add(new Row {
    Kind = Kind.JumpRelease, Event = timestamp, Target = target
  });
  internal static void
  Slow(long timestamp, long target, bool press) => Add(new Row {
    Kind = Kind.SlowEdge, Event = timestamp, Target = target,
    Value = press ? 2 : 1
  });
  internal static void Toggle(long timestamp, long target) => Add(new Row {
    Kind = Kind.SlowToggle, Event = timestamp, Target = target
  });

  public static string Stop() {
    if (!_active)
      return Status();
    _active = false;
    lock (Gate) {
      var csv = new StringBuilder(
          "kind,observed,event,target,action,source,value,error,frame,offset\n"
      );
      for (var i = 0; i < _count; i++) {
        var row = _rows[i];
        csv.Append(row.Kind)
            .Append(',')
            .Append(row.Observed)
            .Append(',')
            .Append(row.Event)
            .Append(',')
            .Append(row.Target)
            .Append(',')
            .Append(row.Action)
            .Append(',')
            .Append(row.Source)
            .Append(',')
            .Append(row.Value)
            .Append(',')
            .Append(row.Error)
            .Append(',')
            .Append(row.Frame)
            .Append(',')
            .Append(row.Offset.ToString("R", CultureInfo.InvariantCulture))
            .AppendLine();
      }
      File.WriteAllText(Path.Combine(_path, "inputs.csv"), csv.ToString());
      csv.Clear().AppendLine(
          "observed,frame,gameTime,fixedTime,fixedDelta,scale,realDelta,loading,grace,target,targetAge,maximumAge,bracket,available,jumpProtection,pendingSlowToggle,jumpHeld,slowHeld,headValid,headApplied"
      );
      for (var i = 0; i < _frameCount; i++) {
        var f = _frames[i];
        csv.AppendLine(FormattableString.Invariant(
            $"{f.Observed},{f.Frame},{f.GameTime:R},{f.FixedTime:R},{f.FixedDelta:R},{f.Scale:R},{f.RealDelta:R},{f.Loading},{f.Grace},{f.Target},{f.TargetAge},{f.MaximumAge},{f.Bracket},{f.Available},{f.JumpProtection},{f.PendingSlowToggle},{f.Jump},{f.Slow},{f.HeadValid},{f.HeadApplied}"
        ));
      }
      File.WriteAllText(Path.Combine(_path, "frames.csv"), csv.ToString());
      File.WriteAllText(Path.Combine(_path, "status.txt"), Status());
      _rows = null;
      _frames = null;
    }
    return Status();
  }
}
