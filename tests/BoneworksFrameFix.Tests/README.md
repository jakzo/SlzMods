# BoneworksFrameFix pose-history tests

Run the deterministic pose math and concurrent-buffer tests with:

```powershell
dotnet run --project tests/BoneworksFrameFix.Tests/BoneworksFrameFix.Tests.csproj -c Debug
```

Button regressions exercise the production game-frame cursor, bounded action
journal and physics replay together. They cover worker-only taps/double-clicks,
event dating, stale/invalid coverage, initial held inputs, scene reset, late
events, queue limits and duplicate suppression when falling back to the game's
action cache. They do not replace headset tests of actual bindings and capture.

The superseded physical-button helper and shared-memory transport were removed.
The action reader uses the existing pose worker and the same managed clock.

Pass a generated profile directory to check both CSV schemas, row counts,
strict timestamp ordering, sampler rate, OpenVR query errors, p95 query time,
and HTML links:

```powershell
dotnet run --project tests/BoneworksFrameFix.Tests/BoneworksFrameFix.Tests.csproj -c Debug -- "C:\path\to\profile"
```
# Cutscene skip coverage

`CutsceneSkipTests` executes the production Harmony prefix against engine boundary
doubles for both cutscene indices. It checks counter initialization after Start,
the early softlock with and without an active playlist, rejection of later
recovery, the video-playback requirement even with an idle loader, and native
Stop behavior once both gates pass. Disabled settings and other scenes remain
untouched. This does not measure
real game timing or execute the native asynchronous loader.
