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

## Play with friends, step by step

**Everyone** installs the app and [Tailscale](https://tailscale.com/download/windows) first. Each person signs in to Tailscale with **their own** account. Tailscale connects your PCs, so nobody has to change their router.

### If you're hosting

1. Open your [Tailscale machines page](https://console.tailscale.com/admin/machines).
2. Find your PC in the list, open the **⋯** menu next to it and choose **Share**.
3. Copy the invite link and send it privately to your friend. Anyone who has the link can use it, so don't post it in public. For more than one friend, choose **Reusable link**.
4. In AC Server Host, pick a setup and press **Start server**. Say yes if it asks about the firewall.
5. On the live page, tick the mods your friends may download.
6. Press **Copy invite message** and send it to your friend. If you set a password, make sure they have it.
7. Keep the app open while you play. The server stops when you close it.

The Tailscale invite and the join link are **two different links**. Your friend needs both, but the Tailscale invite only once.

### If you're joining

1. Open the **Tailscale invite** in your browser, sign in with your own Tailscale account and accept it.
2. Check that Tailscale is connected (its icon is near the clock) and that your friend's PC is in your Tailscale list.
3. Open AC Server Host and go to **Join a friend**. Your friend's server shows up by itself while it's running.
4. If it doesn't show up, paste the join link under **Got a link?** and press **Join**.
5. If you see **Install mods**, press it. You need the same track and cars as the host.
6. Press **Join** and type the server password if it asks.
7. Content Manager opens. Pick a car and press **Join** there.

### If it says "No server answered there"

Check these in order:

1. **Is the server running?** The host's app must be open, with the server started.
2. **Is Tailscale connected on both PCs?**
3. **Did the friend accept the Tailscale invite?** The host's PC must be in the friend's Tailscale list. If it isn't, open the invite again with the same account you use in the Tailscale app.
4. **Is it the right link?** Use **Link for friends (Tailscale)**. The link for someone in your house only works on the host's home network. If the host turned Tailscale on after starting the server, stop the server, start it again and send the new link.
5. **Is the address the same?** If the friend's Tailscale list shows a different address for the host's PC, type that address under **Got a link?** instead.
6. **Test it in a browser.** The friend opens `http://100.x.y.z:8081/INFO`, with the host's Tailscale address in place of `100.x.y.z`. If text with the server's name shows up, the connection works. If it never loads, go back to step 1.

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
