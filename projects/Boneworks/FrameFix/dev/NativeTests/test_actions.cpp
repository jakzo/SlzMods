#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "../../native/action_backend.h"

static int generation, digitalError, analogError;
static bool held, previous;
static DigitalData digital;
static void check(bool value, const char* message) {
  if (!value) { fprintf(stderr, "FAILED: %s\n", message); exit(1); }
}
static int32_t __stdcall refresh(ActionSet* sets, uint32_t size, uint32_t count) {
  check(size == 32 && count == 1 && sets[0].actionSet == 7 && sets[0].restrictedSource == 8 &&
      sets[0].secondarySet == 9 && sets[0].priority == 10, "preserve game's complete active sets");
  ++generation;
  digital = {1, 20, static_cast<uint8_t>(held), static_cast<uint8_t>(held != previous), -.001f};
  previous = held;
  return 0;
}
static int32_t __stdcall getDigital(uint64_t action, DigitalData* data, uint32_t size, uint64_t source) {
  check(action == 1 && size == 24 && source == 2, "digital action/source ABI");
  *data = digitalError == 0 ? digital : DigitalData{};
  return digitalError;
}
static int32_t __stdcall getAnalog(uint64_t action, AnalogData* data, uint32_t size, uint64_t source) {
  check(action == 3 && size == 48 && source == 2, "analog action/source ABI");
  if (analogError != 0) { *data = {}; return analogError; }
  *data = {1, 30, static_cast<float>(generation), 0, 0, 1, 2, 3, 0};
  return 0;
}
static int32_t __stdcall metadata(uint64_t action, void* data, uint32_t size) {
  check(action == 4 && size == 16, "skeletal metadata ABI");
  memset(data, generation, size); return 0;
}
static int32_t __stdcall boneCount(uint64_t action, uint32_t* count) {
  check(action == 4, "skeletal count action"); *count = 31; return 0;
}
static int32_t __stdcall bones(uint64_t action, int32_t space, int32_t range, void* data, uint32_t count) {
  check(action == 4 && count == 31 && space >= 0 && space <= 1 && range >= 0 && range <= 1, "bone API");
  memset(data, generation + space * 2 + range, count * 32); return 0;
}
static int32_t __stdcall summary(uint64_t action, int32_t type, void* data) {
  check(action == 4 && type >= 0 && type <= 1, "summary API");
  memset(data, generation + type, 36); return 0;
}
template<class T> static T hook(uint32_t slot) {
  void** original; void* replacement;
  check(FrameFixActionHook(slot, &original, &replacement) == 1 && *original != nullptr, "native hook binding");
  return reinterpret_cast<T>(replacement);
}
static DWORD WINAPI otherRefresh(void* active) {
  return hook<decltype(&refresh)>(4)(static_cast<ActionSet*>(active), 32, 1);
}
int main() {
  void* table[17]{};
  table[4] = reinterpret_cast<void*>(&refresh); table[5] = reinterpret_cast<void*>(&getDigital);
  table[6] = reinterpret_cast<void*>(&getAnalog); table[9] = reinterpret_cast<void*>(&metadata);
  table[10] = reinterpret_cast<void*>(&boneCount); table[15] = reinterpret_cast<void*>(&bones);
  table[16] = reinterpret_cast<void*>(&summary);
  ActionDescriptor descriptors[] = {{1, 2, 1, 1}, {3, 2, 0, 0}};
  uint64_t skeletons[] = {4};
  check(FrameFixPrepareActions(table, descriptors, 2, skeletons, 1) == 1, "prepare verified native client");
  check(FrameFixPrepareActions(table, descriptors, 2, skeletons, 1) == 0, "reject replacing active configuration");
  auto update = hook<decltype(&refresh)>(4);
  auto readDigital = hook<decltype(&getDigital)>(5);
  auto readAnalog = hook<decltype(&getAnalog)>(6);
  auto readMetadata = hook<decltype(&metadata)>(9);
  auto readBones = hook<decltype(&bones)>(15);
  auto readSummary = hook<decltype(&summary)>(16);
  ActionSet active[] = {{7, 8, 9, 0, 10}};
  FrameFixEnableActions(1);
  check(FrameFixPollActions() == 0, "no worker update before game publishes active sets");
  check(update(active, 32, 1) == 0, "game refresh baseline");
  auto baseline = generation;
  held = true; check(FrameFixPollActions() == 1, "worker observes press");
  held = false; check(FrameFixPollActions() == 1, "worker observes release");
  DigitalData button{};
  readDigital(1, &button, 24, 2);
  check(button.state == 0 && button.changed == 0, "worker pulse does not alter frozen game snapshot");
  uint8_t data[31 * 32]{};
  readMetadata(4, data, 16); check(data[0] == baseline, "metadata remains at game boundary");
  readBones(4, 1, 1, data, 31); check(data[0] == baseline + 3, "bones remain at game boundary");
  readSummary(4, 1, data); check(data[0] == baseline + 1, "summary remains at game boundary");
  update(active, 32, 1);
  readDigital(1, &button, 24, 2);
  check(button.state == 0 && button.changed == 0, "complete between-frame pulse is not a phantom game edge");
  AnalogData axis{};
  readAnalog(3, &axis, 48, 2);
  check(axis.dx == 3 && axis.dy == 6 && axis.dz == 9, "all native refresh deltas accumulate exactly once");
  held = true; FrameFixPollActions(); update(active, 32, 1);
  readDigital(1, &button, 24, 2);
  check(button.state == 1 && button.changed == 1, "worker-consumed held edge reaches game once");
  update(active, 32, 1); readDigital(1, &button, 24, 2);
  check(button.state == 1 && button.changed == 0, "edge is not repeated next frame");
  ActionSample samples[32]; ActionStats stats{};
  auto count = FrameFixReadActionSamples(samples, 32, &stats);
  bool press = false, release = false;
  for (uint32_t i = 0; i < count; ++i) {
    if (i != 0) check(samples[i].timestamp >= samples[i-1].timestamp, "native refresh dates monotonic");
    if (samples[i].data.state) press = true;
    else if (press) release = true;
  }
  check(press && release && stats.dropped == 0, "intermediate pulse retained separately for physics history");
  FrameFixEnableActions(0);
  check(FrameFixPollActions() == 0, "stop disables native refreshes immediately");
  update(active, 32, 1); update(active, 32, 1);
  FrameFixReadActionSamples(samples, 0, &stats);
  check(!stats.pinned, "game-only refreshes finish native handoff");
  FrameFixClearTrackedActions();
  FrameFixEnableActions(1);
  update(active, 32, 1);
  uint32_t random = 417;
  auto previousGameState = held;
  for (int frame = 0; frame < 2000; ++frame) {
    random = random * 1664525u + 1013904223u;
    auto workers = random % 29 + 1;
    for (uint32_t i = 0; i < workers; ++i) {
      random = random * 1664525u + 1013904223u;
      if (random % 3 == 0) held = !held;
      check(FrameFixPollActions() == 1, "independent worker cadence");
    }
    update(active, 32, 1);
    readDigital(1, &button, 24, 2);
    check((button.changed != 0) == (held != previousGameState) && (button.state != 0) == held,
        "2000 independently sampled game frames preserve endpoint transitions");
    check(button.active == 1 && button.origin == 20 && button.updateTime == -.001f,
        "projection preserves native activation, origin and event offset");
    readAnalog(3, &axis, 48, 2);
    check(axis.dx == static_cast<float>(workers + 1), "each native refresh contributes its analog delta once");
    previousGameState = held;
  }
  check(FrameFixTrackAction(0, 1) == 1 && FrameFixTrackAction(1, 1) == 0,
      "only configured digital actions can be journaled");
  for (int i = 0; i < 20000; ++i) FrameFixPollActions();
  FrameFixReadActionSamples(samples, 0, &stats);
  check(stats.dropped == 20000 - 16384, "queue overflow reports exact lost observations");
  uint32_t retained = 0;
  do { count = FrameFixReadActionSamples(samples, 32, &stats); retained += count; } while (count != 0);
  check(retained == 16384, "overflow retains a bounded newest observation window");
  FrameFixClearTrackedActions();
  check(FrameFixReadActionSamples(samples, 32, &stats) == 0, "binding reset discards prior source observations");
  digitalError = 3;
  FrameFixEnableActions(1); update(active, 32, 1);
  FrameFixReadActionSamples(samples, 0, &stats);
  check(!stats.enabled && stats.error == 3, "native API failure stops polling explicitly");
  memset(&button, 0x5a, sizeof(button));
  check(readDigital(1, &button, 24, 2) == 3, "cached invalid-handle error is preserved");
  for (auto value : reinterpret_cast<const uint8_t(&)[sizeof(DigitalData)]>(button))
    check(value == 0, "cached digital errors preserve native buffer clears");
  digitalError = 0; analogError = 3;
  FrameFixEnableActions(1); FrameFixPollActions(); update(active, 32, 1);
  memset(&axis, 0x5a, sizeof(axis));
  check(readAnalog(3, &axis, 48, 2) == 3, "cached analog error is preserved");
  for (auto value : reinterpret_cast<const uint8_t(&)[sizeof(AnalogData)]>(axis))
    check(value == 0, "cached analog errors preserve native buffer clears");
  update(active, 32, 1); update(active, 32, 1);
  check(FrameFixReleaseActions() == 1, "stopped unpinned configuration can be released");
  digitalError = analogError = 0;
  check(FrameFixPrepareActions(table, descriptors, 2, skeletons, 1) == 1, "configuration can be recreated after detachment");
  FrameFixEnableActions(1);
  update(active, 32, 1);
  auto thread = CreateThread(nullptr, 0, otherRefresh, active, 0, nullptr);
  check(thread && WaitForSingleObject(thread, 5000) == WAIT_OBJECT_0, "unexpected OpenVR refresh completed");
  CloseHandle(thread);
  readBones(4, 0, 0, data, 31);
  check(data[0] == static_cast<uint8_t>(generation), "unexpected refresh cannot freeze the previous hand pose");
  FrameFixReadActionSamples(samples, 0, &stats);
  check(!stats.enabled && !stats.pinned && !stats.primed, "unexpected refresh returns ownership to OpenVR");
  check(FrameFixReleaseActions() == 1, "unexpected refresh requires no further main-thread updates");
  puts("Native action snapshot, history, handoff and skeletal checks passed.");
}
