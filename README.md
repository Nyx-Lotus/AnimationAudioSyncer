# Plaps Syncer

Dalamud plugin that syncs multi-person emote animations **and the sounds attached to them**.

`/heels emotesync` (SimpleHeels) rewinds only the Havok skeleton. Sounds and VFX in an animation are keys on the
emote's scheduler timeline, which keeps its own clock, so after a skeleton-only rewind the sound keeps firing on
the old loop boundary. Plaps Syncer restarts the emote's timeline itself, on the same frame for every emoting
player nearby, so the animation, its sounds and its VFX all start from frame 0 together.

Client-side only: it changes what your own client plays. Everyone who wants to hear it synced runs it on their own
client (a chat trigger works well for that).

## Commands

| Command | |
| --- | --- |
| `/plapsync` | Restart everyone's current emote loop on the same frame |
| `/plapsync full` | Also replay the emote's intro (for mods that start their music in the intro) |
| `/plapsync delay <seconds>` | Sync after a delay |
| `/plapsync debug` | Print each emoting player's timeline slots, scheduler clock and Havok time (also logged) |
| `/plapsync quiet` | Toggle the chat confirmation after a successful sync |

If the game ignores a replay of the timeline already in the slot, the plugin bounces everyone through idle for
one tick and replays it, and says so in the log.

## Install

Add this to Dalamud's custom plugin repositories (`/xlsettings` → Experimental), save, then install **Plaps Syncer** from the plugin installer:

```
https://raw.githubusercontent.com/Nyx-Lotus/AnimationAudioSyncer/data/pluginmaster.json
```
