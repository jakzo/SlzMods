namespace Sst.BoneworksFrameFix;

internal sealed partial class ActionInputCoordinator {
  public long NativeGeneration {
    get {
      RefreshStats();
      return _stats.NativeGeneration;
    }
  }
  public long GameGeneration {
    get {
      RefreshStats();
      return _stats.GameGeneration;
    }
  }
  partial void OnDigitalSample(
      ActionKey key, DigitalActionData data, int error, bool worker,
      long timestamp
  ) {
    InputReplayCapture.Native(key, data, error, worker, timestamp);
  }
}
