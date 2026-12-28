# Install and get started

WidgetRail runs on Windows 10 build 19041 or newer and Windows 11, on x64 systems.
Open the overlay with a controller, keyboard or mouse.

## Choose an edition

**[Download WidgetRail for Windows x64](https://github.com/sandwi-dev/WidgetRail/releases/download/v0.1.0-preview.52/WidgetRail-0.1.0-preview.52-win-x64-setup.exe)**

The standard **Production** installer includes nine starter widgets, including
Audio Mixer, Capture Library and Browser. Choose [Bare](https://github.com/sandwi-dev/WidgetRail/releases/download/v0.1.0-preview.52/WidgetRail-Bare-0.1.0-preview.52-win-x64-setup.exe)
to start with Settings and WidgetRail Catalogue only. Install optional widgets
in either edition through Catalogue. You do not need to download individual
widget files from the [release page](https://github.com/sandwi-dev/WidgetRail/releases).

Both editions include the `wrail` CLI and widget templates and share your
WidgetRail data. Installing the other edition replaces your current edition.

## Verify your download

These preview installers are unsigned. [Microsoft Defender SmartScreen](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
may warn that Windows does not recognize the app or its publisher. WidgetRail
checks signatures on widget packages separately.

1. Confirm you downloaded the installer from **github.com/sandwi-dev/WidgetRail**.
   Open [SHA256SUMS.txt for preview.52](https://github.com/sandwi-dev/WidgetRail/releases/download/v0.1.0-preview.52/SHA256SUMS.txt).
   For another version, use the file from that same release.
2. In File Explorer, open the folder containing your installer. Type
   `powershell` in the address bar and press Enter.
3. Run the command for your edition. For a different version, substitute the
   exact downloaded filename.

   **Standard**

   ```powershell
   (Get-FileHash -Algorithm SHA256 -LiteralPath '.\WidgetRail-0.1.0-preview.52-win-x64-setup.exe').Hash
   ```

   **Bare**

   ```powershell
   (Get-FileHash -Algorithm SHA256 -LiteralPath '.\WidgetRail-Bare-0.1.0-preview.52-win-x64-setup.exe').Hash
   ```

4. Compare all 64 characters with the entry for that exact filename. Uppercase
   and lowercase letters are equivalent. **If the entry is missing or the
   values differ, do not run the installer.** Download it again from the
   official release or report the mismatch.

A matching [SHA-256 hash](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.utility/get-filehash)
confirms the downloaded bytes match the published checksum. A checksum from the
same release cannot independently establish the publisher’s identity. Leave
Windows protections enabled and stop if you are unsure about the source.

## Install

1. [Verify the installer](#verify-your-download), then quit any running copy of WidgetRail.
2. Run setup for your Windows account. Choose whether to check for updates
   automatically. You still choose when to download and install them.
3. Review **Start WidgetRail when I sign in**. It starts off on a new install.
   You can change it later in [General](#start-at-sign-in).
4. Open **WidgetRail** from the Start menu.

Setup includes private .NET base and Windows Desktop runtimes. You do not need
the .NET SDK. Setup checks GameInput and WebView2 and installs them if needed.
GameInput may ask for administrator approval. A missing WebView2 runtime
requires an internet download. Browser-based services can use WebView2.
Music Library and Media Player use native playback.

If Microsoft's GameInput update becomes stuck, restart Windows normally and run
setup again. See [Troubleshooting](troubleshooting.md) for more help.

## Open the overlay

Press **Shift + F1** to open or hide WidgetRail on a new profile. You can
change or disable it in **Settings → Controllers → Overlay keyboard shortcut**.
Updates keep your existing shortcut, including an earlier choice to leave it off.

On a controller, press **View + Menu** together. You can also choose **Guide**
in **Settings → Controllers → Controller shortcut** to use Xbox Guide or PlayStation PS.

You can also click the WidgetRail icon in the Windows notification area to open
the overlay. Right-click it for **Open WidgetRail**, **Restart**, **Restart
silently**, and **Quit**. Restart opens the overlay again; Restart silently keeps
it hidden until you open it. Windows may put the icon under **Show hidden icons**.

The welcome tour shows how to open widgets, use shortcuts and find the
Catalogue. Press **X** or **F8** to advance, or **B** or **Esc** to close it.
You can replay it from **Settings → Introduction**.

The row of icons inside the overlay is the **rail**. Select an icon to open its
widget. **B** closes a menu or goes back within a widget. At the widget root it
opens the radial chooser. The controller guide between the rail and the widget
shows what you can do with the current selection. [Learn the controls](controls.md).

## Try one useful action

With the **standard installer (Production)**, Settings can open while WidgetRail
adds the starter widgets to the rail. Give **Audio Mixer** a moment to appear.
It’s already included. You’ll review its access the first time you use it.

In **Bare**, open **WidgetRail Catalogue → Browse → Audio Mixer**. Choose
**Download for review**, then **Review installation**. Scroll down to read the
required and optional permissions before choosing **Install widget**.

1. Start audio in a game or another app, then open **Audio Mixer** on the rail.
2. If you see **Review mixer access**, select it and read the requested
   permissions. Choose **Allow** to continue. If you chose **Deny** earlier,
   you can review access again from the same button.
3. In [Audio Mixer](widget-gallery.md#audio-mixer), scroll to **Applications**
   and lower the slider under the game’s name. If music is playing in another
   app, its volume should stay the same. **Master output** changes the volume
   for every app on that output.
4. Press your opening shortcut again to return to the desktop or game.

## Start at sign-in

In an installed copy, open **Settings → General → Startup** and choose a mode
under **Start WidgetRail when I sign in**. Changes apply
to the next sign-in. You can change modes without reinstalling.

| Mode | When WidgetRail starts |
| --- | --- |
| **Off** | Open it manually. This is the default on a fresh installation. |
| **Standard** | Windows starts it with your other startup apps. The installer checkbox selects this mode on a fresh install. |
| **Early** | Task Scheduler requests a start at sign-in, with no added delay. Windows still controls the timing. |

Both automatic modes start quietly. Use your shortcut or the tray icon to open
the overlay. Early uses your signed-in account at normal priority and stores no
password. The controller and other Windows services may still be initializing.
If the status says **Disabled in Windows**, check the startup entry in Windows.
[Startup troubleshooting](troubleshooting.md#widgetrail-no-longer-starts-when-i-sign-in)

## Recommended Windows settings

For a comfortable controller setup:

- **Automatically hide the taskbar:** on Windows 11, open Settings → Personalization → Taskbar → Taskbar behaviors. On Windows 10, use the taskbar's desktop-mode auto-hide setting. This leaves more room for WidgetRail near the screen edge.
- **Xbox full-screen experience / Xbox mode:** [Exclusive control pauses automatically](known-limitations.md#xbox-mode) on supported builds. Use the Windows desktop for controller remapping.
- **Game Bar controller shortcut:** in Windows Settings → Gaming → Game Bar, turn off **Allow your controller to open Game Bar**.
- **View + Menu emulation:** if Windows offers **Use View + Menu as Guide button in apps** (shown with button icons), turn it off. Windows otherwise translates the combination into a Guide event before WidgetRail receives it. This is separate from allowing the controller to open Game Bar.
- **WidgetRail opening shortcut:** in WidgetRail Settings → Controllers, set **Controller shortcut** to **Guide**. Use the Xbox Guide button or PlayStation PS button to open and close WidgetRail. This reduces conflicts with games that use View and Menu.
- **Borderless windowed games:** start with this display mode when using the overlay or pinned video. Exclusive fullscreen can hide desktop overlays.

These choices are optional. WidgetRail does not change these Windows settings for you.

## Enable the features you want

1. Open **Settings → Widgets** and select a widget you want to use. Optional widgets,
   including those preinstalled by Production, request permission when a feature
   needs it. Review or revoke access in **Permissions & configuration**. A changed
   package may request access again. Enable the widget if it is disabled.
2. Choose **Disable widget** for widgets you do not need. They leave the rail
   and can be enabled again later. Settings stays enabled.
3. Open Settings on the display you want to customize. In **Appearance →
   Layout**, set **Overlay alignment** and **Rail and dock edge**. Each display
   remembers its own layout.
4. To use the desktop dock, go to **Settings → Appearance → Rail and dock**,
   choose **Configure…** beside **Desktop dock (preview)** and turn it on.
   Close the overlay and pause the pointer at the selected screen edge.
   Windows taskbar auto-hide is optional. See [Customization](customization.md).

Install [Spotify](../../samples/SpotifyWidget/README.md),
[YouTube Music](../../samples/YtMusicWidget/README.md),
[YouTube Video](../../samples/YouTubeWidget/README.md) and
[Playnite Library](../../samples/PlayniteLibraryWidget/README.md) from Catalogue
when you want them. Follow their setup guides for accounts and integrations.

## Updates

For WidgetRail itself, open **Settings → About & troubleshooting → App updates**,
choose **Download update**, then **Install and restart**. If WidgetRail offers
**Open interactive setup** instead, choose it and confirm the prompt.
Have a mouse and keyboard available for setup and Windows approval prompts.
See [App updates](../reference/app-updates.md) for checks, preserved settings and
failure recovery. You can also run a newer installer manually.

For widgets, open **Catalogue → Updates**. Update individually or choose
**Update all**. If more than 16 updates are available, use **Update next 16**
and repeat for the remaining widgets. To update from a local file, select
the widget under **Settings → Widgets**, choose **Update from file** and
select its newer `.wrwidget` package.

Routine signed updates from the same verified publisher preserve enabled state,
saved settings and existing permission decisions. Review any new permissions
and full-access requests. Some integrations store credentials separately.
If WidgetRail reports a publisher change, keep your installed copy and
check with the publisher before proceeding. See [Managing widgets](customization.md#manage-widgets).

**Upgrading from preview.49 or earlier?** Preview.50 introduced a separate
signed widget catalogue. You may need to reinstall add-ons, grant permissions,
restore shortcuts or sign in again. [Review the upgrade notes](../releases/0.1.0-preview.50.md)
before removing any old packages.

## Uninstall

Quit WidgetRail, then uninstall it through Windows Settings → Apps. The uninstaller
asks whether to keep your data or delete it. **Keep data is the default.**
Deletion applies to WidgetRail data shared by this account, including development copies.
Shared Microsoft runtimes and optional controller drivers are not removed.

To remove the saved-data folder manually later, press Win+R, enter `%LOCALAPPDATA%`,
and delete only the `WidgetRail` folder. Temporary files are under `%TEMP%\WidgetRail`.
Close every WidgetRail copy first. To also unregister its Windows sandbox profiles,
reinstall and choose the uninstaller's delete-data option.

Credentials stored in Windows Credential Manager are kept, including provider
and add-on credentials. Full-access add-ons can also store data outside WidgetRail's
folders. Follow their instructions for any additional cleanup.
