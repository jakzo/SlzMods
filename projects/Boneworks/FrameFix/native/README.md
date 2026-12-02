# Native input backend

Embedded by FrameFix. This directory contains the production Windows x64 input
backend and its build script. Test sources are under `../dev/NativeTests`.

The backend records standing-space HMD positions on a Windows thread
that never enters Mono or IL2CPP. It borrows the game's initialized OpenVR
function pointer, uses a cancellable high-resolution timer, and publishes bounded
timestamped samples. No additional application, manifest or bindings are created.
Stop joins before releasing handles; a timeout retains resources.

The same thread polls the game's existing SteamVR actions. Native hooks serialize
action refreshes, retain normal game-frame button flags and analog deltas, and
freeze finger-animation data at the original game refresh. Tracked-pose APIs
remain live. Only selected logical button actions enter the bounded history
queue. Custom bindings and the game's complete active action sets are retained.

Managed code configures and drains the backend on the main thread. Buffer reads
use pinned pointers, avoiding Mono's automatic large-array marshalling. All
native sample dates are converted to the managed clock using measured brackets.
Disabling capture completes two game refreshes before detaching hooks. The DLL
stays loaded for the process lifetime so a timeout cannot unload executing code.

Build with `./build.ps1 -Configuration Release` on Windows with Visual Studio C++
Build Tools and the Windows SDK installed. The script discovers their locations,
builds with a static CRT. Add `-Test` to build and run both native test executables. Outputs under
`bin` are ignored. The normal mod build embeds the DLL as `FrameFix.Input.dll`.

Tests exercise worker lifecycle, timestamped publication, frame flags under
2,000 independent worker/game cadences, intermediate button pulses, analog delta
accumulation, skeletal snapshots, overflow reporting, error fallback and reset.
