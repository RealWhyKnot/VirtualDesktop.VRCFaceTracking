# VirtualDesktop.VRCFaceTracking

My fork of [guygodin/VirtualDesktop.VRCFaceTracking](https://github.com/guygodin/VirtualDesktop.VRCFaceTracking), a VRCFaceTracking module for Virtual Desktop.

## What's fixed

- Eyelids keep moving when gaze tracking drops out. Upstream only read eye openness while eye-following blendshapes were valid, so losing your pupils mid-blink froze the lids until gaze returned. This fork reads openness from the face model whenever face tracking is active and logs dropouts to debug logs.
- Eye gaze angles match where you look. Upstream sent angles in radians instead of their tangent, which made eyes fall short toward the edges (about 27.6° at 30°, and 35° at 40°).

## Install

Requires Windows (.NET 7) and Virtual Desktop Streamer 1.30 or newer with face and eye tracking enabled on your headset.

1. Download `VirtualDesktop.FaceTracking-<version>.zip` from [Releases](https://github.com/RealWhyKnot/VirtualDesktop.VRCFaceTracking/releases).
2. Close VRCFaceTracking. If you have the stock Virtual Desktop module from the registry, remove it first so the two don't conflict.
3. Extract the zip into its own folder under `%APPDATA%\VRCFaceTracking\CustomLibs` (it should contain `VirtualDesktop.FaceTracking.dll` and `module.json`).
4. Start VRCFaceTracking, enable the Virtual Desktop module, and connect through Virtual Desktop.

Built against the VRCFaceTracking core library bundled in `3rdParty`.

## Issues and contributing

Report bugs in [Issues](https://github.com/RealWhyKnot/VirtualDesktop.VRCFaceTracking/issues). This fork is solo-maintained, so check [CONTRIBUTING.md](CONTRIBUTING.md) before opening a PR.

## License

MIT, same as upstream.
