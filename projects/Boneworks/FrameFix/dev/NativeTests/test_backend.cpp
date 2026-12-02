#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
#include "../../native/input_backend.h"

static volatile LONG calls;
static void __stdcall fakePose(int32_t origin, float prediction, TrackedPose* poses, uint32_t count) {
  if (origin != 1 || prediction != 0.0f || count != 64) abort();
  auto value = InterlockedIncrement(&calls);
  poses[0].matrix[3] = static_cast<float>(value);
  poses[0].matrix[7] = 1.76f;
  poses[0].matrix[11] = -4.0f;
  poses[0].valid = poses[0].connected = true;
}
static void check(bool value, const char* message) {
  if (!value) { fprintf(stderr, "FAILED: %s\n", message); exit(1); }
}
int main() {
  check(FrameFixBackendVersion() == 1, "ABI version");
  check(FrameFixStartPoseRecorder(nullptr, 250) == 0, "reject null function");
  check(FrameFixStartPoseRecorder(reinterpret_cast<void*>(&fakePose), 0) == 0, "reject invalid rate");
  check(FrameFixStartPoseRecorder(reinterpret_cast<void*>(&fakePose), 250) == 1, "start recorder");
  check(FrameFixStartPoseRecorder(reinterpret_cast<void*>(&fakePose), 250) == 0, "reject duplicate worker");
  Sleep(100);
  HeadSample samples[256]{};
  SamplerStats stats{};
  auto count = FrameFixReadHeadSamples(samples, 256, &stats);
  check(count > 1 && stats.running && stats.frequency > 0 && stats.dropped == 0, "publish retained samples");
  for (uint32_t i = 0; i < count; i++) {
    check(samples[i].x == samples[i].sequence && samples[i].y == 1.76f && samples[i].z == -4.0f && samples[i].valid,
        "published position belongs to its sequence");
    if (i != 0) check(samples[i].timestamp > samples[i-1].timestamp, "ordered acquisition dates");
  }
  check(FrameFixReadHeadSamples(samples, 0, &stats) == 0, "zero-size read does not consume");
  check(FrameFixStopPoseRecorder() == 1, "stop joins worker");
  auto stopped = calls;
  Sleep(20);
  check(calls == stopped, "no native calls after stop");
  check(FrameFixStopPoseRecorder() == 1, "stop is idempotent");
  InterlockedExchange(&calls, 0);
  check(FrameFixStartPoseRecorder(reinterpret_cast<void*>(&fakePose), 250) == 1, "restart worker");
  Sleep(30);
  check(FrameFixStopPoseRecorder() == 1, "stop restarted worker");
  count = FrameFixReadHeadSamples(samples, 256, &stats);
  check(count > 0 && samples[0].sequence == 1 && !stats.running, "restart resets queue and stop preserves final samples");
  puts("Native sampler lifecycle and publication checks passed.");
}
