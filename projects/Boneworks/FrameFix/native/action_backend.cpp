#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#define FRAMEFIX_INPUT_BUILD
#include <windows.h>
#include <string.h>
#include "action_backend.h"

namespace {
constexpr uint32_t maxActions = 2048, maxSkeletons = 16, maxBones = 256, queueCapacity = 16384;
using Update = int32_t(__stdcall*)(ActionSet*, uint32_t, uint32_t);
using Digital = int32_t(__stdcall*)(uint64_t, DigitalData*, uint32_t, uint64_t);
using Analog = int32_t(__stdcall*)(uint64_t, AnalogData*, uint32_t, uint64_t);
using Metadata = int32_t(__stdcall*)(uint64_t, void*, uint32_t);
using Count = int32_t(__stdcall*)(uint64_t, uint32_t*);
using Bones = int32_t(__stdcall*)(uint64_t, int32_t, int32_t, void*, uint32_t);
using Summary = int32_t(__stdcall*)(uint64_t, int32_t, void*);
void* originals[17]{};
struct Entry {
  ActionDescriptor descriptor;
  DigitalData digital;
  AnalogData analog;
  float dx, dy, dz;
  int32_t error, previousError;
  uint8_t previousState;
  bool observed;
};
struct Skeleton {
  uint64_t action;
  uint32_t count;
  uint8_t metadata[16], bones[4][maxBones * 32], summary[2][36];
  int32_t metadataError, countError, boneError[4], summaryError[2];
};
Entry entries[maxActions];
Skeleton skeletons[maxSkeletons];
uint32_t entryCount, skeletonCount, mainThread, setCount;
ActionSet sets[64];
ActionSample samples[queueCapacity];
int64_t produced, consumed;
ActionStats stats{};
bool prepared, workerUpdated;
SRWLOCK gate = SRWLOCK_INIT;
struct Lock {
  Lock() { AcquireSRWLockExclusive(&gate); }
  ~Lock() { ReleaseSRWLockExclusive(&gate); }
};
int64_t now() { LARGE_INTEGER value; QueryPerformanceCounter(&value); return value.QuadPart; }
Entry* find(uint64_t action, uint64_t source, bool digital) {
  for (uint32_t i = 0; i < entryCount; ++i)
    if (entries[i].descriptor.action == action && entries[i].descriptor.source == source &&
        (entries[i].descriptor.digital != 0) == digital) return &entries[i];
  return nullptr;
}
Skeleton* findSkeleton(uint64_t action) {
  for (uint32_t i = 0; i < skeletonCount; ++i) if (skeletons[i].action == action) return &skeletons[i];
  return nullptr;
}
void scalarSnapshot(int64_t timestamp, bool game) {
  ++stats.nativeGeneration;
  for (uint32_t i = 0; i < entryCount; ++i) {
    auto& entry = entries[i];
    if (entry.descriptor.digital) {
      DigitalData data{};
      auto error = reinterpret_cast<Digital>(originals[5])(entry.descriptor.action, &data, sizeof(data), entry.descriptor.source);
      if (entry.descriptor.tracked) {
        if (produced - consumed == queueCapacity) { ++consumed; ++stats.dropped; }
        samples[produced++ % queueCapacity] = {timestamp, i, error, data};
      }
      if (game) {
        entry.digital = data;
        if (workerUpdated && entry.observed && error == 0 && entry.previousError == 0)
          entry.digital.changed = data.state != entry.previousState;
        entry.previousState = data.state;
        entry.previousError = error;
        entry.observed = true;
        entry.error = error;
      }
      if (error != 0) { stats.enabled = 0; stats.error = static_cast<uint32_t>(error); }
    } else {
      AnalogData data{};
      auto error = reinterpret_cast<Analog>(originals[6])(entry.descriptor.action, &data, sizeof(data), entry.descriptor.source);
      if (error == 0) { entry.dx += data.dx; entry.dy += data.dy; entry.dz += data.dz; }
      else { entry.dx = entry.dy = entry.dz = 0; stats.enabled = 0; stats.error = static_cast<uint32_t>(error); }
      if (game) {
        entry.analog = data;
        if (workerUpdated && error == 0) { entry.analog.dx = entry.dx; entry.analog.dy = entry.dy; entry.analog.dz = entry.dz; }
        entry.dx = entry.dy = entry.dz = 0;
        entry.error = error;
      }
    }
  }
}
void skeletonSnapshot() {
  for (uint32_t i = 0; i < skeletonCount; ++i) {
    auto& value = skeletons[i];
    value.metadataError = reinterpret_cast<Metadata>(originals[9])(value.action, value.metadata, 16);
    value.count = 0;
    value.countError = reinterpret_cast<Count>(originals[10])(value.action, &value.count);
    for (int slot = 0; slot < 4; ++slot) {
      value.boneError[slot] = value.countError;
      if (value.countError == 0) {
        if (value.count == 0 || value.count > maxBones) value.boneError[slot] = 11; // InvalidBoneCount.
        else value.boneError[slot] = reinterpret_cast<Bones>(originals[15])(
            value.action, slot / 2, slot % 2, value.bones[slot], value.count);
      }
    }
    for (int type = 0; type < 2; ++type)
      value.summaryError[type] = reinterpret_cast<Summary>(originals[16])(value.action, type, value.summary[type]);
  }
}
int32_t __stdcall updateHook(ActionSet* active, uint32_t size, uint32_t count) {
  Lock lock;
  auto before = now();
  auto result = reinterpret_cast<Update>(originals[4])(active, size, count);
  auto timestamp = before + (now() - before) / 2;
  if (GetCurrentThreadId() != mainThread) {
    // Another caller advanced OpenVR. It may now own all refreshes, so
    // waiting for a main-thread update can pin a stale hand pose forever.
    stats.enabled = stats.primed = stats.pinned = 0;
    stats.error = 4; // InvalidParam.
    workerUpdated = false;
    return result;
  }
  ++stats.gameGeneration;
  if (result != 0 || size != sizeof(ActionSet) || count > 64 || (count != 0 && active == nullptr)) {
    stats.enabled = stats.primed = stats.pinned = 0;
    stats.error = result != 0 ? static_cast<uint32_t>(result) : 4;
    workerUpdated = false;
    return result;
  }
  setCount = count;
  if (count != 0) memcpy(sets, active, count * sizeof(ActionSet));
  scalarSnapshot(timestamp, true);
  skeletonSnapshot();
  stats.pinned = stats.enabled || workerUpdated;
  workerUpdated = false;
  stats.primed = count != 0;
  return result;
}
int32_t __stdcall digitalHook(uint64_t action, DigitalData* output, uint32_t size, uint64_t source) {
  Lock lock;
  auto entry = find(action, source, true);
  if (GetCurrentThreadId() != mainThread || !stats.pinned || output == nullptr || size != sizeof(DigitalData) || entry == nullptr)
    return reinterpret_cast<Digital>(originals[5])(action, output, size, source);
  // Preserve scalar output writes on failure too, including invalid-handle clears.
  memcpy(output, &entry->digital, sizeof(DigitalData));
  return entry->error;
}
int32_t __stdcall analogHook(uint64_t action, AnalogData* output, uint32_t size, uint64_t source) {
  Lock lock;
  auto entry = find(action, source, false);
  if (GetCurrentThreadId() != mainThread || !stats.pinned || output == nullptr || size != sizeof(AnalogData) || entry == nullptr)
    return reinterpret_cast<Analog>(originals[6])(action, output, size, source);
  memcpy(output, &entry->analog, sizeof(AnalogData));
  return entry->error;
}
int32_t __stdcall metadataHook(uint64_t action, void* output, uint32_t size) {
  Lock lock;
  auto frame = findSkeleton(action);
  if (GetCurrentThreadId() != mainThread || !stats.pinned || output == nullptr || size != 16 || frame == nullptr)
    return reinterpret_cast<Metadata>(originals[9])(action, output, size);
  if (frame->metadataError == 0) memcpy(output, frame->metadata, 16);
  return frame->metadataError;
}
int32_t __stdcall bonesHook(uint64_t action, int32_t space, int32_t range, void* output, uint32_t count) {
  Lock lock;
  auto frame = findSkeleton(action);
  if (GetCurrentThreadId() != mainThread || !stats.pinned || output == nullptr || space < 0 || space > 1 ||
      range < 0 || range > 1 || frame == nullptr || count != frame->count || count > maxBones)
    return reinterpret_cast<Bones>(originals[15])(action, space, range, output, count);
  auto slot = space * 2 + range;
  if (frame->boneError[slot] == 0) memcpy(output, frame->bones[slot], count * 32);
  return frame->boneError[slot];
}
int32_t __stdcall summaryHook(uint64_t action, int32_t type, void* output) {
  Lock lock;
  auto frame = findSkeleton(action);
  if (GetCurrentThreadId() != mainThread || !stats.pinned || output == nullptr || type < 0 || type > 1 || frame == nullptr)
    return reinterpret_cast<Summary>(originals[16])(action, type, output);
  if (frame->summaryError[type] == 0) memcpy(output, frame->summary[type], 36);
  return frame->summaryError[type];
}
}

