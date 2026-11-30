# ClaudesCam

A handheld camera mod for Gorilla Tag (PC VR). Grab it, film with it, leave it floating in the air, set up smooth dolly shots, and send the picture straight to your monitor for recording or streaming.

Everything is client side. Other players can't see the camera, and nothing it does is sent to the server.

> Not affiliated with or endorsed by Another Axiom or Anthropic.

---

## Features

- **Handheld camera** you can grab with either hand. Let go and it stays where you left it.
- **Resize with both hands.** Grab it with both and pull apart or push together (1x to 4x).
- **Live screen** on the back of the camera showing exactly what's being recorded.
- **Monitor output.** Whatever the camera sees goes to your desktop window, ready for OBS.
- **Modes:** handheld, selfie (front lens), first person, third person.
- **Smooth zoom** with the thumbstick, or with the FOV buttons if you have stick drift.
- **Follow mode.** The camera drifts along with you and keeps you in frame. It stays close and won't go behind walls.
- **Dolly shots.** Drop up to 4 spots and the camera glides between them.
- **Wrist menu** (hold X) with three tabs:
  - **CAMERA:** mode, follow, stick zoom, face cosmetics, haptics, dolly spots
  - **WORLD:** time of day and weather presets (only you see them)
  - **PLAYERS:** mute people in your room (only for you)
- **Hide face cosmetics** from the first person view only. You and everyone else still see them.
- **Haptics** on button presses, grabs and recalls.

## Controls

| Action | How |
|---|---|
| Grab the camera | Grip near it |
| Leave it floating | Let go |
| Resize | Grab with both hands, pull apart / push together |
| Zoom | FOV- / FOV+ buttons on top, or thumbstick up/down while holding it |
| Switch mode | MODE button on top, or the MODE tile in the menu |
| Flip to selfie lens | FLIP button on top |
| Open the menu | Hold **X** (left controller), poke tiles with your right finger |
| Bring the camera back | Hold **Y** (left controller) for 2 seconds |

Keyboard: `F6` turns the mod on/off, `F7` switches mode, `[` and `]` zoom, `R` brings the camera back.

## Install

You need **BepInEx 5** (64-bit) installed in your Gorilla Tag folder.

1. Download BepInEx 5 from the [official BepInEx releases](https://github.com/BepInEx/BepInEx/releases) (`BepInEx_win_x64_5.4.x.zip`).
2. Unzip it into your Gorilla Tag folder so `winhttp.dll` sits next to `Gorilla Tag.exe`.
   - Steam: `C:\Program Files (x86)\Steam\steamapps\common\Gorilla Tag`
   - Oculus / Meta: `C:\Program Files\Oculus\Software\Software\another-axiom-gorilla-tag`
3. Run the game once and close it.
4. Put `ClaudesCamV1.dll` in `BepInEx\plugins\ClaudesCam\`, or build it yourself (below).

Only get BepInEx from the official page. Copies from random sites or videos sometimes come with malware.

## Building from source

You need the [.NET SDK](https://dotnet.microsoft.com/download) and BepInEx already installed in the game (steps 1-3 above).

1. Download or clone this repo.
2. Double-click `build.bat`.

The script finds your game automatically (Steam or Oculus). If it can't, it asks you to pick the folder. It builds the mod and copies the dll into `BepInEx\plugins\ClaudesCam\` for you. If the game is in `Program Files` and the copy fails, run `build.bat` as administrator.

The project references DLLs from your own game install (`Gorilla Tag_Data\Managed`). None of the game's files are included in this repo.

## Settings

After the first launch you'll find `BepInEx\config\com.yourname.claudescam.cfg`. You don't need to rebuild after changing it, just restart the game.

| Setting | What it does |
|---|---|
| `PropScale` | Camera size (1-4). Saves automatically when you resize in game |
| `FieldOfView` | Starting FOV |
| `GrabReach` | How far from the camera you can grab it |
| `DollySeconds` | How long a dolly shot takes |
| `StickZoom` | Thumbstick zoom on/off |
| `Haptics` | Controller buzz on/off |
| `HideFaceCosmetics` | Hide head cosmetics in first person |
| `DayIndex` / `EveningIndex` / `NightIndex` | Which of the game's 10 time steps (0-9) each preset uses |
| `PreviewScreen` / `MonitorView` | Turn the back screen or monitor output off (for troubleshooting) |

## Troubleshooting

**Headset view freezes or doesn't follow your head.** Press `F6` right away, then set `PreviewScreen = false` in the config and try again.

**Buttons don't respond.** Raise `PokeOffset` a little. Check `BepInEx\LogOutput.log` for the line that says whether it found the game's finger pokers.

**A time preset looks wrong.** The log writes "time set to step X, game calls it: ..." each time you pick one. Change `DayIndex`, `EveningIndex` or `NightIndex` to a different number from 0 to 9.

**Fog doesn't show.** Gorilla Tag's custom shaders don't always use fog. Rain and snow still work.

**After a game update something stops working.** Check the log. The mod finds most of the game's parts by name and logs what it couldn't find.

## Notes

- The camera, the menu, weather, time of day and mutes are all local. Nothing is sent to other players or the server.
- The mod never calls the game's networked functions.
- Using mods in public lobbies is against Another Axiom's rules and can get you banned, even client-side ones. Modded/private lobbies are the safe place to use this.

## License

MIT. See `LICENSE`.
