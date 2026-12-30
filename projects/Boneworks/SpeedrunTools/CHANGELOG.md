## 2.6.1

Added FrameFix as an allowed mod.


## 2.6.0

- Track level resets for Baseball and Golf Club in Streets and Baton in Runoff, and send the counts to the LiveSplit 100% component. A reset counts when an uncollected item is attempted and the player then leaves through the level-select menu without getting that item, instead of finishing the level. Each visit counts at most once per unsuccessful item, regardless of how the level was entered. Leaving after an item drops does not increase its reset count.


## 2.5.4

Fixed the anti-cheat blocking the PhysicsTickFixer mod.


## 2.5.3

For the 100% status LiveSplit component: it will no longer show a level item as missing if you skip it during the run if you collected it in a previous level.

For example: the default collectible order includes the Hover Junkers module in Tower. If you collect it in Streets instead, it would previously say you missed it if you skipped it during Tower (since you already had it and don't need to reclaim it again) but will not anymore.


## 2.5.2

Fixed 100% status LiveSplit component not automatically using the default list of collectible orderings.


## 2.5.1

Work around bug where MelonLoader thinks the scene has loaded multiple times.


## 2.5.0

Allow PhysicsTickFixer mod to be used in runs.


## 2.4.2

Fixes logger error on startup.


## 2.4.1

Fixes logger error on startup.


## 2.4.0

Added support for sending data to the Boneworks 100% run status LiveSplit component.


## 2.3.3

Removed unintended hotkey of right thumbstick disabling gripping.

## 2.3.2

Fix fantasy arena state not being reset. Also reset achievements when activating 100% mode (so that reclaimation bin must be activated during the run).

## 2.3.1

[LootDropBugfix](https://boneworks.thunderstore.io/package/jakzo/LootDropBugfix/) is now an allowed mod for speedruns.

## 2.3.0

Added one controller and armless modes. Also added replays as a dev feature that can be enabled via preferences. Various other undocumented dev features have also been added.

## 2.2.2

Fixed load when controllers are missing.

## 2.2.1

Fix gripless on index controllers.

## 2.2.0

Gripless mode.

## 2.1.0

Show timer and version during loading screens. Blindfolded speedrun mode.

## 2.0.1

Reset save when leaving main menu instead of entering so that save resetting lag is not counted by live split. Also keep preferences when leaving speedrun mode.

## 2.0.0

Speedrun mode. Removed save reset feature.

## 1.3.2

Fix issue with hotkeys crashing the mod. Also make the blindfold not be briefly disabled at the start of levels.

## 1.3.1

Fix release missing blindfold feature.

## 1.3.0

Blindfold.

## 1.2.1

Added save reset instructions to readme.

## 1.2.0

Save resetting. Hotkeys should also now work in the Oculus version of the game.

## 1.1.0

Teleportation and level resetting.

## 1.0.0

Initial release with removal of boss claw RNG.
