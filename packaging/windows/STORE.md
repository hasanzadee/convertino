# Convertino in the Microsoft Store

What the Store takes, what the package does differently, and the steps for the owner. The Microsoft pages linked here were read on 25 December 2026; they change, so look again before submitting.

**State:** on 28 December 2026 the 1.8.0 package was signed with a test certificate and installed on a throwaway Windows Server 2025. It started, converted a picture, `convertino` worked in a terminal, uninstalling left nothing behind, and the App Certification Kit said PASS (its optional check "Blocked executables" notes that Convertino can start other programs). [Not tested yet](#not-tested) lists the rest. The texts for the listing are in [listing.md](listing.md).

## Which kind of listing

| | MSIX (this one) | EXE or MSI |
|---|---|---|
| Signing | The Store signs it. No certificate needed. | You sign the installer and every program file in it, with a certificate from Microsoft's Trusted Root Program. |
| Hosting | Microsoft | Your own https address with the version in it; the file behind it may never change |
| Updates | The Store | Your own updater |

Convertino has no code-signing certificate, so MSIX is the way in. Sources: [MSIX requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/app-package-requirements), [EXE and MSI requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/app-package-requirements).

## The account

Open it at [storedeveloper.microsoft.com](https://storedeveloper.microsoft.com). Microsoft says both kinds are free when started there; other ways in still lead to an older sign-up that charges a fee ([how to open an account](https://learn.microsoft.com/en-us/windows/apps/publish/partner-center/open-a-developer-account)).

| | Individual | Company |
|---|---|---|
| For | A person, not as part of a trade or business | Organizations, and people acting for their business |
| Needs | A personal Microsoft account, a government ID, a selfie | A D-U-N-S number or business papers, a work email address |
| Takes | Microsoft names no time | Checked by hand, 2 to 5 business days |

An individual account can't be turned into a company account later. [Policy 10.14](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies) decides which one is right.

## Steps

1. Open the account.
2. In [Partner Center](https://partner.microsoft.com/dashboard), under **Apps and games**, create an MSIX app and reserve the name **Convertino**. If it's taken, reserve another and pass that as `-DisplayName`: the two have to match.
3. Open **Product identity** (Microsoft's pages also call it "View app identity details") and copy the three values.
4. Build, with those values exactly as shown:

   ```powershell
   dotnet publish src/Convertino.Windows -c Release -r win-x64 --self-contained -o dist/win-x64
   powershell -ExecutionPolicy Bypass -File packaging/windows/build-msix.ps1 `
     -Name '<Package/Identity/Name>' -Publisher 'CN=<…>' -PublisherDisplayName '<…>'
   ```

   The result is `dist\msix\Convertino-<version>-x64.msix`, not signed. Without the three values the script builds one with made-up names, marked `-placeholder`, only for looking at.

5. Try it on a computer or virtual machine kept for tests, not on your own: see [Not tested](#not-tested).
6. Start a submission and upload the `.msix` under **Packages**.
7. Under **Submission options**, explain `runFullTrust` (text below). Asking for it makes the first review longer.
8. Fill in the listing:
   - A description in each of the 11 languages the package names. Begin it with what Convertino needs from elsewhere: ffmpeg for video and audio, Microsoft Office or LibreOffice for some documents (policy 10.2.4).
   - Say in the description that Convertino can run plugins, and that its catalogue downloads them when asked (policy 10.2.2, see below).
   - At least one PNG screenshot of 1366 × 768 or larger; four or more are recommended. `dist\msix\store-tile-300.png` is the 300 × 300 tile. ([images](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/screenshots-and-images))
   - At most 7 search terms.
   - A privacy policy address. It's required for this kind of app even if nothing is collected (policy 10.5.1). It's <https://hasanzadee.github.io/convertino/privacy.html>; keep it in step with every place Convertino connects to.
   - If the version has features that answer with generated text or pictures, tick live generative AI and offer a way to report bad answers (policy 11.16).
9. Fill in the age rating questions and submit.

For the next version, build again with the same three values and a higher version. The Store wants the fourth number of a version to be 0 and the first not to be 0; the script turns 1.8.0 into 1.8.0.0.

### Text for runFullTrust

> Convertino is a desktop app (WPF, .NET) and runs as a normal desktop process. It shows its menu over other windows while the user drags a file and listens for its shortcut keys, reads the files the user drops and writes the results beside them, and starts tools the user has installed, such as ffmpeg or an office suite. An app container allows none of this. It doesn't ask for administrator rights, installs no service or driver and loads nothing into other programs.

[`runFullTrust`](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/app-capability-declarations) is the only capability in the manifest.

## What this copy does differently

The app finds out whether its own program folder belongs to a package ([`Packaged.cs`](../../src/Convertino.Core/Services/Packaged.cs)). A package can't do some of what the normal copy does, because Windows gives it [its own registry and AppData](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-behind-the-scenes) and a read-only program folder.

| | Normal copy | Store copy |
|---|---|---|
| Settings | `%APPDATA%\Convertino` | `%LOCALAPPDATA%\Packages\<package>\LocalState\Convertino`, removed with the app |
| Updates | Asks GitHub if you allow it, then replaces itself | Only through the Store. The question, the switch and the self-update are gone. |
| Start with Windows | `Run` key in the registry | [Startup task](https://learn.microsoft.com/en-us/uwp/api/windows.applicationmodel.startuptask) from the manifest, off until switched on. If the user switched it off in Windows' settings, only they can switch it on again; the panel says so. |
| Right-click menu in Explorer | Registry entries | Not there: Explorer wouldn't see them |
| Send to | Shortcut made by `install.ps1` | Not there. **Open with → Convertino** opens the flower instead. |
| `convertino` in a terminal | Full path needed | Works by itself (app execution alias) |

### With a normal copy installed too

- **Settings:** the first time it starts, the Store copy copies the normal copy's settings, recipes, plugins, signatures and keys. AI models (large) and the log stay behind. The normal copy's folder isn't changed, and after that each copy has its own. If a file is in use, nothing is copied and the Store copy starts with its own settings; it tries again at the next start when no Convertino is running. It then adds and never overwrites: recipes, commands, watched folders and days of activity one by one, a plugin or any other file whole or not at all, and a setting only if it wasn't changed in the Store copy meanwhile. The panel names what wasn't taken over.
- **Two running at once:** both use the same lock, so the second one started doesn't stay. It opens the first one's panel. Only the Store copy knows that Windows started it at sign-in and then leaves quietly; so if both start with Windows and the normal copy comes second, the panel opens at sign-in until one of them is uninstalled.
- The Store copy can't uninstall the normal one or stop it from starting with Windows. It says once that there are two and opens Windows' list of apps.

### Left out on purpose

- **An entry in Windows 11's short right-click menu** needs a [COM component](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-extensions) (`IExplorerCommand`) written for it.
- **A share target** could be added, but can't be tried without installing the package, and "Open with" covers the same need.
- **`unvirtualizedResources`**, which would switch the private registry and AppData off, is another restricted capability to justify. Nothing here needs it.
- **Font files** aren't under "Open with": Windows doesn't let packages register `.ttf` and the like.

## Risks in the review

- **Plugins.** [Policy 10.2.2](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies) is against downloaded code that changes what an app was described to do; 10.1.5 allows add-ons that the user agrees to. Plugins that do more of what Convertino already does, described in the listing, should fit, but the reviewer decides. If they refuse, build with `-NoPluginCatalogue`: the catalogue is gone and plugins from a file still work.
- **Windows in S mode** doesn't allow PowerShell, which most plugins use on Windows. The rest of the app doesn't depend on it.

## Not tested

None of this can be tried without installing the package, which needs a certificate the computer trusts or developer mode. On a test machine, not your own:

1. Sign a copy with a test certificate, trust that certificate there, and install it.
2. Run the [Windows App Certification Kit](https://learn.microsoft.com/en-us/windows/uwp/debug-test-perf/windows-app-certification-kit) on it again for a new version.
3. Check:
   - start, drag a file, tap Shift, convert
   - "Start with Windows" on, sign out and in; then off in Task Manager, and what the panel says
   - Open with → Convertino, with one file and with several
   - a plugin, and a video with ffmpeg from winget
   - with the normal copy installed: settings taken over, no second icon after signing in
