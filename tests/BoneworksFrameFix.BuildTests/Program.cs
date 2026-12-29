using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using System.Text;
using System.Security.Cryptography;

var root = Path.GetFullPath(args.Length == 0 ? "." : args[0]);
var project = Path.Combine(root, "projects/Boneworks/FrameFix");
var source = Path.Combine(project, "src");
var checks = 0;
void Check(bool valid, string message) {
  if (!valid)
    throw new Exception(message);
  checks++;
}

Dictionary<string, (string[] Fields, string[] Methods)>
ReadAssembly(string configuration) {
  using var stream =
      File.OpenRead(Path.Combine(project, "bin", configuration, "FrameFix.dll")
      );
  using var pe = new PEReader(stream);
  var metadata = pe.GetMetadataReader();
  Check(
      metadata.GetString(metadata.GetAssemblyDefinition().Name) == "FrameFix",
      "Unexpected mod assembly name"
  );
  Check(
      !metadata.ManifestResources.Any(
          handle => metadata.GetString(metadata.GetManifestResource(handle).Name
                    ) == "FrameFix.InputCapture.exe"
      ),
      "Superseded physical-button helper is still embedded in the mod DLL"
  );
  Check(
      metadata.ManifestResources.Any(
          handle => metadata.GetString(metadata.GetManifestResource(handle).Name
                    ) == "FrameFix.Input.dll"
      ),
      "Native input backend is missing from the mod artifact"
  );
  Check(
      !metadata.MemberReferences.Any(
          handle => new[] {
            "GetControllerState", "SetActionManifestPath", "SetApplicationKey"
          }
                        .Contains(metadata.GetString(
                            metadata.GetMemberReference(handle).Name
                        ))
      ),
      "Physical-button polling or application/binding replacement leaked into the mod"
  );
  if (configuration == "Release") {
    Check(
        !pe.ReadDebugDirectory().Any(
            entry => entry.Type == DebugDirectoryEntryType.CodeView
        ),
        "Release still contains a PDB path"
    );
    Check(
        !metadata.MemberReferences.Any(
            handle =>
                metadata.GetString(metadata.GetMemberReference(handle).Name) ==
                "SpinWait"
        ),
        "Busy waiting leaked into Release"
    );
    Check(
        !metadata.MemberReferences.Any(
            handle =>
                metadata.GetString(metadata.GetMemberReference(handle).Name) ==
                "UpdateActionState"
        ),
        "Managed code must not bypass the native action refresh coordinator"
    );
    Check(
        !metadata.MemberReferences.Any(handle => {
          var member = metadata.GetMemberReference(handle);
          if (member.Parent.Kind != HandleKind.TypeReference)
            return false;
          var type =
              metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
          return metadata.GetString(type.Namespace) == "System.Threading" &&
              metadata.GetString(type.Name) == "Thread" &&
              metadata.GetString(member.Name) != "MemoryBarrier";
        }),
        "A managed sampling thread leaked into Release"
    );
    Check(
        !metadata.MemberReferences.Any(handle => {
          var member = metadata.GetMemberReference(handle);
          if (member.Parent.Kind != HandleKind.TypeReference)
            return false;
          var type =
              metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
          return metadata.GetString(type.Namespace) == "MelonLoader" &&
              metadata.GetString(type.Name) == "MelonLogger" &&
              metadata.GetString(member.Name).StartsWith("Msg");
        }),
        "Informational logging leaked into Release"
    );
  }
  string TypeName(TypeDefinitionHandle handle) {
    var type = metadata.GetTypeDefinition(handle);
    var parent = type.GetDeclaringType();
    return (parent.IsNil ? metadata.GetString(type.Namespace) + "."
                         : TypeName(parent) + "+") +
        metadata.GetString(type.Name);
  }
  return metadata.TypeDefinitions.ToDictionary(TypeName, handle => {
    var type = metadata.GetTypeDefinition(handle);
    return (
        type.GetFields()
            .Select(
                handle =>
                    metadata.GetString(metadata.GetFieldDefinition(handle).Name)
            )
            .ToArray(),
        type.GetMethods()
            .Select(
                handle =>
                    metadata.GetString(metadata.GetMethodDefinition(handle).Name
                    )
            )
            .ToArray()
    );
  });
}

