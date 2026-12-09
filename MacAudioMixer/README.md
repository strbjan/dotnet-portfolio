# Mac Audio Mixer

Native macOS Tahoe app with SwiftUI and Core Audio. Requires macOS 26+ and Xcode 26+ or the corresponding Command Line Tools.

```bash
./build-app.sh
open 'dist/Audio Mixer.app'
```

- Open Audio Mixer from the speaker icon on the right side of the macOS menu bar. No Dock icon or main window. Select **Quit Audio Mixer** in the popup to exit.
- Select the macOS default output used by apps. This does not separately change the alert-sound output.
- Read and set hardware volume and mute when the device exposes writable controls. Some HDMI and USB outputs do not.
- See user-facing processes with active playback I/O, not simulated activity or level meters. Background/helper processes may not be listed.
- Only a user gesture changes any setting. The app does not open a microphone or record any audio.

## Experimental per-app volume

Click **Mix app** while a listed app is playing sound, then explicitly start a private Core Audio route. macOS may ask for system-audio permission. At most one process can be routed. While routed, the slider attenuates only that process (0–100%). Any audio in the route stays in the real-time buffer and is played to the selected device. No recordings, files, logging of audio samples, or uploads.

Requires an output-only stereo device and compatible 32-bit floating-point playback format and sample rate. Some headphones/speakers expose a microphone on the same Core Audio device; those and incompatible setups are refused rather than silently using a microphone or an incorrect sample format. It does not boost above 100%, reroute an app to a different device, or control app helper processes that are not listed.

Uses Apple’s [Core Audio taps](https://developer.apple.com/documentation/coreaudio/capturing-system-audio-with-core-audio-taps) with `mutedWhenTapped`. Selecting **Stop routing** or **Quit Audio Mixer**, changing the default output or losing a valid route stops reading the tap, then removes the callback, private aggregate and tap so macOS can resume the app's normal audio. The route stays active when the popup closes. This is experimental and may briefly interrupt audio when started or stopped.

## Smoke tests

```bash
swift run MacAudioMixer --inspect       # read-only hardware check; no audio capture or writes
swift run MacAudioMixer --test-render   # synthetic stereo gain fixture; no audio devices opened
```

On an interactive Mac:

1. Play audio in two foreground apps; check the app list. Select between outputs, test hardware volume/mute where available, then restore the previous settings.
2. With compatible stereo hardware, start a route for one playing app. Approve system-audio permission if desired. Slide it to 0% and back to 100%; the other app should remain unchanged, and the routed app should not sound doubled.
3. Stop the route, then start again. Close and reopen the menu-bar popup and confirm the route and gain persist. Quit the app or remove the selected hardware; confirm normal audio returns. Check that denying permission fails back to normal audio and that restarting the mixer never auto-starts routing.

**Verification:** Built and signed on an Apple Silicon Mac. The synthetic stereo gain fixture passed and the read-only hardware inspection found a default output with volume and mute controls. Interactive per-app playback with macOS capture permission has not yet been verified; treat that route as experimental.
