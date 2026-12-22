<p align="center">
  <img src="images/banner.svg" alt="Friend List Cleanup: find friends who have stopped playing" width="100%">
</p>

<p align="center">
  <a href="https://github.com/hearthwick/FriendListCleanup/releases/latest"><img src="https://img.shields.io/github/v/release/hearthwick/FriendListCleanup?label=version" alt="Latest version"></a>
  <a href="LICENSE.txt"><img src="https://img.shields.io/badge/license-AGPL--3.0-blue" alt="License: AGPL-3.0"></a>
</p>

A [Dalamud](https://dalamud.dev) plugin for FINAL FANTASY XIV. It flags friends who have probably stopped playing, and tells you why, so you can make room when you're stuck at the 200-friend cap. You decide who goes.

![Example results with made-up names](images/example.svg)

*A drawing of the results, with made-up names.*

## Quick start

1. Open your in-game Friend List once, so the game loads it.
2. Type `/flc` and press **Scan**. The first scan of a full list takes a while, and the window shows the time left.
3. Hover over a verdict to see the reason.
4. Click the star beside anyone you don't want to remove by accident.
5. Click a verdict to remove that friend or open their Lodestone page.

> [!WARNING]
> When you remove someone, the plugin answers the game's own Yes/No prompt for you.
> - **Click** a verdict and choose to remove them, and the plugin asks you once first.
> - **Ctrl+click** a verdict, and that friend is removed right away with no question.

## Getting the best results

The first scan is only a starting point. The plugin learns more over the next few weeks:

- **Most days you play:** open your in-game Friend List. The plugin notes who is online, with no scan needed.
- **About once a week:** press **Scan**. It compares each profile with last time, and any change means they've been playing.
- **After about a month:** profiles that haven't changed at all start to count as less active.

Scanning every day won't speed this up. A normal scan skips anyone checked in the last 7 days, which you can change in **Settings**.

## What the verdicts mean

| Verdict | Why |
| --- | --- |
| Character likely deleted | The game shows them as "(Unable to Retrieve)" |
| Likely inactive | Their newest achievement is over a year old, or they were "possibly inactive" and their profile hasn't changed for 28 days |
| Possibly inactive | Weaker signs, such as hidden achievements with no job at the level cap, or a profile that hasn't changed for 28 days |
| Can't tell | Not enough public information |
| New friend | Added in the last 90 days, so too new to judge |
| Active | Seen online, or a recent achievement or profile change |

These are good guesses, not proof. Someone can be playing with a private profile.

## What it looks at and saves

- Your friend list, as the game has already loaded it
- Each friend's public Lodestone pages, only when you press a scan button
- Results are saved on your own computer

## Installing

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this link into the empty box, click **+**, then **Save**:
   ```
   https://raw.githubusercontent.com/hearthwick/FriendListCleanup/main/repo.json
   ```
3. Type `/xlplugins`, search for **Friend List Cleanup** and install it.

Updates arrive through Dalamud like any other plugin. It's still in testing, so [reports of anything odd](https://github.com/hearthwick/FriendListCleanup/issues) are welcome.

<details>
<summary><b>For developers: building and releasing</b></summary>

### Building

1. Open `FriendListCleanup.slnx` in Visual Studio.
2. Build → Build Solution (Ctrl+Shift+B).
3. In game: `/xlsettings` → Experimental → Dev Plugin Locations → add the full path to
   `FriendListCleanup\bin\x64\Debug\FriendListCleanup.dll`, save, then enable it in `/xlplugins` → Dev Tools.

### Releasing a new version

1. Raise `<Version>` in `FriendListCleanup/FriendListCleanup.csproj` (for example 0.1.0.0 → 0.1.1.0).
2. In Visual Studio: Git Changes → Commit All → Push.

GitHub then builds the plugin, publishes release `v0.1.1.0` with `latest.zip`, and updates `repo.json` so testers get the update
(see `.github/workflows/release.yml`; progress shows under the repo's **Actions** tab).
Because that last step is a commit made on GitHub, **Pull** in Visual Studio before your next change.

</details>
