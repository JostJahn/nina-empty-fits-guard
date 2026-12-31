# Empty FITS Guard

A Windows plugin for N.I.N.A. 3.2.0.9001. Author Jost Jahn.
Licensed under MPL-2.0.

Empty FITS Guard is especially useful for monitoring programs that keep
taking exposures even when clouds roll in. At remote observatories,
moving rejected frames out of the transfer folder before synchronization
can save bandwidth and avoid unnecessary uploads.

## Install locally

1. Close N.I.N.A. after any running sequence has finished.
2. Extract the archive into `%LOCALAPPDATA%\NINA\Plugins\3.0.0`.
   Confirm that the DLL is at
   `%LOCALAPPDATA%\NINA\Plugins\3.0.0\EmptyFitsGuard\NinaEmptyFits.dll`.
   N.I.N.A. 3.2.0.9001 uses the `3.0.0` plugin directory.
3. Start N.I.N.A. and open **Plugins → Installed → Empty FITS Guard**.
   Confirm version **0.1.3.0**. Select **Report and keep** and click
   **Save settings**. Settings are saved for the active N.I.N.A. profile.

## Frame checks

The plugin uses N.I.N.A.'s built-in star detector to analyze saved FITS
LIGHT frames. This includes saved snapshots with `IMAGETYP = 'LIGHT'`
and N.I.N.A.'s tile-compressed FITS files. Bayer frames with a recognized
pattern are analyzed using luminance.

Set the minimum star count, sensitivity, noise reduction and accepted
half-flux radius (HFR) range under **Plugins**. Hover over any control for
details. The last result is shown in the plugin options. N.I.N.A.'s log
records each evaluated frame.

## Background processing and history

Once N.I.N.A. has saved a FITS LIGHT, the save event queues its path and
returns. The plugin analyzes one file at a time on a separate worker.
The worker uses CPU and disk resources alongside N.I.N.A. The host can
continue taking and saving exposures while a file is being analyzed.
On shutdown, pending images can remain unprocessed and are kept.

Open **View history** in the plugin options to search recent results by
date, path, profile or outcome. The search shows the latest 500 matches.
The database keeps 50,000 detailed frame records by default. Change
**Detailed records to keep** in **View history** to a positive number or
enter **0** for unlimited history. The limit applies to all profiles on
this computer. If a changed limit is below the existing record count,
the plugin asks for confirmation before saving. A saved limit takes
effect with the next recorded frame. Details include the star count,
detection settings, decision and destination. Older details roll into
per-day, per-outcome totals. The database stores metadata only and
reuses SQLite pages when detailed records roll out.

The SQLite file is `%LOCALAPPDATA%\NINA\EmptyFitsGuard\History.sqlite`.
Only new activity is recorded. A move or delete requires a committed
audit entry before the source is removed. A **Pending** entry indicates
that the final outcome was not recorded, for example after interruption.

- **Report and keep** is the default action.
- **Move** verifies the destination copy before removing the source.
  The destination is checked by the worker when needed. A failed transfer
  keeps the original. SHA-256 covers the final file, including DARK edits.
  Destination timestamps are preserved where the file system allows.
  If a name is taken, the plugin appends a numbered suffix.
- **Mark as DARK** adds `_DARK` to the filename, sets `IMAGETYP = 'DARK'`
  and updates the FITS checksums. Pixel values are preserved. Verify that
  a marked file is suitable for calibration before using it as a dark frame.
- **Permanently delete** requires confirmation when enabled. Rejected
  files are removed without using the Recycle Bin.

The N.I.N.A. image history may still reference the original path of a
moved or deleted frame. If analysis or verification fails, the original
file is kept. If removing a verified source fails after a move, a verified
destination copy may also exist.

## Build and publish

Build with the .NET 8 SDK from the project directory.

```powershell
dotnet build src/NinaEmptyFits.csproj -c Release
```

The archive contains the plugin DLL, license and this README. N.I.N.A.
supplies the runtime dependencies. Two transitive N.I.N.A. dependencies
produce build warnings because they target .NET Framework.

GitHub Actions builds from the version tag, checks the assembly version
and source commit, and publishes both the DLL and the manual ZIP. Use
only the released DLL and its SHA-256 for catalog submissions.

To run the regression suite on Windows with N.I.N.A. installed, use
`dotnet run -c Release --project work/check/check.csproj -- "<NINA folder>\External\x64"`
from the repository root. Optional arguments are a FITS LIGHT with real stars
and a writable SMB scratch directory. The tests use disposable copies.
DARK editing requires local temporary space for one frame and an ASCII
temporary path or a usable short alias. If unavailable, the source is kept.

The history and N.I.N.A. logs may include local paths. No images are
uploaded by this plugin. OpenAI Codex contributed to development, tests,
documentation and release preparation. Jost Jahn maintains the plugin.

- [N.I.N.A. plugin documentation](https://nighttime-imaging.eu/docs/develop/site/contributing/plugins.html)
- [Official plugin manifest repository](https://github.com/isbeorn/nina.plugin.manifests)

