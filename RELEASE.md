Empty FITS Guard checks saved FITS LIGHT frames in the background on N.I.N.A. 3.2.0.9001 or later.

- Use N.I.N.A.'s image loader for star detection and support international capture and destination paths.
- Verify the published file by SHA-256, including any DARK header change. Destination timestamp rounding and missing destination file IDs no longer block a verified move.
- Keep network operations off the settings lock and recheck the active configuration before source removal.
- Identify the plugin consistently in messages and logs. Build the tagged DLL and ZIP with GitHub Actions and embed the source revision.

Start with **Report and keep**. The ZIP is for manual installation. The plugin catalog uses the DLL. Permanent deletion bypasses the Recycle Bin. Marking a frame DARK does not establish its suitability for calibration.

Maintained by Jost Jahn under MPL-2.0. OpenAI Codex assisted with development, testing, documentation and release preparation.
