# Project release hooks

The C# release job calls `ci-project.ps1` for its build and GitHub package steps.
Projects may provide a root-level `ci.ps1` accepting:

- `-Action Build -Configuration Release`: build the project's release artifacts.
- `-Action Package -Configuration Release`: package the existing build into one
  or more ZIPs directly under the project's `dist` directory.

A hook owns both actions. Errors stop the job; they do not fall back to the
default build. Hooks must not publish, commit or change repository versions.
The existing workflow handles publishing, version bumps and release commits.

Without a hook, the dispatcher retains the existing solution-wide NuGet restore
and build, then the multi-loader GitHub packager. Thunderstore publishing still
uses its existing project configuration and publisher. Nightly builds continue
to use the solution and each project's MSBuild targets.

FrameFix's hook builds its C# project, whose MSBuild target compiles and embeds
the native backend. Its package action invokes its allowlisted `package.ps1`.

Run the hook and fallback integration tests on Windows with Node.js, PowerShell
and the existing `dotnet-script` tool installed:

```powershell
node --test tests/ReleaseCi.test.mjs
```
