#pragma once
#include <stdint.h>

#ifdef FRAMEFIX_INPUT_BUILD
#define FRAMEFIX_API extern "C" __declspec(dllexport)
#else
#define FRAMEFIX_API extern "C" __declspec(dllimport)
#endif

struct TrackedPose {
  float matrix[12];
  float velocity[3], angularVelocity[3];
  int32_t trackingResult;
  bool valid, connected;
};
struct HeadSample {
  int64_t sequence, timestamp;
  float x, y, z;
  int32_t valid;
};
struct SamplerStats {
  int64_t frequency, produced, dropped, maximumGap;
  uint32_t threadId, running;
};
static_assert(sizeof(TrackedPose) == 80, "OpenVR tracked-pose ABI");
static_assert(sizeof(HeadSample) == 32, "Capture ABI");
static_assert(sizeof(SamplerStats) == 40, "Statistics ABI");

FRAMEFIX_API uint32_t __cdecl FrameFixBackendVersion();
FRAMEFIX_API void __cdecl FrameFixClock(int64_t* counter, int64_t* frequency);
FRAMEFIX_API int32_t __cdecl FrameFixStartPoseRecorder(void* poseFunction, int32_t rate);
FRAMEFIX_API int32_t __cdecl FrameFixStopPoseRecorder();
FRAMEFIX_API uint32_t __cdecl FrameFixReadHeadSamples(HeadSample* destination, uint32_t limit, SamplerStats* stats);
