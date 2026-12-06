# Getting started

*For players. Describes the Conjunction launcher 0.12.x on Windows. About 15 minutes, most of it copying KSP.*

> **In testing:** this guide follows the launcher that ships with the first beta release. Until that release is out,
> the launcher has to be built from source ([building.md](dev/building.md)).

This page takes you from nothing to flying on a friend's server. Each step shows what you should see. If something
looks different, the [troubleshooting](#troubleshooting) list at the end covers the usual causes.

- [What you need](#what-you-need)
- [Step 1. Download the launcher](#step-1-download-the-launcher)
- [Step 2. Make a KSP just for Conjunction](#step-2-make-a-ksp-just-for-conjunction)
- [Step 3. Point the launcher at it](#step-3-point-the-launcher-at-it)
- [Step 4. Install Conjunction](#step-4-install-conjunction)
- [Step 5. Add your server](#step-5-add-your-server)
- [Step 6. Join](#step-6-join)
- [Step 7. Enter the universe](#step-7-enter-the-universe)
- [Troubleshooting](#troubleshooting)

---

## What you need

- **Kerbal Space Program 1.12.5** that you own, from Steam, GOG or the KSP Store. The expansions (Making History,
  Breaking Ground) are optional; a server that needs one says so.
- **Windows 10 or 11**, 64-bit, with room for a second copy of KSP.
- From the person who runs the server: its **address** (for example `kerbals.example.net` or a playit.gg address),
  and its **password** if it has one.

You do not need to install any mods yourself. The launcher does that.

## Step 1. Download the launcher

1. Open the [Releases page](https://github.com/SpaceODY/Conjunction/releases) and download `ConjunctionLauncher.exe`
   from the newest release. It is one file; there is nothing to unzip.
2. Run it.
3. If Windows says *Windows protected your PC*, choose **More info**, then **Run anyway**. The launcher is new and not
   yet code-signed, so Windows does not recognise it.

The first time it opens, the launcher shows a short privacy notice: what a server you join can see about you, where
mods are downloaded from, and where your files are kept. Nothing is saved before you choose. The full text is in the
[privacy notice](../PRIVACY.md).

- **Accept:** your settings, server list and identity key are kept in your Windows user folder, so they survive
  reinstalling KSP. Most players pick this.
- **Decline:** the launcher offers to keep everything inside your Conjunction KSP folder instead
  (`GameData\Conjunction\PluginData`), and nothing anywhere else on your PC. If you then delete that KSP folder, your
  identity key goes with it, so back it up first. If you do not want that either, press **Exit**: Conjunction cannot
  play online without a name and an identity key.

You can move your data either way later under **About and privacy**, which also has **Open data folder**.

![The launcher's first-run privacy notice](img/launcher-privacy.jpg)

## Step 2. Make a KSP just for Conjunction

Conjunction runs in **its own copy of KSP**, never in the one you play single-player in. The launcher adds and removes
mods in that copy as you move between servers, and Conjunction changes how saves and time work.

- **Steam:** in Steam, right-click Kerbal Space Program, then **Manage** > **Browse local files**. Go up one folder and
  copy the whole `Kerbal Space Program` folder to a new place, for example `Documents\KSP Conjunction`.
- **GOG or KSP Store:** install KSP 1.12.5 again into a new folder, or copy the folder you already have.

![Setup step 1 in the launcher: make a KSP just for Conjunction](img/launcher-setup-1.jpg)
*Setup, step 1 of 3. Press Next: choose the folder once your copy is done.*

## Step 3. Point the launcher at it

Press **Choose KSP folder** and pick `KSP_x64.exe` inside the copy you just made. The launcher checks it: you should
see a tick next to *KSP 1.12.5*. A note about expansions is only information.

![Setup step 2 in the launcher: the chosen KSP passes the version check](img/launcher-setup-2.jpg)
*Setup, step 2 of 3. The launcher only shows the end of the folder path.*

## Step 4. Install Conjunction

Press **Install**. The launcher puts Conjunction into that KSP's `GameData` folder, and downloads the two mods it needs,
Harmony and ModuleManager, from their authors' own sites through [CKAN](https://github.com/KSP-CKAN/CKAN)'s open mod
index. Servers and other players never send you files.

![Setup step 3 in the launcher: install Conjunction, Harmony and ModuleManager](img/launcher-setup-3.jpg)
*Setup, step 3 of 3.*

Leave **Add the launcher to the Start menu** ticked. The launcher then copies itself into your Windows user folder
(no admin rights needed), and from then on you start it from the Start menu as **Conjunction**. You can delete the
file you downloaded. To remove the launcher later, use Windows **Settings** > **Apps**; that never touches your KSP.

When setup is done you see the main window. Type your **player name** at the top left: other players and servers know
you by it, and a server remembers it, so pick one you will keep.

## Step 5. Add your server

1. Press **Add server**.
2. **Name:** anything you like; it is only shown in your list.
3. **Address:** what your host gave you. Add `:port` at the end only if it is not the usual `7654`, for example
   `kerbals.example.net:7700`.
4. **Password:** only if the server has one. It is kept on your PC.
5. Press **Save server**.

The server appears under the **Saved** tab with its player count and a signal meter for your connection. Addresses are hidden
unless you press **Show addresses**, so the window is safe to show on stream. **Public** lists servers whose hosts chose to list them, and **Recent** shows the ones you joined lately.

Click a server to open its details: game mode, version, mods and the limits on what you can build there (parts per vessel,
vessels and parts per player, launch rate, debris cleanup and more). Click its arrow to fold it again.

![The launcher's server list with one server online](img/launcher-servers.jpg)

## Step 6. Join

Pick the server and press **Join server**. The launcher compares your KSP with the server's list of mods:

- **Everything matches:** press **Start KSP**.
- **Something is missing:** the launcher lists it. Press **Install mods** and it downloads each mod from its author's
  own site, checks it, and installs it into your Conjunction KSP. Mods only another server uses are taken out, so each
  server gets exactly what it needs.
- **An expansion is needed:** use **Import DLC** on the left. It copies the expansion from the KSP you already own.
  Nobody may share the expansions, so the launcher cannot download them.

![Joining a server: the launcher offers to install the missing ModuleManager](img/launcher-install-mods.jpg)
*The mod check. Show all lists every mod and its state.*

## Step 7. Enter the universe

KSP starts. It takes a while the first time. The launcher hides while KSP runs and comes back when you close the game
(you can turn this off under **About and privacy**).

1. The main menu shows your server's name, players online and ping under the KSP logo. Press **Enter Universe**
   (it replaces *Start Game*). You join the server you picked in the launcher and land in its Space Center. There are no local saves in Conjunction: the universe lives on the server.
   **Return to Launcher** (in place of *Quit*) closes KSP and brings the launcher back.

   ![The main menu with Enter Universe and the server line](img/ingame-main-menu.jpg)

2. **The first time on a server**, a *Choose your nation* popup appears at the Space Center: **found a nation** (pick
   a name and a colour) or **join one** a friend already founded. Funds, science and the tech tree are shared within a
   nation. Only the server's owner can move you to another nation later, so agree with your friends first. *Later*
   puts it off; the choice is also in the Administration building.
3. Press **`** to chat. The **Sync** button beside the time-warp control lists the other players and how far ahead or
   behind you they are. The Conjunction window (toolbar button or **F8**) shows who is online and holds your options.

That is it. Build something and fly. The [Player guide](player-guide.md) explains what is different from single-player:
your own clock and ghosts, flying near other players, permissions on vessels, and *Restart Flight* in place of
*Revert*.

[Where things are](player-guide.md#where-things-are) in the Player guide lists where Conjunction put each feature in
KSP's own screens.

---

## Troubleshooting

| You see | What to do |
|---|---|
| *Please start KSP from the Conjunction Launcher* on the main menu | KSP was started from Steam or its own exe. Close it, open **Conjunction** from the Start menu and use **Join server** |
| The launcher will not accept your KSP folder | Choose `KSP_x64.exe` inside the copy, and check the copy is KSP **1.12.5** (the version is in `readme.txt` in the KSP folder) |
| The server shows *Offline* | The server is not running, or the address or port is wrong. Check both with your host. **Refresh** asks again |
| *Password* next to the server | It needs a password. Choose **Edit** and type it |
| *Other version* next to the server | You and the server run different Conjunction versions. Update the launcher, or ask the host to update the server |
| Refused with *name in use* | Someone already plays under that name on this server. Pick another name, or if it is yours from another PC, see [Your identity](player-guide.md#4-your-identity) |
| A mod download fails | Press **Join server** again. If it keeps failing, the mod's own site may be down for a while |
| Your antivirus removes the launcher or a mod | Restore it and add an exception for the launcher folder and your Conjunction KSP folder |
| You lose connection while flying | Keep flying. Conjunction reconnects by itself and repairs any differences |

Still stuck? Open a [bug report](https://github.com/SpaceODY/Conjunction/issues/new/choose) and follow
[Reporting a problem](player-guide.md#9-reporting-a-problem) in the Player guide.

**Esc → Report an Issue...** (in flight or at the Space Center) saves a diagnostics zip with names, addresses, paths
and passwords removed, ready to attach to the bug report, and opens the prefilled form.
