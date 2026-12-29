# AC Server Host

**Host an Assetto Corsa server for your friends in one click.** Free Windows app with proximity voice chat, mod sharing and an in-game menu. Pick a track and cars, press Start server, and send your friends a link.

### [Download for Windows](https://github.com/Tantantheman123/AC-Server-Host/releases/latest/download/AC-Server-Host.zip)

Works with Content Manager and Custom Shaders Patch. Good for drifting, touge, cruising and racing with friends.

> **This app was made by AI.** The code was written by Claude, an AI made by Anthropic, using Claude Code. A person came up with the ideas, made the design choices and tried it out. The code has automatic tests, but no professional programmer has reviewed it.

![The home page with saved setups and tracks](screenshots/home.png)

## What it does

- **Host in one click.** Save setups with your track, cars, time of day and password.
- **Join friends** from inside the app, through Content Manager.
- **Share mods.** Friends can download the mods you tick straight from your PC. Only share mods you're allowed to.
- **Proximity voice chat.** Push to talk or open mic, and you only hear players near your car.
- **In-game overlay and menu.** See who's talking, and change settings without leaving the game. You can drag both anywhere.
- **Kick, ban and change track** while the server runs.
- **Mod manager** for your cars and tracks.

| Join a friend | Voice chat | In-game menu |
|---|---|---|
| ![Join page](screenshots/join.png) | ![Voice settings](screenshots/voice.png) | ![In-game menu](screenshots/in-game-menu.png) |

## What you need

- Windows 10 or 11, 64-bit
- Assetto Corsa on Steam
- [Content Manager](https://assettocorsa.club/content-manager.html)
- Custom Shaders Patch with Weather FX on, for the time of day and the in-game menu
- [Tailscale](https://tailscale.com), recommended for playing over the internet without changing your router

## Install

1. Download `AC-Server-Host.zip` from the **Releases** page.
2. Unzip it somewhere permanent, such as Documents.
3. Open `AC Server Host.exe`. Windows may warn you, because the app doesn't have a paid Windows certificate.
4. Press the question mark on the left. The install guide checks what you still need.

## Good to know

- Voice chat has been tested with pretend players, but not yet with two real people.
- The app doesn't encrypt voices or mod downloads itself. Tailscale encrypts what goes through it.
- The app can add Windows Firewall rules, and can open router ports if you turn that on. It asks first.
- When a friend is hosting with a newer version, the app offers to update from their PC. It only accepts updates signed with the maker's key.

## Build it yourself

There's nothing to install. It uses the compiler that comes with Windows:

```powershell
powershell -ExecutionPolicy Bypass -File source\build.ps1 -Out build
```

You'll see a warning that there's no signing key. That's normal: your build works, but other people's apps won't accept it as an update.

To run the tests, you need Assetto Corsa and the mods they use, so some will fail on other PCs:

```powershell
powershell -ExecutionPolicy Bypass -File source\build.ps1 -Out test -Test
test\SelfTest.exe test voice
```

The other test parts are `tracks`, `window`, `mods`, `friends` and `share`.

## License

[MIT](LICENSE). You can use, change and share the code for free. It comes without any warranty.

This is a fan-made app. It isn't made or approved by Kunos Simulazioni, Tailscale, or the makers of Content Manager or Custom Shaders Patch. No game files or mods are included.
