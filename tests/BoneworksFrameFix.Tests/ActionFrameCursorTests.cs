using System;
using System.Runtime.InteropServices;
using Sst.BoneworksFrameFix;

// Frame projection behavior is tested against the native DLL in test_actions.cpp.
// These checks cover the managed side of that binary interface.
internal static class ActionFrameCursorTests {
  public static void Run() {
    Check(Marshal.SizeOf<DigitalActionData>() == 24, "digital native ABI");
    Check(Marshal.OffsetOf<DigitalActionData>(nameof(DigitalActionData.Origin)).ToInt32() == 8, "digital origin offset");
    Check(Marshal.OffsetOf<DigitalActionData>(nameof(DigitalActionData.UpdateTime)).ToInt32() == 20, "digital time offset");
    Check(Marshal.SizeOf<AnalogActionData>() == 48, "analog native ABI");
    Check(Marshal.OffsetOf<AnalogActionData>(nameof(AnalogActionData.DeltaX)).ToInt32() == 28, "analog delta offset");
  }
  private static void Check(bool valid, string message) {
    if (!valid) throw new Exception("Action ABI: " + message);
  }
}
