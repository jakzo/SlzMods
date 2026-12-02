namespace Sst.BoneworksFrameFix;

// Use live inputs through loading and its first unstable frames.
internal sealed class InputStartupGrace {
  private double _startedAt = double.NaN;
  private double _previousFrame = double.NaN;
  private int _fastFrames;

  public bool IsActive { get; private set; } = true;

  public void Reset() {
    IsActive = true;
    _startedAt = _previousFrame = double.NaN;
    _fastFrames = 0;
  }

  // Returns true only on the frame that enables history playback.
  public bool ObserveFrame(double now, bool loading) {
    if (loading) {
      Reset();
      return false;
    }
    if (!IsActive)
      return false;
    if (double.IsNaN(_startedAt))
      _startedAt = now;
    var elapsed = now - _previousFrame;
    _fastFrames = elapsed >= 0 && elapsed < 0.05 ? _fastFrames + 1 : 0;
    _previousFrame = now;
    if (_fastFrames < 3 && now - _startedAt < 2)
      return false;
    IsActive = false;
    return true;
  }
}
