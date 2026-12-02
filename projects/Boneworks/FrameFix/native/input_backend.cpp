#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <process.h>
#include <stdint.h>
#include <string.h>
#define FRAMEFIX_INPUT_BUILD
#include "input_backend.h"
#include "action_backend.h"

// No Mono/IL2CPP entry, callbacks or object references on this thread. It borrows
// the initialized game's function table; it never initializes/shuts down OpenVR.
using PoseFunction = void(__stdcall*)(int32_t, float, TrackedPose*, uint32_t);
constexpr uint32_t capacity = 8192;
static HeadSample samples[capacity];
static CRITICAL_SECTION queueLock;
static bool initialized;
static PoseFunction getPose;
static HANDLE worker, stopEvent, timer;
static uint32_t workerId;
static int32_t sampleRate;
static int64_t frequency, produced, consumed, dropped, maximumGap;

static int64_t now() {
  LARGE_INTEGER value;
  QueryPerformanceCounter(&value);
  return value.QuadPart;
}

static unsigned __stdcall sampleLoop(void*) {
  SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
  auto interval = frequency / sampleRate;
  auto next = now();
  int64_t previous = 0;
  HANDLE handles[] = {stopEvent, timer};
  TrackedPose poses[64]{};
  for (;;) {
    if (WaitForSingleObject(stopEvent, 0) == WAIT_OBJECT_0) break;
    auto remaining = next - now();
    if (remaining > 0) {
      LARGE_INTEGER due;
      due.QuadPart = -((remaining * 10000000 + frequency - 1) / frequency);
      if (!SetWaitableTimerEx(timer, &due, 0, nullptr, nullptr, nullptr, 0)) break;
      if (WaitForMultipleObjects(2, handles, FALSE, INFINITE) != WAIT_OBJECT_0 + 1) break;
    }
    auto before = now();
    getPose(1, 0.0f, poses, 64); // Standing space; current, unpredicted pose.
    auto timestamp = before + (now() - before) / 2;
    FrameFixPollActions();
    HeadSample value{0, timestamp, poses[0].matrix[3], poses[0].matrix[7], poses[0].matrix[11],
        poses[0].valid && poses[0].connected ? 1 : 0};
    EnterCriticalSection(&queueLock);
    value.sequence = ++produced;
    if (produced - consumed > capacity) { ++consumed; ++dropped; }
    samples[(produced - 1) % capacity] = value;
    if (previous != 0 && timestamp - previous > maximumGap) maximumGap = timestamp - previous;
    LeaveCriticalSection(&queueLock);
    previous = timestamp;
    auto ended = now();
    next += interval;
    if (next <= ended) next = ended + interval; // Never fabricate missed samples.
  }
  return 0;
}

#define API extern "C" __declspec(dllexport)
API uint32_t __cdecl FrameFixBackendVersion() { return 1; }
API void __cdecl FrameFixClock(int64_t* counter, int64_t* counterFrequency) {
  LARGE_INTEGER value;
  QueryPerformanceFrequency(&value);
  *counterFrequency = value.QuadPart;
  *counter = now();
}

API int32_t __cdecl FrameFixStartPoseRecorder(void* poseFunction, int32_t rate) {
  if (worker != nullptr || poseFunction == nullptr || rate < 1 || rate > 1000) return 0;
  if (!initialized) { InitializeCriticalSection(&queueLock); initialized = true; }
  LARGE_INTEGER counterFrequency;
  if (!QueryPerformanceFrequency(&counterFrequency)) return 0;
  frequency = counterFrequency.QuadPart;
  produced = consumed = dropped = maximumGap = 0;
  getPose = reinterpret_cast<PoseFunction>(poseFunction);
  sampleRate = rate;
  stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
  timer = CreateWaitableTimerExW(nullptr, nullptr, 2, TIMER_MODIFY_STATE | SYNCHRONIZE);
  if (stopEvent == nullptr || timer == nullptr) {
    if (stopEvent != nullptr) CloseHandle(stopEvent);
    if (timer != nullptr) CloseHandle(timer);
    stopEvent = timer = nullptr;
    return 0;
  }
  worker = reinterpret_cast<HANDLE>(_beginthreadex(nullptr, 0, sampleLoop, nullptr, 0, &workerId));
  if (worker == nullptr) {
    CloseHandle(stopEvent); CloseHandle(timer); stopEvent = timer = nullptr;
    return 0;
  }
  return 1;
}

API int32_t __cdecl FrameFixStopPoseRecorder() {
  if (worker == nullptr) return 1;
  SetEvent(stopEvent);
  if (WaitForSingleObject(worker, 2000) != WAIT_OBJECT_0) return 0;
  CloseHandle(worker); CloseHandle(stopEvent); CloseHandle(timer);
  worker = stopEvent = timer = nullptr;
  getPose = nullptr;
  return 1;
}

API uint32_t __cdecl FrameFixReadHeadSamples(HeadSample* destination, uint32_t limit, SamplerStats* stats) {
  if (!initialized || destination == nullptr || stats == nullptr) return 0;
  EnterCriticalSection(&queueLock);
  uint32_t count = 0;
  while (consumed < produced && count < limit) destination[count++] = samples[consumed++ % capacity];
  *stats = {frequency, produced, dropped, maximumGap, workerId,
      worker != nullptr && WaitForSingleObject(worker, 0) == WAIT_TIMEOUT ? 1u : 0u};
  LeaveCriticalSection(&queueLock);
  return count;
}

BOOL WINAPI DllMain(HINSTANCE, DWORD, LPVOID) { return TRUE; }
