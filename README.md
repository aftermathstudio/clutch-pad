<p align="center"><img src="docs/icon.png" width="110" alt=""></p>

<h1 align="center">Clutch Pad</h1>

<p align="center">Turn a spare tablet into a live Counter-Strike 2 and Discord panel.<br>
Free, open source, and nothing leaves your home network.</p>

![A live match on the tablet: score, round clock, health, weapon, map and the Discord call](docs/match.jpg)

## What it does

- **Follows your match by itself.** Score, round clock, round history, health, armor, money, weapon and grenades. A new match needs no taps.
- **Pulses red while the bomb is planted.**
- **Shows the map from above,** large with one tap.
- **Runs your Discord call.** See who is talking, set the volume of each friend, mute, deafen, leave and join again.
- **Mixes your sound.** Separate sliders for CS2, Discord and the whole PC, and a switch for your microphone.
- **Celebrates.** Full-screen moments for a win, a loss and an MVP round.
- **Keeps your stats.** Win rate, kills per death, headshots, your last 10 results and every map you play.

Works on an iPad, an Android tablet or a phone. There is nothing to install on the tablet, it only needs a browser.

| Bomb planted | Between matches |
| --- | --- |
| ![The score bar turns red](docs/bomb.jpg) | ![Overall stats and maps](docs/stats.jpg) |
| **Victory** | **MVP** |
| ![Victory screen with confetti](docs/victory.jpg) | ![MVP banner](docs/mvp.jpg) |

The names and numbers in these pictures are invented. They come from the demo that is built into the app.

## Install

You need Windows 10 or 11 (64-bit), CS2 from Steam, and a tablet on the same network as the PC.

1. Download **ClutchPad.exe** from the [latest release](../../releases/latest) and put it in a folder where it can stay, for example `Documents\Clutch Pad`.
2. Open it. There is no installer.

Windows may say "Windows protected your PC", because the file is not signed with a paid certificate. Choose **More info**, then **Run anyway**. To be sure that your download is the original, compare it with the SHA-256 in the release:

```powershell
Get-FileHash .\ClutchPad.exe
```

