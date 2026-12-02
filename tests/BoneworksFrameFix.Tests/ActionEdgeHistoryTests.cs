using System;
using Sst.BoneworksFrameFix;

internal static class ActionEdgeHistoryTests {
  public static void Run() {
    var history = new ActionEdgeHistory();
    var data = new DigitalActionData { Active = 1 };
    history.Observe(data, 0, 1000, 1000);
    Read(history, 1000, SampledButton.Released);
    data.State = 1; data.UpdateTime = -0.025f;
    history.Observe(data, 0, 1100, 1000);
    data.State = 0; data.UpdateTime = -0.01f;
    history.Observe(data, 0, 1200, 1000);
    // No game reads occurred between these refreshes, and bChanged was false.
    // A whole pulse must survive as two independently dated history edges.
    Read(history, 1075, SampledButton.Held);
    Read(history, 1190, SampledButton.Released);
    history.Observe(data, 0, 1300, 1000);
    Check(history.LatestTimestamp == 1300 && !history.TryRead(out _, out _), "held-state coverage advances without duplicate edges");
    data.Active = 0;
    history.Observe(data, 0, 1400, 1000);
    Read(history, 1400, SampledButton.Unavailable);
    data.Active = 1; data.State = 1; data.UpdateTime = -10;
    history.Observe(data, 0, 1500, 1000);
    Read(history, 1500, SampledButton.Held);
    history.Observe(data, 4, 1600, 1000);
    Read(history, 1600, SampledButton.Unavailable);

    history = new ActionEdgeHistory(2);
    data = new DigitalActionData { Active = 1 };
    history.Observe(data, 0, 1000, 1000);
    data.State = 1;
    history.Observe(data, 0, 1100, 1000);
    data.State = 0;
    history.Observe(data, 0, 1200, 1000);
    Check(history.TryRead(out var edge, out var lost) && lost && edge.Timestamp == 1200 && edge.State == SampledButton.Released,
        "overflow explicitly discards incomplete history and publishes a fresh baseline");
    Check(!history.TryRead(out _, out lost) && !lost, "coverage loss is reported once");
    data.State = 1; data.UpdateTime = -1;
    history.Observe(data, 0, 1300, 1000);
    Check(history.TryRead(out edge, out lost) && lost && edge.Timestamp == 1300,
        "backdated transition cannot silently reorder a button sequence");
    foreach (var offset in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0.1f }) {
      data.State = (byte)(data.State == 0 ? 1 : 0);
      data.UpdateTime = offset;
      var now = history.LatestTimestamp + 100;
      history.Observe(data, 0, now, 1000);
      Check(history.TryRead(out edge, out lost) && lost && edge.Timestamp == now,
          "invalid native dates invalidate coverage instead of fabricating historical timing");
    }

    var replay = new ButtonHistory();
    replay.Observe(1000, SampledButton.Released);
    replay.ObserveLive(1000, 1000, 50, SampledButton.Released);
    replay.Observe(1100, SampledButton.Held);
    replay.Observe(1200, SampledButton.Released);
    replay.Observe(2000, SampledButton.Released);
    // The next rendered frame is still released, with no new game-frame edge.
    replay.ObserveLive(1000, 2000, 50, SampledButton.Released);
    Check(replay.TryConsume(1050, out var baseline) && baseline.IsInitial, "bound-action baseline is not a gameplay press");
    Check(!replay.TryConsume(1099, out _), "bound action is not replayed before its timestamp");
    Check(replay.TryConsume(1100, out var press) && press.Pressed && !press.IsInitial && replay.Held,
        "intermediate fixed tick sees a worker-only press");
    Check(!replay.TryConsume(1199, out _), "held state persists until the captured release");
    Check(replay.TryConsume(1200, out var release) && !release.Pressed && !release.IsInitial && !replay.Held,
        "whole between-frame tap survives authoritative action replay");
    Check(!replay.TryConsume(2000, out _), "old rendered endpoint cannot duplicate a replayed pulse");
    replay.Observe(2050, SampledButton.Unavailable);
    replay.ObserveLive(2100, 2100, 50, SampledButton.Held);
    Check(replay.TryConsume(2100, out press) && press.Pressed,
        "unavailable native action falls back to the original game resolver");

    replay.Reset();
    replay.Observe(1000, SampledButton.Released);
    replay.Observe(1100, SampledButton.Released); // Snapshot coverage.
    replay.Observe(1090, SampledButton.Held); // Event reported late by runtime.
    replay.TryConsume(1080, out _);
    Check(replay.TryConsume(1100, out press) && press.Pressed && press.Timestamp == 1090,
        "a late-reported event retains its date despite newer unchanged coverage");
  }

  private static void Read(ActionEdgeHistory history, long timestamp, SampledButton state) {
    Check(history.TryRead(out var edge, out var lost) && !lost && edge.Timestamp == timestamp && edge.State == state,
        "expected history edge " + timestamp + " " + state);
  }
  private static void Check(bool value, string message) {
    if (!value) throw new Exception("Action history: " + message);
  }
}
