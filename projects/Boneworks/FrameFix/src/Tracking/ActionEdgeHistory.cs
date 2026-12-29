using System;
using System.Collections.Generic;

namespace Sst.BoneworksFrameFix;

internal struct ActionButtonEdge {
  public long Timestamp;
  public SampledButton State;
}

// Caller owns synchronization. Native and game refreshes feed the same journal,
// independently of the game's frame-level bChanged projection.
internal sealed class ActionEdgeHistory {
  private readonly Queue<ActionButtonEdge> _pending =
      new Queue<ActionButtonEdge>();
  private readonly int _capacity;
  private bool _observed, _lost;
  private long _lastEdge;
  public long LatestTimestamp { get; private set; }
  public SampledButton State { get; private set; }

  public ActionEdgeHistory(int capacity = 4096) {
    if (capacity < 2)
      throw new ArgumentOutOfRangeException(nameof(capacity));
    _capacity = capacity;
  }

  public void
  Observe(DigitalActionData data, int error, long snapshot, long frequency) {
    if (frequency <= 0)
      throw new ArgumentOutOfRangeException(nameof(frequency));
    if (snapshot < LatestTimestamp)
      throw new ArgumentOutOfRangeException(nameof(snapshot));
    var state = error == 0 && data.Active != 0
        ? data.State != 0 ? SampledButton.Held : SampledButton.Released
        : SampledButton.Unavailable;
    LatestTimestamp = snapshot;
    if (_observed && State == state)
      return;
    var timestamp = snapshot;
    if (_observed && State != SampledButton.Unavailable &&
        state != SampledButton.Unavailable) {
      // A state transition can have been consumed by the other native caller.
      // fUpdateTime still dates it; bChanged is not the journal's authority.
      var offset = (double)data.UpdateTime * frequency;
      if (!double.IsNaN(offset) && !double.IsInfinity(offset) && offset <= 0 &&
          offset >= -snapshot) {
        var eventTime = snapshot + (long)Math.Round(offset);
        // A bad offset does not mean we lost a sample. Keep the observed
        // transition at snapshot time if the date would reverse the sequence
        // or tie the last edge (replay deduplicates equal timestamps).
        if (eventTime > _lastEdge)
          timestamp = eventTime;
      }
    }
    if (_pending.Count == _capacity)
      LoseCoverage();
    _pending.Enqueue(
        new ActionButtonEdge { Timestamp = timestamp, State = state }
    );
    _lastEdge = timestamp;
    State = state;
    _observed = true;
  }

  public void LoseCoverage() {
    _pending.Clear();
    _lost = true;
  }

  public bool TryRead(out ActionButtonEdge edge, out bool lost) {
    lost = _lost;
    _lost = false;
    if (_pending.Count == 0) {
      edge = default;
      return false;
    }
    edge = _pending.Dequeue();
    return true;
  }
}
