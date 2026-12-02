import assert from "node:assert/strict";
import {spawnSync} from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import test from "node:test";
import {fileURLToPath} from "node:url";

const repository =
    path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const dispatcher = path.join(repository, "scripts/ci-project.ps1");
const windows = {
  skip : process.platform !== "win32"
};

test(
    "default repository root resolves during script execution", windows,
    () => {
      const result = spawnSync(
          "powershell.exe",
          [
            "-NoProfile", "-File", dispatcher, "-Game", "Boneworks", "-Project",
            "MissingCiFixtureProject", "-Action", "Build"
          ],
          {encoding : "utf8", timeout : 60000}
      );
      assert.notEqual(result.status, 0);
      assert.match(
          result.stderr, /Project not found: Boneworks\/MissingCiFixtureProject/
      );
    }
);

function fixture(t) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "framefix-ci-"));
  const project = path.join(root, "projects/Boneworks/Example");
  fs.mkdirSync(project, {recursive : true});
  t.after(() => {
    const resolved = fs.realpathSync(root);
    const temporaryRoot = fs.realpathSync(os.tmpdir()) + path.sep;
    assert.ok(resolved.startsWith(temporaryRoot));
    assert.ok(path.basename(resolved).startsWith("framefix-ci-"));
    fs.rmSync(resolved, {recursive : true, force : true});
  });
  return {root, project};
}

function invoke(root, action, extra = [], env = {}) {
  return spawnSync(
      "powershell.exe",
      [
        "-NoProfile",
        "-ExecutionPolicy",
        "Bypass",
        "-File",
        dispatcher,
        "-RepositoryRoot",
        root,
        "-Game",
        "Boneworks",
        "-Project",
        "Example",
        "-Action",
        action,
        ...extra,
      ],
      {encoding : "utf8", env : {...process.env, ...env}, timeout : 60000}
  );
}

test("project hook receives build action and configuration", windows, (t) => {
  const {root, project} = fixture(t);
  fs.writeFileSync(path.join(project, "ci.ps1"), `param($Action,$Configuration)
Set-Content (Join-Path $PSScriptRoot 'called.txt') "$Action/$Configuration"
`);
  const result = invoke(root, "Build", [ "-Configuration", "Debug" ]);
  assert.equal(result.status, 0, result.stderr);
  assert.equal(
      fs.readFileSync(path.join(project, "called.txt"), "utf8").trim(),
      "Build/Debug"
  );
});

test("custom package hook owns artifact creation", windows, (t) => {
  const {root, project} = fixture(t);
  fs.writeFileSync(path.join(project, "ci.ps1"), `param($Action,$Configuration)
if ($Action -ne 'Package' -or $Configuration -ne 'Release') { throw 'Wrong arguments' }
New-Item -ItemType Directory (Join-Path $PSScriptRoot 'dist') | Out-Null
Set-Content (Join-Path $PSScriptRoot 'dist/custom.zip') 'fixture'
`);
  const result = invoke(root, "Package");
  assert.equal(result.status, 0, result.stderr);
  assert.ok(fs.existsSync(path.join(project, "dist/custom.zip")));
});

test("hook failures never fall through to legacy commands", windows, (t) => {
  const {root, project} = fixture(t);
  fs.writeFileSync(
      path.join(project, "ci.ps1"),
      "param($Action,$Configuration)\nthrow 'hook failed deliberately'\n"
  );
  const result = invoke(root, "Build");
  assert.notEqual(result.status, 0);
  assert.match(result.stderr, /hook failed deliberately/);
});

test("packaging requires an artifact and rejects Debug", windows, (t) => {
  const {root, project} = fixture(t);
  fs.writeFileSync(
      path.join(project, "ci.ps1"), "param($Action,$Configuration)\n"
  );
  assert.notEqual(invoke(root, "Package").status, 0);
  const debug = invoke(root, "Package", [ "-Configuration", "Debug" ]);
  assert.notEqual(debug.status, 0);
  assert.match(debug.stderr, /Only Release builds/);
});

test("legacy build retains solution restore/build behavior", windows, (t) => {
  const {root} = fixture(t);
  const bin = path.join(root, "commands");
  const log = path.join(root, "commands.txt");
  fs.mkdirSync(bin);
  for (const name of ["nuget", "dotnet"])
    fs.writeFileSync(
        path.join(bin, `${name}.cmd`),
        `@echo off\r\necho ${name} %*>> "%CI_COMMAND_LOG%"\r\nexit /b 0\r\n`
    );
  const result = invoke(root, "Build", [], {
    PATH : bin + path.delimiter + process.env.PATH,
    CI_COMMAND_LOG : log,
  });
  assert.equal(result.status, 0, result.stderr);
  assert.deepEqual(fs.readFileSync(log, "utf8").trim().split(/\r?\n/), [
    "nuget restore",
    "dotnet build --configuration Release",
  ]);
});

test(
    "legacy multi-loader package still uses the existing packager", windows,
    (t) => {
      const {root, project} = fixture(t);
      fs.mkdirSync(path.join(root, "scripts"));
      fs.copyFileSync(
          path.join(repository, "scripts/release-to-github.mjs"),
          path.join(root, "scripts/release-to-github.mjs")
      );
      fs.mkdirSync(path.join(project, "bin/Release/ML5"), {recursive : true});
      fs.writeFileSync(
          path.join(project, "bin/Release/ML5/Example.dll"), "test mod"
      );
      fs.writeFileSync(path.join(project, "README.md"), "Example readme");
      fs.writeFileSync(path.join(project, "CHANGELOG.md"), "Example changelog");
      fs.writeFileSync(
          path.join(project, "AppVersion.cs"), 'const string Value = "1.2.3";'
      );
      const result = invoke(root, "Package");
      assert.equal(result.status, 0, result.stderr);
      assert.ok(
          fs.existsSync(path.join(project, "dist/Boneworks-Example-1.2.3.zip"))
      );
      assert.equal(
          fs.readFileSync(
              path.join(project, "dist/build/ML5/Mods/Example.dll"), "utf8"
          ),
          "test mod"
      );
    }
);

test(
    "major changeset generates one first-release changelog entry", windows,
    (t) => {
      const {root} = fixture(t);
      const project = path.join(root, "projects/Boneworks/FrameFix");
      fs.mkdirSync(project, {recursive : true});
      fs.writeFileSync(
          path.join(project, "AppVersion.cs"), 'const string Value = "0.1.0";'
      );
      fs.writeFileSync(
          path.join(project, "CHANGELOG.md"),
          "## 0.1.0\n\n- Working prototype\n"
      );
      const notes = "- First release";
      const result = spawnSync(
          "dotnet-script.exe",
          [
            path.join(repository, "scripts/Release.csx"),
            "--",
            "Boneworks",
            "FrameFix",
            "Major",
            notes,
          ],
          {
            cwd : root,
            encoding : "utf8",
            env : {
              ...process.env,
              GITHUB_OUTPUT : path.join(root, "outputs.txt")
            },
            timeout : 120000,
          }
      );
      assert.equal(result.status, 0, result.stderr || result.stdout);
      assert.match(
          fs.readFileSync(path.join(project, "AppVersion.cs"), "utf8"),
          /Value = "1\.0\.0"/
      );
      const changelog =
          fs.readFileSync(path.join(project, "CHANGELOG.md"), "utf8");
      assert.match(changelog, /^## 1\.0\.0\r?\n\r?\n- First release/);
      assert.equal(changelog.match(/First release/g)?.length, 1);
    }
);