FRAMEFIX_API int32_t __cdecl FrameFixPrepareActions(void** table, const ActionDescriptor* descriptors,
    uint32_t count, const uint64_t* skeletonActions, uint32_t numberOfSkeletons) {
  Lock lock;
  if (prepared || table == nullptr || descriptors == nullptr || count == 0 || count > maxActions ||
      numberOfSkeletons > maxSkeletons || (numberOfSkeletons != 0 && skeletonActions == nullptr)) return 0;
  const int required[] = {4, 5, 6, 9, 10, 15, 16};
  for (auto slot : required) if (table[slot] == nullptr) return 0;
  for (uint32_t i = 0; i < count; ++i) {
    if (descriptors[i].action == 0 || descriptors[i].digital > 1 || descriptors[i].tracked > 1 ||
        (descriptors[i].tracked && !descriptors[i].digital)) return 0;
    for (uint32_t j = 0; j < i; ++j)
      if (descriptors[i].action == descriptors[j].action && descriptors[i].source == descriptors[j].source) return 0;
  }
  memcpy(originals, table, sizeof(originals));
  memset(entries, 0, sizeof(entries));
  memset(skeletons, 0, sizeof(skeletons));
  for (uint32_t i = 0; i < count; ++i) entries[i].descriptor = descriptors[i];
  for (uint32_t i = 0; i < numberOfSkeletons; ++i) skeletons[i].action = skeletonActions[i];
  entryCount = count; skeletonCount = numberOfSkeletons;
  mainThread = GetCurrentThreadId();
  stats = {}; produced = consumed = 0; setCount = 0; workerUpdated = false;
  prepared = true;
  return 1;
}
FRAMEFIX_API int32_t __cdecl FrameFixActionHook(uint32_t slot, void*** original, void** hook) {
  Lock lock;
  if (!prepared || original == nullptr || hook == nullptr) return 0;
  switch (slot) {
    case 4: *hook = reinterpret_cast<void*>(&updateHook); break;
    case 5: *hook = reinterpret_cast<void*>(&digitalHook); break;
    case 6: *hook = reinterpret_cast<void*>(&analogHook); break;
    case 9: *hook = reinterpret_cast<void*>(&metadataHook); break;
    case 15: *hook = reinterpret_cast<void*>(&bonesHook); break;
    case 16: *hook = reinterpret_cast<void*>(&summaryHook); break;
    default: return 0;
  }
  *original = &originals[slot];
  return 1;
}
FRAMEFIX_API void __cdecl FrameFixEnableActions(int32_t enabled) {
  Lock lock;
  if (!prepared) return;
  stats.enabled = enabled != 0;
}
FRAMEFIX_API int32_t __cdecl FrameFixPollActions() {
  Lock lock;
  if (!prepared) return 0;
  if (!stats.enabled || !stats.primed) return 0;
  auto before = now();
  auto result = reinterpret_cast<Update>(originals[4])(sets, sizeof(ActionSet), setCount);
  if (result != 0) { stats.enabled = 0; stats.error = static_cast<uint32_t>(result); return 0; }
  auto timestamp = before + (now() - before) / 2;
  workerUpdated = true;
  scalarSnapshot(timestamp, false);
  return 1;
}
FRAMEFIX_API uint32_t __cdecl FrameFixReadActionSamples(ActionSample* output, uint32_t limit, ActionStats* result) {
  Lock lock;
  if (!prepared || output == nullptr || result == nullptr) return 0;
  uint32_t count = 0;
  while (consumed < produced && count < limit) output[count++] = samples[consumed++ % queueCapacity];
  *result = stats;
  return count;
}
FRAMEFIX_API int32_t __cdecl FrameFixReleaseActions() {
  Lock lock;
  if (stats.enabled || stats.pinned) return 0;
  // Caller has detached every native hook and stopped using its trampolines.
  prepared = false;
  return 1;
}
FRAMEFIX_API int32_t __cdecl FrameFixTrackAction(uint32_t index, int32_t enabled) {
  Lock lock;
  if (!prepared || index >= entryCount || !entries[index].descriptor.digital) return 0;
  entries[index].descriptor.tracked = enabled != 0;
  return 1;
}
FRAMEFIX_API void __cdecl FrameFixClearTrackedActions() {
  Lock lock;
  if (!prepared) return;
  for (uint32_t i = 0; i < entryCount; ++i) entries[i].descriptor.tracked = 0;
  consumed = produced;
}
