# Paralives Online

**English** · [Español](README.es.md)

Play Paralives with your friends, from 2 to 4 players in the same town. Live in the same house or each in your own, with your own money, job, needs and relationships.

![Two characters at home, in a two-player session](docs/images/1-together.jpg)

> **Open beta.** Expect bugs, and back up your saves. This is an unofficial fan mod, not affiliated with the makers of Paralives. You need your own copy of the game.

## What you can do

- Share a household with the host, take over an existing one, or create your own family and buy a house.
- Give orders to your characters: cook, shower, sleep, work, talk, play cards, travel, go to the doctor.
- Build and decorate your home. The others see the changes.
- Have babies, adopt, and invite neighbours.
- Invite friends through Steam, without opening ports. Local network also works.

![The house seen from above](docs/images/3-house.jpg)

## Install

Every player needs the **same version of the mod and of the game**, on Windows.

1. Download `ParalivesOnline-<version>-Setup.exe` from [Releases](../../releases).
2. Close the game and run it. It finds Paralives and installs BepInEx 5 if you do not have it.

Windows may show "unknown publisher" because the installer is not signed. If you prefer not to run it, install the `.zip` by hand:

1. Install [BepInEx 5.4.23](https://github.com/BepInEx/BepInEx/releases) (x64, Mono) in the Paralives folder.
2. Extract the zip over the Paralives folder. You should have `BepInEx\plugins\ParalivesOnline\ParalivesOnline.dll`.

**Uninstall:** Windows Settings > Apps > Paralives Online. If you used the zip, delete `BepInEx\plugins\ParalivesOnline`.

## Play

**Host**
1. Load your game and press **F8**.
2. Click **Host this game**, then **Invite friends (Steam)**.

**Friend**
1. Stay in the main menu and accept the Steam invitation.
2. Press **F8** and choose **my own household** or **live with the host**.

On a local network, the friend types the host's address in the F8 panel (TCP port 7890). That connection has no password or encryption, so only use it on a network you trust.

Once connected, press **Enter** to chat. Each player's Steam name floats above the Para they have selected.

## Good to know

- The world lives in the host's save. When the host leaves, the session ends.
- A copy of the save is made before friends join. The last 5 are kept in `ParalivesOnline backups`, next to your saves.
- Time is shared: anyone can pause or change the speed for everybody.
- Play with people you trust. The host accepts what a guest changes in their own household, such as money.
- After a game update, wait until the mod is confirmed to work with it.

## Known limits

- It has been played by two people on two PCs. Three and four players are supported but have not been tested with real people.
- If two people build on the same lot at once, the last change wins.
- Around 22:00 game time the frame rate drops. The game does this by itself, and it is more noticeable online.
- In some of the game's pre-built houses, an order on one object may go to an identical one.

## Privacy: what the beta records

The beta records online sessions to find bugs: errors, performance, CPU, graphics card, RAM and Windows version, the orders you give, and character data that differs between PCs, which may include names and texts you wrote. It also saves the notes with a picture that you choose to send.

It does not record your Windows or Steam name, or your voice. The picture you send with a note is your screen, so it shows player names and the chat. **Nothing is uploaded to the internet.** A guest's record goes to the host's PC, and you can turn that off in the F8 panel before joining. Details in [BETA.txt](docs/BETA.txt).

## Report a bug

1. During the game, press **F8**, describe the problem and click **Send note with a picture**.
2. Afterwards, the host opens F8 in the main menu and clicks **Open the reports folder**.
3. Open an [issue](../../issues) with the mod version, what happened and whether you were host or guest.

An issue is public. Look through a report before attaching it, because it may contain your characters' names, your texts and pictures.

## Development

Build and test instructions, in Spanish: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md). This repository contains no game code or files, except for the Paralives art in the installer pictures and the screenshots.

## Credits

Uses [BepInEx](https://github.com/BepInEx/BepInEx) and [HarmonyX](https://github.com/BepInEx/HarmonyX). Installer made with [Inno Setup](https://jrsoftware.org/isinfo.php). Third-party licenses: [THIRD-PARTY.txt](installer/THIRD-PARTY.txt). Paralives and its art belong to their owners.

## License

The mod's code is under the [MIT license](LICENSE): you can use, change and share it if you keep the notice. It does not cover Paralives art or screenshots.
