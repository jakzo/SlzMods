using System;
using Sst.BoneworksFrameFix;

internal static class ButtonReplayTests {
  public static void Run() {
    BaselineAndReset();
    SourceChangesDoNotDuplicateEdges();
    StaleCaptureFallsBack();
    BoundedHistory();
    DoubleClickAcrossStall();
    PendingVanillaToggleSurvivesHandoff();
  }

  private static void PendingVanillaToggleSurvivesHandoff() {
    var replay = new SlowMotionReplayState(1000);
    replay.AdoptPendingToggle(1250);
    Check(replay.ConsumeToggleAt(1249) == SlowMotionReplayCommand.None,
        "taking over vanilla's release timer does not toggle early");
    replay.AdoptPendingToggle(1500);
    Check(replay.PendingToggleTimestamp == 1250,
        "repeated handoff cannot postpone an existing release deadline");
    Check(replay.ConsumeToggleAt(1250) == SlowMotionReplayCommand.ToggleTimeScale,
        "vanilla's pending release survives until the first eligible replay tick");
    Check(replay.ConsumeToggleAt(1500) == SlowMotionReplayCommand.None,
        "an adopted timer toggles exactly once");
    replay.AdoptPendingToggle(1600);
    replay.Apply(new TimedButtonEdge(1550, true));
    Check(replay.PendingToggleTimestamp == 0,
        "a second press still cancels the first release, including after handoff");
    replay.AdoptPendingToggle(1000);
    Check(replay.ConsumeToggleAt(2000) == SlowMotionReplayCommand.ToggleTimeScale,
        "an overdue vanilla timer is delivered immediately rather than restarted");
  }

  private static void BaselineAndReset() {
    var history = new ButtonHistory();
    Check(!history.TryConsume(100, out _), "empty history is unavailable");
    history.Observe(10, SampledButton.Held);
    Check(history.TryConsume(10, out var edge) && edge.IsInitial && history.Held,
        "enabling while held sets a baseline without fabricating a press");
    history.Observe(20, SampledButton.Released);
    Check(!history.TryConsume(19, out _), "release is not delivered early");
    Check(history.TryConsume(20, out edge) && !edge.IsInitial && !edge.Pressed && !history.Held,
        "release is delivered at the first eligible physics tick");
    history.Observe(30, SampledButton.Held);
    history.Reset();
    Check(!history.Held && !history.TryConsume(100, out _), "scene reset drops old inputs");
    history.Observe(110, SampledButton.Released);
    Check(history.TryConsume(110, out edge) && edge.IsInitial, "new scene begins with a fresh baseline");
  }

  private static void SourceChangesDoNotDuplicateEdges() {
    var history = new ButtonHistory();
    history.Observe(100, SampledButton.Released);
    history.ObserveLive(100, 100, 50, SampledButton.Released);
    history.TryConsume(100, out _);
    history.Observe(110, SampledButton.Held);
    history.Observe(120, SampledButton.Held);
    history.ObserveLive(112, 120, 50, SampledButton.Held);
    Check(history.TryConsume(120, out var edge) && edge.Timestamp == 110 && edge.Pressed,
        "worker and game observation of one press yield one replay edge");
    history.ObserveLive(112, 300, 50, SampledButton.Held);
    Check(!history.TryConsume(300, out _), "stale-capture fallback cannot replay the same press");
    history.ObserveLive(310, 310, 50, SampledButton.Released);
    Check(history.TryConsume(310, out edge) && !edge.Pressed && !edge.IsInitial,
        "fallback release corrects an already replayed hold");
    history.Observe(320, SampledButton.Released);
    Check(!history.TryConsume(320, out _), "recovered worker baseline cannot repeat that release");
  }

  private static void StaleCaptureFallsBack() {
    var history = new ButtonHistory();
    history.Observe(100, SampledButton.Released);
    history.ObserveLive(100, 100, 50, SampledButton.Released);
    history.TryConsume(100, out _);
    history.ObserveLive(150, 250, 50, SampledButton.Held);
    Check(history.TryConsume(250, out var edge) && edge.Pressed && edge.Timestamp == 150,
        "fallback preserves the game's event date after a stall");
    history.ObserveLive(170, 260, 50, SampledButton.Released);
    Check(history.TryConsume(260, out edge) && !edge.Pressed && edge.Timestamp == 170,
        "fallback retains a later release even if its date precedes execution time");
    history.Observe(270, SampledButton.Unavailable);
    Check(!history.IsFresh(270, 50), "loss of activation invalidates native coverage");
    history.Observe(280, SampledButton.Held);
    Check(history.TryConsume(280, out edge) && edge.Pressed, "recovered held state remains usable");
  }

  private static void BoundedHistory() {
    var history = new ButtonHistory();
    for (var i = 1; i <= 5000; i++) history.Observe(i, i % 2 == 0 ? SampledButton.Held : SampledButton.Released);
    var count = 0;
    while (history.TryConsume(5000, out _)) count++;
    Check(count <= 4096 && history.Held, "paused physics cannot accumulate an unbounded queue");
  }

  private static void DoubleClickAcrossStall() {
    var journal = new ActionEdgeHistory();
    var data = new DigitalActionData { Active = 1 };
    journal.Observe(data, 0, 1000, 1000);
    data.State = 1; journal.Observe(data, 0, 1100, 1000);
    data.State = 0; journal.Observe(data, 0, 1140, 1000);
    data.State = 1; journal.Observe(data, 0, 1160, 1000);
    data.State = 0; journal.Observe(data, 0, 1180, 1000);
    journal.Observe(data, 0, 2000, 1000);
    var history = new ButtonHistory();
    while (journal.TryRead(out var sample, out var lost)) {
      Check(!lost, "short stall retains complete action coverage");
      history.Observe(sample.Timestamp, sample.State);
    }
    history.Observe(journal.LatestTimestamp, journal.State);
    history.ObserveLive(1000, 2000, 50, SampledButton.Released);
    var replay = new SlowMotionReplayState(1000);
    var presses = 0;
    for (var tick = 1000; tick <= 1400; tick += 10) {
      while (history.TryConsume(tick, out var edge)) {
        Check(edge.Timestamp <= tick, "fixed replay never runs before the sampled event");
        if (!edge.IsInitial && replay.Apply(edge) == SlowMotionReplayCommand.DecreaseTimeScale) presses++;
      }
    }
    Check(presses == 2, "two short slow-motion clicks survive a whole rendered-frame gap");
    Check(replay.PendingToggleTimestamp == 1430, "release timer uses event date rather than catch-up execution time");
    Check(replay.ConsumeToggleAt(1429) == SlowMotionReplayCommand.None &&
        replay.ConsumeToggleAt(1430) == SlowMotionReplayCommand.ToggleTimeScale, "toggle fires at its historical deadline");
  }

  private static void Check(bool valid, string message) {
    if (!valid) throw new Exception("Button replay: " + message);
  }
}
