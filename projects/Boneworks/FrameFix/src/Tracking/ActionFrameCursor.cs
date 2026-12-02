using System;
using System.Runtime.InteropServices;

namespace Sst.BoneworksFrameFix;

internal struct ActionKey : IEquatable<ActionKey> {
  public ulong Action, Source;
  public bool Equals(ActionKey other) => Action == other.Action
      && Source == other.Source;
  public override bool Equals(object value) => value is ActionKey other &&
      Equals(other);
  public override int
  GetHashCode() => Action.GetHashCode() ^ Source.GetHashCode();
}

// Blittable Windows OpenVR action data. No Unity objects cross the sampler
// boundary.
[StructLayout(LayoutKind.Sequential)]
internal struct DigitalActionData {
  public byte Active;
  public ulong Origin;
  public byte State, Changed;
  public float UpdateTime;
}

[StructLayout(LayoutKind.Sequential)]
internal struct AnalogActionData {
  public byte Active;
  public ulong Origin;
  public float X, Y, Z, DeltaX, DeltaY, DeltaZ, UpdateTime;
}