You can also [build it yourself](#build-it-yourself).

## Connect your tablet

<img src="docs/window.png" width="420" align="right" alt="The Clutch Pad window with a QR code">

1. In the Clutch Pad window choose **Allow on my network**. Windows asks for permission once.
2. Scan the QR code with the camera of the tablet. Or open the address under it in the browser of the tablet and type the 6 digits.

**iPad and iPhone:** the page first shows how to add Clutch Pad to your Home Screen: **Share**, then **Add to Home Screen**. Open it from there and it runs full screen. If it asks for a code, type the one in the window.

**Android:** it connects at once. Tap the small square beside the clock for full screen.

The code works once and for 10 minutes. **New code** gives you another one. After that the tablet stays connected, also after a restart.

**Keep the screen on:**

- iPad: Settings, Display & Brightness, Auto-Lock, **Never**.
- Android: Settings, Display, Screen timeout, the longest time.

<br clear="right">

## Counter-Strike 2

There is nothing to set up. Clutch Pad finds your game and adds a small file that tells CS2 to send it the state of your match. **If CS2 was open when you started Clutch Pad for the first time, close it and start it again once.**

Want to see the tablet at work without playing? Tick **Show a demo match on the tablet**.

## Discord (optional, about 2 minutes)

Discord only opens voice control to apps that you made yourself. So you make a free one, once. The same steps are in the Clutch Pad window under **Set up Discord**.

1. Open the [Discord developer page](https://discord.com/developers/applications) and sign in. Choose **New Application**, type any name, for example `My Pad`, and choose **Create**.
2. In the menu on the left choose **OAuth2**. Under **Redirects** choose **Add Redirect**, type exactly `http://127.0.0.1` and choose **Save Changes** at the bottom.
3. On the same page copy the **Client ID** into Clutch Pad.
4. Beside **Client Secret** choose **Reset Secret**, confirm it, and copy the secret into Clutch Pad.
5. Keep the Discord program open on your PC and choose **Connect**. Discord shows a window: choose **Authorize**.

<img src="docs/discord.png" width="420" alt="The Discord steps in the Clutch Pad window">

Treat the Client Secret like a password. Clutch Pad stores it encrypted for your Windows account and sends it only to Discord.

## If something does not work

| What you see | What to do |
| --- | --- |
| The tablet cannot open the address | Both have to be on the same network. Guest Wi-Fi and a VPN on either device block it. |
| The address starts with the wrong numbers | Your PC has several networks. Quit Clutch Pad, open `%APPDATA%\ClutchPad\settings.json` and set `"Address"` to the right one, for example `"192.168.1.20"`. |
| "This code has ended" | Choose **New code** in the window. |
| "CS2 is open. No match data yet" | Close CS2 and start it again once. It only reads its settings when it starts. |
| No CS2 or Discord slider | They appear when the program has played a sound. |
| Discord's website says 401 when you create the app | Your sign-in has expired. Reload the page, sign in again and repeat the step. |
| `Missing "redirect_uri"` or `Invalid redirect_uri` | The redirect of step 2 is missing or different. It is `http://127.0.0.1`, with no slash at the end, and needs **Save Changes**. |
| "Discord refused the sign-in" | The Client Secret is wrong or was reset later. Make a new one and paste it. |
| Discord's window never appears | Open the Discord program itself, not its website, and bring it to the front. |

The log is in `%APPDATA%\ClutchPad\clutchpad.log`.

## Fair play

Clutch Pad only uses [Game State Integration](https://developer.valvesoftware.com/wiki/Counter-Strike:_Global_Offensive_Game_State_Integration), the feed that Valve built into the game for tools like this one. It does not read the memory of the game, does not change it and does not press any key in it.

That also sets its limits. CS2 does not tell a player's own tools these things, so Clutch Pad cannot show them:

- where players are, or how many are alive
- the scoreboard of other players
- your rank, your damage, or the map vote
- the round clock: Clutch Pad counts it itself, so it can be a second off

Leagues and platforms other than Valve's own matchmaking have their own rules. Check them before you use any extra tool there.

## Privacy

- No account, no tracking and no server on the internet. The only outside connection is to Discord, and only if you set that up.
- Only tablets that you paired get in, and only from your own network. The link between PC and tablet is not encrypted, so use it at home and not on public Wi-Fi.
- Settings, matches and pictures are in `%APPDATA%\ClutchPad`.
- The map pictures are copied from your own installed game. They belong to Valve and are not part of this project.

## Remove it

1. Untick **Start with Windows**, then right-click the icon beside the clock and choose **Quit**.
2. Delete `ClutchPad.exe` and the folder `%APPDATA%\ClutchPad`.
3. Delete `gamestate_integration_clutchpad.cfg` from `Counter-Strike Global Offensive\game\csgo\cfg`.
4. Remove the firewall rule, in a terminal that runs as administrator: `netsh advfirewall firewall delete rule name="Clutch Pad"`

## Build it yourself

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
.\build.ps1
```

This runs the tests and writes `dist\ClutchPad.exe`.

| Folder | What is in it |
| --- | --- |
| `src/ClutchPad/Game` | Match tracking, statistics, pictures from the game files |
| `src/ClutchPad/Discord` | The connection to the Discord program |
| `src/ClutchPad/Audio` | Volume and microphone |
| `src/ClutchPad/Server` | Pairing, network rules and the web server for the tablet |
| `src/ClutchPad/web` | The page on the tablet, in plain HTML, CSS and JavaScript |

Set `CLUTCHPAD_DATA` and `CLUTCHPAD_PORT` to run a second copy with its own settings. Ideas, bug reports and pull requests are welcome.

## License

[MIT](LICENSE). The QR code is made with [QRCoder](https://github.com/codebude/QRCoder) (MIT).

Clutch Pad is a fan project. It is not made, supported or approved by Valve or Discord. Counter-Strike and its artwork belong to Valve Corporation, Discord belongs to Discord Inc.
