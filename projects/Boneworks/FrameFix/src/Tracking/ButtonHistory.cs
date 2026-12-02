using System;
using System.Collections.Generic;

namespace Sst.BoneworksFrameFix;

internal enum SampledButton : byte { Unavailable, Released, Held }

internal struct SampledButtons {
  public long Timestamp;
  public int Generation;
  public byte Updated;
  public SampledButton Jump, SlowMotion;
}

// Main-thread owned. Both timelines describe the same bound SteamVR action.
// Keep the rendered endpoint separate from newer worker observations so a whole
// between-frame pulse survives. Fall back to the game if capture loses
// coverage.
internal sealed class ButtonHistory {
  private const int Capacity = 4096;
  private readonly Timeline _samples = new Timeline();
  private readonly Timeline _live = new Timeline();
  private bool _useSamples;
  private long _lastDelivered;
  public bool Held { get; private set; }
  public long LatestTimestamp => _samples.Latest;
  private Queue<TimedButtonEdge> Pending =>
      _useSamples ? _samples.Pending : _live.Pending;

  public long NextTimestamp {
    get {
      DiscardDuplicates(Pending);
      return Pending.Count == 0 ? long.MaxValue : Pending.Peek().Timestamp;
    }
  }

  public void Reset() {
    _samples.Reset();
    _live.Reset();
    _useSamples = Held = false;
    _lastDelivered = 0;
  }

  public bool Observe(long timestamp, SampledButton state) {
    if (state == SampledButton.Unavailable) {
      _samples.Reset();
      _useSamples = false;
      return false;
    }
    if (_samples.Pending.Count == Capacity)
      Reset();
    var changed = _samples.Observe(timestamp, state);
    _useSamples = _samples.Observed;
    return changed;
  }

  public bool
  ObserveLive(long timestamp, long now, long maximumAge, SampledButton state) {
    if (_live.Pending.Count == Capacity)
      Reset();
    var changed = _live.Observe(timestamp, state);
    _useSamples = IsFresh(now, maximumAge);
    return changed;
  }

  public bool IsFresh(long now, long maximumAge) => _samples.Observed
      && now >= _samples.Latest && now - _samples.Latest <= maximumAge;

  public bool TryConsume(long timestamp, out TimedButtonEdge edge) {
    var pending = Pending;
    DiscardDuplicates(pending);
    while (pending.Count > 0 && pending.Peek().Timestamp <= timestamp) {
      edge = pending.Dequeue();
      if (edge.Timestamp <= _lastDelivered &&
          (_useSamples || edge.IsInitial || edge.Pressed == Held))
        continue;
      // A corrective fallback state must unstick an already replayed held
      // input.
      if (_lastDelivered != 0)
        edge.IsInitial = false;
      _lastDelivered = Math.Max(_lastDelivered, edge.Timestamp);
      Held = edge.Pressed;
      var other = _useSamples ? _live.Pending : _samples.Pending;
      while (other.Count > 0 && other.Peek().Timestamp <= edge.Timestamp)
        other.Dequeue();
      return true;
    }
    edge = default;
    return false;
  }

  private void DiscardDuplicates(Queue<TimedButtonEdge> pending) {
    while (_lastDelivered != 0 && pending.Count > 0 &&
           (pending.Peek().Pressed == Held ||
            _useSamples && pending.Peek().Timestamp <= _lastDelivered))
      pending.Dequeue();
  }

  private sealed class Timeline {
    public readonly Queue<TimedButtonEdge> Pending =
        new Queue<TimedButtonEdge>();
    public bool Observed, Pressed;
    public long Latest, ChangedAt;

    public void Reset() {
      Pending.Clear();
      Observed = Pressed = false;
      Latest = ChangedAt = 0;
    }

    public bool Observe(long timestamp, SampledButton state) {
      if (state == SampledButton.Unavailable || timestamp < ChangedAt)
        return false;
      var pressed = state == SampledButton.Held;
      if (timestamp <= Latest && Observed && pressed == Pressed)
        return false;
      var changed = !Observed || pressed != Pressed;
      if (changed) {
        Pending.Enqueue(new TimedButtonEdge(timestamp, pressed, !Observed));
        ChangedAt = timestamp;
      }
      Observed = true;
      Pressed = pressed;
      Latest = Math.Max(Latest, timestamp);
      return changed;
    }
  }
}
