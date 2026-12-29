## 1.0.2

- Fixed cases where background button capture could miss jump or slow-motion inputs when SteamVR reported inconsistent timestamps or new button states arrived during replay.


## 1.0.1

- Fixed extra bobbing on night-vision goggles, crowns, and other headwear while keeping head tracking smooth during frame drops.
- Fixed cases where hands or fingers could freeze after SteamVR changed controller assignments or refreshed input unexpectedly.
- Added `CaptureBackgroundButtons` under `BoneworksFrameFixAdvanced`. If your hands still freeze, set it to `false`. Short jump or slow-motion taps during frame drops may be missed.


## 1.0.0

- First release
- Fixed bugs from prototype


## 0.1.0

- Working prototype