var release = ReadAssembly("Release");
var debug = ReadAssembly("Debug");
Check(
    !release.Keys.Any(
        type => type.EndsWith(".DigitalFrameCursor") ||
            type.EndsWith(".AnalogFrameCursor")
    ),
    "Superseded managed frame projection leaked into Release"
);
var modSource = File.ReadAllText(Path.Combine(source, "Mod.cs"));
foreach (var field in new[] {
           "_poseHistorySampleRate", "_poseHistoryInterpolationDelayTicks",
           "_poseHistoryCatchUpSpeed", "_poseHistoryCatchUpHistorySeconds",
           "_jumpRiseSpeedThreshold", "_jumpRiseDetectionWindowSeconds",
           "_showPerformanceHud"
         }) {
  Check(
      modSource.Contains(field + " = advanced.CreateEntry("),
      field + " is outside the Advanced category"
  );
}
var names = new[] {
  "PerformanceCapture",
  "SuperJumpDiagnostics",
  "FixedPoseInputDiagnostic",
  "FixedPoseObservation",
  "ResampledFixedPoseObservation",
  "ReportWriter",
  "FixedPoseSmoothnessTest",
  "PoseMatrix3x4",
  "TimedButtonMath",
  "InputReplayCapture"
};
foreach (var name in names) {
  Check(
      !release.Keys.Any(type => type.EndsWith("." + name)),
      name + " leaked into Release"
  );
  Check(
      debug.Keys.Any(type => type.EndsWith("." + name)),
      name + " is missing from Debug"
  );
}
foreach (var name in new[] {
           "AutomatedRunoffBenchmark", "GunflyCatchUpExperiment",
           "OptimizationExperiments", "InputLifecycleProbe",
           "NativeSamplerProbe", "NativeRuntimeProbe", "NativeSnapshotProbe",
           "NativeSkeletonApi", "SlowMotionHandoffProbe", "InputTimelineProbe",
           "HeadwearProbe"
         }) {
  Check(
      !release.Keys.Concat(debug.Keys).Any(type => type.EndsWith("." + name)),
      name + " investigation code leaked into a mod build"
  );
}
Check(
    !release.Values.SelectMany(type => type.Methods)
         .Any(
             name => name.StartsWith("Debug") || name.Contains("Diagnostic") ||
                 name == "StartProfiling" || name == "StopProfiling" ||
                 name == "ToggleProfiling" || name == "get_NativeGeneration" ||
                 name == "get_GameGeneration" || name == "get_ActionCount" ||
                 name == "FirstTickAtOrAfter" || name == "CopyChronological" ||
                 name == "StateAt" || name == "ToMatrix" ||
                 name == "ApplyCalibratedPose" || name == "ToOpenVrMatrix" ||
                 name == "AfterController"
         ),
    "Diagnostic or unused method leaked into Release"
);
foreach (var field in new[] {
           "_capture", "_diagnostics", "_queryErrors", "_scheduleOverruns",
           "_appliedTicks", "_unavailableTicks", "_lastSummaryTimestamp",
           "_runtimeSettings", "_hasRuntimeSettings", "_receiversReady",
           "_hasOriginalLockSetting", "_suppressed", "_lastSelectedRate",
           "_slowMotionEdgeLock", "_pendingJumpReleaseTimestamp",
           "_jumpButtonEdges", "_slowMotionEdges"
         }) {
  Check(
      !release.Values.SelectMany(type => type.Fields).Contains(field),
      field + " leaked into Release"
  );
}
Check(
    release["Sst.BoneworksFrameFix.FixedUpdatePoseHistory+CurrentFixedPose"]
            .Fields.Length == 9,
    "Release fixed-pose state grew unexpectedly"
);
Check(
    release["Sst.BoneworksFrameFix.PoseHistorySample"].Fields.Length == 3,
    "Diagnostic pose payload leaked into Release"
);
Check(
    !release["Sst.BoneworksFrameFix.TrackedPoseValue"]
         .Fields.Any(name => name.StartsWith("Q")),
    "Unused rotations leaked into Release input history"
);
Check(
    release["Sst.BoneworksFrameFix.TrackedPoseValue"].Fields.Length == 4,
    "Release input history must store only position and validity"
);
Check(
    debug["Sst.BoneworksFrameFix.FixedUpdatePoseHistory+CurrentFixedPose"]
            .Fields.Length > 9,
    "Debug fixed-pose payload is missing"
);
foreach (var file in Directory.GetFiles(
             source, "*.cs", SearchOption.AllDirectories
         )) {
  if (Path.GetRelativePath(source, file)
          .Replace('\\', '/')
          .StartsWith("Debug/"))
    continue;
  var text = File.ReadAllText(file);
  Check(
      !text.Contains("WriteDiagnostic"),
      "Diagnostic writer outside Debug: " + file
  );
  foreach (Match block in Regex.Matches(
               text, @"#if DEBUG\s*\n([\s\S]*?)#endif"
           )) {
    Check(
        !Regex.IsMatch(
            block.Groups[1].Value, @"(?m)^\s*(private|public|internal)\s"
        ),
        "Debug implementation outside Debug: " + file
    );
  }
}
// Check source and actual DLL bytes, not just declared build exclusions.
var sharedMetadata =
    File.ReadAllText(Path.Combine(root, "common/Utilities/Metadata.cs"));
