# Developing FrameFix

## Layout

- `src`: runtime mod code. `src/Tracking` contains input history and the native adapter.
- `src/Debug`: profiler, jump/input diagnostics and synthetic regression tools.
  The runtime files contain only conditional hooks into these implementations.
- `src/Debug/Gunfly`: reusable matrix and mod-on/off helper. It is excluded from
  both configurations of the mod and built separately by `GunflyBenchmarks.csproj`.
- `native`: production C++ sampler and action coordinator, embedded in the mod DLL.
- `dev`: native test sources, offline analysis and developer launchers. None are packaged.

Historical experiments, machine-specific recordings and one-off probes belong
outside this project. Generated output is ignored by Git.

## Requirements and builds

Use Windows x64, the .NET SDK with .NET Framework 4.7.2 reference assemblies,
Visual Studio C++ Build Tools, and a Windows 10 SDK. The mod targets MelonLoader
0.5.7 and the Steam build of BONEWORKS. Existing game and MelonLoader reference
assemblies must be available in the repository's `references` directories.

From the repository root:

```powershell
dotnet build projects/Boneworks/FrameFix/FrameFix.csproj -c Release
dotnet build projects/Boneworks/FrameFix/FrameFix.csproj -c Debug
```

Builds do not install or overwrite the running game. To opt into local copying,
pass `-p:CopyIntoGameAfterBuild=true -p:BoneworksPath="<game-directory>"`.
Release embeds the native DLL and omits diagnostic types and source-path symbols.
Debug is for development and must not be distributed as the release mod.

## Checks

```powershell
dotnet run --project tests/BoneworksFrameFix.Tests -c Release
dotnet run --project tests/BoneworksFrameFix.Tests -c Debug
dotnet run --project tests/BoneworksFrameFix.BuildTests -c Release
powershell -File projects/Boneworks/FrameFix/native/build.ps1 -Configuration Release -Test
dotnet build projects/Boneworks/FrameFix/GunflyBenchmarks.csproj -c Debug
```

Managed checks cover history interpolation, clocks, catch-up, buttons, startup
grace and preference changes. Native tests cover sampling lifecycle, game-frame
flags, intermediate pulses, analog deltas, skeletal snapshots, overflow, errors
and handoff. Build checks inspect Debug and Release boundaries and the package.
These checks complement in-game testing with connected controllers.

## Native input boundary

The unmanaged worker borrows the game's initialized OpenVR client. It samples
HMD position and the game's bound jump/slow-motion actions, using the original
action handles, sources, active sets and custom bindings. It creates no input
manifest, helper application or controller-specific physical button mapping.

Native hooks preserve game-frame digital flags, accumulated analog deltas and
skeletal snapshots while retaining intermediate button events for history.
Tracked pose APIs remain live. Main-thread code drains pinned buffers; no Unity
objects or managed callbacks are used by the production worker. A cancellable
high-resolution timer requires Windows 10 version 1803 or newer. Missed samples
are skipped rather than fabricated. Scheduling can still delay sampling.

The gameplay history stores HMD position and logical button transitions, not
hand positions or head rotation. Missing action capture falls back to the game's
rendered-frame observations, which cannot recover short taps during a stall.

## Debug diagnostics

Right-stick click toggles super-jump recording by default. Set the Debug-only
`EnableSuperJumpDiagnostics` preference to false to toggle the profiler instead.
A red indicator marks an active recording. Profiler API entry points are:

```csharp
Sst.BoneworksFrameFix.Mod.StartProfiling();
Sst.BoneworksFrameFix.Mod.StopProfiling();
Sst.BoneworksFrameFix.Mod.ToggleProfiling();
```

`MetricsOnly` captures frame and PlayerLoop timings. `Basic` samples the main
thread. `Detailed` adds stack unwinding, worker snapshots, native completion and
graphics waits, GC events and targeted collider/exception diagnostics. Optional
symbols come from the configured `Il2CppDumperScriptPath` and a matching
UnityPlayer PDB beside the game DLL. No local download path is assumed.

Reports are written to unique directories under `UserData/BoneworksFrameFix`.
`InputReplayCapture.Start()` records input/physics timing for three minutes;
`Stop()` ends it early. `StartHitches()` explicitly adds 150 ms test stalls.
No stalls or recordings run automatically. The optional main-menu profiler
preference and `--bw-fixed-pose-smoothness-test` command-line test are Debug-only.

Analyze a completed input recording with
`python projects/Boneworks/FrameFix/dev/Input/analyze-replay.py <capture-directory>`.

Use an isolated mod set when measuring performance and inspect capture overhead
before drawing conclusions. See [dev/Gunfly/README.md](dev/Gunfly/README.md) for
the matrix/comparison workflow.

## Package

```powershell
powershell -File projects/Boneworks/FrameFix/package.ps1
```

The local packager builds Release and writes `dist/BoneworksFrameFix-<version>.zip`
from an explicit allowlist: `Mods/FrameFix.dll`, `README.md` and `CHANGELOG.md`.
The native backend is already embedded. No PDBs, tests, development helpers,
references, profiles or investigation notes are included. The script does not
publish. The release workflow uses the project-local `ci.ps1` hook for build and
package actions. Other projects retain their default behavior; see
[project release hooks](../../../scripts/CI.md).

To include ZIP content/hash/privacy checks after packaging:

```powershell
dotnet run --project tests/BoneworksFrameFix.BuildTests -c Release -- . projects/Boneworks/FrameFix/dist/BoneworksFrameFix-0.1.0.zip
```

Use the current version from `AppVersion.cs` in the ZIP name.
