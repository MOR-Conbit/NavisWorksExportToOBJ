# Navisworks OBJ Exporter (v18)

Exports the model (or current selection) to Wavefront OBJ + MTL.
Ribbon tab **Export to OBJ** has two buttons: **Export to OBJ** and **Export setup**.

> The code for this plugin, as well as all supporting documents, was fully AI generated and tested on an actual Navisworks installation.

License: [MIT](LICENSE).

## Build
1. **Close Navisworks.** Open `NavisWorksExportToOBJ.sln` in Visual Studio 2022 and check `NavisworksDir` in
   `ObjExporter\ObjExporter.csproj`.
2. Build the solution. This produces two things:
   - the ready-to-copy folder **`CUST.ObjExporter.bundle`** in this solution folder (`Contents\v24\ObjExporter.dll`,
     ribbon file, icons, `en-US\` copies, and `PackageContents.xml`). A copy that fails stops the build with an error.
   - the installer **`NavisworksExportToOBJ_Setup.exe`** in this solution folder. It contains that bundle folder,
     so it is one file you can hand to colleagues.

   Building the `Setup` project on its own builds the plugin first, so the installer always contains the current DLL.
   It refuses to build if the bundle has no DLL.

## Install
**Option A - the installer.** Double-click `NavisworksExportToOBJ_Setup.exe`:

| Button | What it does |
|---|---|
| Install for current user | Copies the bundle to `%APPDATA%\Autodesk\ApplicationPlugins\`. No administrator rights. |
| Install for all users | Asks for administrator permission (UAC), then copies the bundle to `C:\ProgramData\Autodesk\ApplicationPlugins\`. |
| Remove (current user and all users) | Removes the current-user copy. Only if an all-users copy exists does it ask for administrator permission to remove that one too; otherwise no prompt at all. |

After an install or a removal that really succeeded, the window closes itself (once you have dismissed the confirmation
message). It stays open when something failed, when you answered No / Cancel to a question (including the "Navisworks is
running" warning), when the administrator prompt was refused, or when there was nothing to remove.

An existing copy is replaced completely (no files of an older version stay behind). It warns when Navisworks is
running (the plugin files are locked then) and when the plugin would end up installed twice (current user AND all
users: Navisworks would load it twice), and offers to remove the other copy. The window shows where it is installed.
Your settings file is not part of the bundle and is never touched.

**Where to keep the installer.** "Install for all users" (and removing an all-users copy) starts an administrator copy
of the installer, and that copy runs in a different logon session: it cannot see your mapped network drives, so it must be
able to read the installer's folder. Keep the released installer in a folder the administrator account can read (a local
folder, or a share it has access to). Run from a mapped drive, "Install for all users" asks for network credentials and
fails. "Install for current user" and removing a current-user copy work from anywhere, because they need no administrator
session. (The same applies to starting it from a cmd window whose current folder is a mapped drive.)

**Option B - by hand.** Copy the whole `CUST.ObjExporter.bundle` folder to `%APPDATA%\Autodesk\ApplicationPlugins\`
(this user) or `C:\ProgramData\Autodesk\ApplicationPlugins\` (all users; ProgramData is hidden). Only ONE of the two.

**From cmd / scripts** (the installer also takes options):
```
start /wait NavisworksExportToOBJ_Setup.exe /user /silent
start /wait NavisworksExportToOBJ_Setup.exe /machine /silent     (UAC prompt unless already elevated)
start /wait NavisworksExportToOBJ_Setup.exe /remove /silent
NavisworksExportToOBJ_Setup.exe /?                                (all options)
```
`/silent` shows no windows and asks nothing; the result is the exit code: 0 done, 1 failed, 2 cancelled or
administrator permission refused (`start /wait` is needed in cmd, because the installer is a window program). A log of the last
runs is written to `%TEMP%\NavisworksExportToOBJ_Setup.log`.

Optional while debugging: set `DeployToUserFolder` to `true` in `ObjExporter.csproj` (or build with
`-p:DeployToUserFolder=true`) to ALSO copy the bundle to the per-user folder after every build (close Navisworks first).

## Your settings
Click **Export setup**, change the options, press **OK**. Your choices stay as they are until you change them again.

They are saved in the text file
`%APPDATA%\Autodesk\ApplicationPlugins\NavisworksExportToOBJ_UserDefaults`
- always the per-user ApplicationPlugins folder, wherever the plugin itself is installed (so it is also writable
when the plugin is installed for all users). Because it is outside the bundle folder, reinstalling or removing the
bundle does not touch it, so it also serves as a backup. The file is created the first time the plugin is used.

The file only contains the settings, one `Name: value` line each, named as in the dialog. It is not meant to be edited
(the dialog does it), but it can be opened with Notepad (right-click > Open with > Notepad; it has no extension).
It is read before every export, so a change is used straight away. A line that is not understood is reported
(with its line number) and its default is used. Deleting the file restores the defaults.

**General** - Convert Z-axis to Y-axis; Export units (scales the model from the units Navisworks reports
to the chosen unit, so importing the OBJ with that unit gives the right size); Export accuracy
(0.1 ... 0.000001 or all decimals, in export units); Including sectioning export; Include model colors in export (on: the model's colors are written to the .mtl file; off: no colors are exported - no usemtl lines and no .mtl file - so the importing program uses its own appearance).

**Export optimization** - Faster geometry verification (skip branches outside the section; verify the
result afterwards); Export vertex normals; Remove duplicate geometry.

**Developer** - Use Navisworks enumeration (testing only, slow); Write progress log
(`%TEMP%\ObjExporter_progress.log`); Write section diagnostics on empty exports
(`<export name>.sections.json` next to the OBJ, only when a section left nothing);
Flip section exclusion side (section planes only; OFF is the standard and matches what Navisworks shows - switch it on only to reverse the side); Detailed export summary.

Defaults: as the tested setup, except that the progress log and the detailed export summary are off.

## Files
- `CUST.ObjExporter.bundle\` - the bundle to copy (see above).
- `Setup\` - the installer program (`Setup.csproj`, window, install/remove logic, command-line options).
- `NavisworksExportToOBJ_Setup.exe` - the installer (created by the build).
- `ObjExporter\ObjExporter.cs` - plugin, ribbon commands, Navisworks/COM glue.
- `ObjExporter\ExportSettings.cs` - the settings, their file, unit table (no Navisworks dependency).
- `ObjExporter\SettingsForm.cs` - the Export setup dialog.
- `ObjExporter\MeshProcessing.cs` - section parsing, clipping, vertex welding, OBJ writer (no Navisworks dependency).
- `ObjExporter\ObjExporter.xaml` + `ObjExporter_*.png` - ribbon layout and icons (loose files next to the DLL).
- `Tests\` - tests for the Navisworks-independent logic.

## Notes
- Targets net48 (Navisworks 2027 API); the installer needs .NET Framework 4.8 (part of current Windows 10/11).
- The installer is not code-signed: if it is downloaded or mailed, Windows SmartScreen may show an "unknown publisher" warning.
- Files installed under C:\ProgramData inherit that folder's default permissions.
- Sections are *clipped*, not capped: cut surfaces are open.
- Section boxes rotated around any axes are supported (the box turns around its own centre; the three angles in the section data are degrees, right-handed, combined as R = Rx.Ry.Rz). The pivot, Z-only rotations and a box rotated about all three axes were checked against real models: the exports match the Navisworks view. A rotation stored in any other form shows a warning (export without sectioning: Yes / No) and the raw section data is saved next to the OBJ as `<name>.sections.json`. Section planes at any angle are supported.