var legacyAuthor =
    Regex.Match(sharedMetadata, "AUTHOR\\s*=\\s*\"([^\"]+)\"").Groups[1].Value;
Check(
    legacyAuthor.Length > 0,
    "Could not determine the legacy author identity for the privacy check"
);
void CheckPrivacy(byte[] bytes, string label, bool publicAuthorCredit = false) {
  foreach (var text in new[] {
             Encoding.UTF8.GetString(bytes), Encoding.Unicode.GetString(bytes)
           }) {
    Check(
        publicAuthorCredit ||
            !text.Contains(legacyAuthor, StringComparison.OrdinalIgnoreCase),
        label +
            " contains a personal identity outside the public author metadata"
    );
    Check(
        !Regex.IsMatch(
            text,
            @"(?i)(?:\b[a-z]:[\\/](?:users|program files|steamlibrary)|/Users/|/Volumes/)"
        ),
        label + " contains an absolute machine path"
    );
  }
}
foreach (var file in Directory.GetFiles(
             project, "*", SearchOption.AllDirectories
         )) {
  var relative = Path.GetRelativePath(project, file).Replace('\\', '/');
  if (relative.Split('/').Any(
          part => part is "bin" or "obj" or "dist" or "native-input"
      ))
    continue;
  var bytes = File.ReadAllBytes(file);
  if (relative == "thunderstore/thunderstore.toml") {
    // The public package namespace and repository URL identify the author.
    // Continue checking descriptions, comments and all other fields.
    var manifest = Encoding.UTF8.GetString(bytes)
        .Replace($"namespace = \"{legacyAuthor}\"", "namespace = \"author\"")
        .Replace($"websiteUrl = \"https://github.com/{legacyAuthor}/",
                 "websiteUrl = \"https://github.com/author/");
    bytes = Encoding.UTF8.GetBytes(manifest);
  }
  CheckPrivacy(bytes, relative);
}
CheckPrivacy(
    File.ReadAllBytes(Path.Combine(project, "bin/Release/FrameFix.dll")),
    "Release DLL", publicAuthorCredit: true
);
CheckPrivacy(
    File.ReadAllBytes(
        Path.Combine(project, "native/bin/Release/FrameFix.Input.dll")
    ),
    "Native DLL"
);
if (args.Length > 1) {
  using var archive = ZipFile.OpenRead(args[1]);
  var expected = new[] { "Mods/FrameFix.dll", "README.md", "CHANGELOG.md" };
  Check(
      archive.Entries.Select(entry => entry.FullName)
          .OrderBy(name => name)
          .SequenceEqual(expected.OrderBy(name => name)),
      "Release ZIP contains missing or unexpected entries"
  );
  foreach (var entry in archive.Entries) {
    using var stream = entry.Open();
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    var bytes = buffer.ToArray();
    CheckPrivacy(
        bytes, entry.FullName,
        publicAuthorCredit: entry.FullName == "Mods/FrameFix.dll"
    );
    var original = Path.Combine(
        project,
        entry.FullName == "Mods/FrameFix.dll" ? "bin/Release/FrameFix.dll"
                                              : entry.FullName
    );
    Check(
        SHA256.HashData(bytes).SequenceEqual(
            SHA256.HashData(File.ReadAllBytes(original))
        ),
        "Packaged file does not match its release input: " + entry.FullName
    );
  }
}
Console.WriteLine("Passed " + checks + " Debug/Release boundary checks.");
