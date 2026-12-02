#pragma once
#include "input_backend.h"

struct DigitalData {
  uint8_t active;
  uint64_t origin;
  uint8_t state, changed;
  float updateTime;
};
struct AnalogData {
  uint8_t active;
  uint64_t origin;
  float x, y, z, dx, dy, dz, updateTime;
};
struct ActionSet {
  uint64_t actionSet, restrictedSource, secondarySet;
  uint32_t padding;
  int32_t priority;
};
struct ActionDescriptor {
  uint64_t action, source;
  uint32_t digital, tracked;
};
struct ActionSample {
  int64_t timestamp;
  uint32_t index;
  int32_t error;
  DigitalData data;
};
struct ActionStats {
  int64_t nativeGeneration, gameGeneration, dropped;
  uint32_t enabled, primed, pinned, error;
};
static_assert(sizeof(DigitalData) == 24 && sizeof(AnalogData) == 48, "Scalar input ABI");
static_assert(sizeof(ActionSet) == 32 && sizeof(ActionDescriptor) == 24, "Configuration ABI");
static_assert(sizeof(ActionSample) == 40 && sizeof(ActionStats) == 40, "Action capture ABI");

// Preparation and hook attachment happen on the game thread, before sampling.
// Slots are original function-pointer cells updated by MelonLoader's detour API.
FRAMEFIX_API int32_t __cdecl FrameFixPrepareActions(void** table, const ActionDescriptor* descriptors,
    uint32_t count, const uint64_t* skeletonActions, uint32_t skeletonCount);
FRAMEFIX_API int32_t __cdecl FrameFixActionHook(uint32_t slot, void*** original, void** hook);
FRAMEFIX_API void __cdecl FrameFixEnableActions(int32_t enabled);
FRAMEFIX_API uint32_t __cdecl FrameFixReadActionSamples(ActionSample* output, uint32_t limit, ActionStats* stats);
FRAMEFIX_API int32_t __cdecl FrameFixPollActions();
FRAMEFIX_API int32_t __cdecl FrameFixReleaseActions();
FRAMEFIX_API int32_t __cdecl FrameFixTrackAction(uint32_t index, int32_t enabled);
FRAMEFIX_API void __cdecl FrameFixClearTrackedActions();
