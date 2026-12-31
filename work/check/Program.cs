using NinaEmptyFits;
using NINA.Core.Enum;
using NINA.Core.Utility;
using NINA.Image.FileFormat.FITS;
using NINA.Image.ImageAnalysis;
using NINA.Image.ImageData;

var hostNative = args[0];
foreach (string name in new[] { "cfitsionative.dll" }) {
    var native = Path.Combine(AppContext.BaseDirectory, "External", "x64", "Cfitsio");
    Directory.CreateDirectory(native);
    foreach (string file in Directory.GetFiles(Path.Combine(hostNative, "Cfitsio"), "*.dll")) {
        File.Copy(file, Path.Combine(native, Path.GetFileName(file)), overwrite: true);
    }
    DllLoader.LoadDllFromAbsolutePath(Path.Combine(native, name));
}
string root = Path.Combine(Environment.CurrentDirectory, "work", "check", Guid.NewGuid().ToString("N"));
string rejected = Directory.CreateDirectory(Path.Combine(root, "rejected")).FullName;
var settings = new Settings(true, RejectionAction.Move, rejected, true, 1, StarSensitivityEnum.Highest, NoiseReductionEnum.Normal, 0, 20);
var detector = new StarDetection();
foreach (var compression in new[] { CfitsioNative.COMPRESSION.NOCOMPRESS, CfitsioNative.COMPRESSION.RICE_1 }) {
    foreach (bool withStars in new[] { false, true }) {
        const int width = 384;
        const int height = 256;
        var pixels = new ushort[width * height];
        var random = new Random(11);
        for (int y = 0; y < height; y++) {
            for (int x = 0; x < width; x++) {
                double value = 950 + random.Next(100);
                if (withStars) {
                    foreach (var (sx, sy) in new[] { (80, 55), (247, 121), (131, 197) }) {
                        double r2 = (sx - x) * (sx - x) + (sy - y) * (sy - y);
                        value += 5500 * Math.Exp(-r2 / 10.0);
                    }
                }
                pixels[y * width + x] = (ushort)value;
            }
        }

        string path = Path.Combine(root, $"Light [test] {compression} {withStars}.fits" +
            (compression == CfitsioNative.COMPRESSION.NOCOMPRESS ? "" : ".fz"));
        // Create with an ordinary name, then verify bracketed paths are interpreted literally.
        string seed = Path.Combine(root, "seed.fits");
        var writer = new CFitsioFITS(seed, pixels, width, height, compression);
        writer.AddHeader("IMAGETYP", "LIGHT", "");
        writer.Close();
        File.Move(seed, path);
        var original = new FileInfo(path);
        string stage;
        using (var source = File.OpenRead(path)) {
            using (var fits = new FitsImage(path)) {
                if (fits.ReadHeader()["IMAGETYP"] != "LIGHT") throw new Exception("Wrong input type.");
                var data = fits.ReadPixels();
                if (data.Width != width || data.Height != height || !pixels.SequenceEqual(data.Pixels))
                    throw new Exception("FITS data mismatch.");
                var image = new BaseImageData(data.Pixels, width, height, 16, false, new ImageMetaData(), null!, detector, null!);
                var rendered = await image.RenderImage().Stretch(0.2, -2.8, false);
                var result = await detector.Detect(rendered, rendered.Image.Format, new StarDetectionParams {
                    Sensitivity = settings.Sensitivity, NoiseReduction = settings.NoiseReduction
                }, null, default);
                int count = result.StarList.Count(star => star.HFR > 0 && star.HFR <= settings.MaximumHfr);
                Console.WriteLine($"{compression}, expected stars={withStars}, detected={count}");
                if ((count > 0) != withStars) throw new Exception("Unexpected star count.");
            }
            stage = RejectedFile.Stage(source, original, settings, default, out _);
        }
        // Repeat publication under the same name to verify collision handling.
        string output = RejectedFile.Publish(stage, Path.GetFileName(path), true);
        using var dark = new FitsImage(output);
        dark.VerifyDark();
        if (!dark.ReadPixels().Pixels.SequenceEqual(pixels)) throw new Exception("DARK changed pixels.");
        if (!original.Exists || File.GetLastWriteTimeUtc(output) != original.LastWriteTimeUtc)
            throw new Exception("Source or timestamp changed.");
        using var secondSource = File.OpenRead(path);
        string duplicate = RejectedFile.Stage(secondSource, original, settings, default, out _);
        string secondOutput = RejectedFile.Publish(duplicate, Path.GetFileName(path), true);
        if (secondOutput == output || !File.Exists(output)) throw new Exception("Name collision.");
    }
}
Console.WriteLine("FITS, compressed FITS, star detection, DARK checksums, timestamps and collisions passed.");
string identityPath = Path.Combine(root, "identity.fits");
File.WriteAllText(identityPath, "original");
SourceFile.Identity identity;
using (var initial = File.OpenRead(identityPath)) {
    identity = SourceFile.ReadIdentity(initial.SafeFileHandle);
}
File.Move(identityPath, identityPath + ".old");
File.WriteAllText(identityPath, "replacement");
try {
    SourceFile.DeleteIfUnchanged(identityPath, identity);
    throw new Exception("Replacement was deleted.");
} catch (IOException) {
    if (!File.Exists(identityPath)) throw;
}
using (var replacement = File.OpenRead(identityPath)) {
    identity = SourceFile.ReadIdentity(replacement.SafeFileHandle);
}
SourceFile.DeleteIfUnchanged(identityPath, identity);
if (File.Exists(identityPath)) throw new Exception("Verified file was not deleted.");
Console.WriteLine("Exact-file deletion and replacement protection passed.");
CoreUtil.APPLICATIONTEMPPATH = root;
var retentionPath = Path.Combine(root, "retention.sqlite");
using (var history = new FrameHistory(retentionPath, detailLimit: 3)) {
    for (int i = 0; i < 8; i++) {
        string filename = $"frame-{i}.fits";
        history.Add(filename, new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc),
            "Simulation", settings, i, i % 2 == 0 ? "Kept" : "Deleted");
    }
}
var recent = FrameHistory.Search(retentionPath, "");
if (recent.Count != 3 || recent[0].Source != "frame-7.fits" ||
    FrameHistory.Search(retentionPath, "FRAME-6").Single().Stars != 6 ||
    FrameHistory.Search(retentionPath, "%").Count != 0 ||
    FrameHistory.DailyTotals(retentionPath).Sum(d => d.Frames) != 5) {
    throw new Exception("History retention or search results are incorrect.");
}
Console.WriteLine("History storage, bounded detail retention, daily totals and literal search passed.");
if (FrameHistory.GetDetailLimit(retentionPath) != 3 ||
    FrameHistory.GetDetailLimit(Path.Combine(root, "future.sqlite")) != 50_000) {
    throw new Exception("History limits did not load correctly.");
}
using (var existingWriter = new FrameHistory(retentionPath)) {
    if (FrameHistory.SetDetailLimit(retentionPath, 2) != 3 ||
        FrameHistory.GetDetailLimit(retentionPath) != 3) {
        throw new Exception("Reducing the limit to below the record count must ask for confirmation.");
    }
    FrameHistory.SetDetailLimit(retentionPath, 2, confirmed: true);
    existingWriter.Add("frame-8.fits", DateTime.UtcNow, "Simulation", settings, 8, "Kept");
    if (FrameHistory.GetDetailLimit(retentionPath) != 2 ||
        FrameHistory.Search(retentionPath, "").Count != 2 ||
        FrameHistory.DailyTotals(retentionPath).Sum(d => d.Frames) != 7) {
        throw new Exception("A retention change was not applied by the open writer.");
    }
    FrameHistory.SetDetailLimit(retentionPath, 4);
    existingWriter.Add("frame-9.fits", DateTime.UtcNow, "Simulation", settings, 9, "Kept");
    if (FrameHistory.Search(retentionPath, "").Count != 3) {
        throw new Exception("Increasing the retention limit did not retain the next frame.");
    }
    FrameHistory.SetDetailLimit(retentionPath, 0);
    for (int i = 10; i < 17; i++) {
        existingWriter.Add($"frame-{i}.fits", DateTime.UtcNow, "Simulation", settings, i, "Kept");
    }
    if (FrameHistory.GetDetailLimit(retentionPath) != 0 ||
        FrameHistory.Search(retentionPath, "").Count != 10 ||
        FrameHistory.DailyTotals(retentionPath).Sum(d => d.Frames) != 7) {
        throw new Exception("Unlimited history unexpectedly pruned existing records.");
    }
}
using (var previous = new System.Data.SQLite.SQLiteConnection("Data Source=" + retentionPath)) {
    previous.Open();
    using var command = previous.CreateCommand();
    command.CommandText = "DROP TABLE history_settings;";
    command.ExecuteNonQuery();
}
if (FrameHistory.GetDetailLimit(retentionPath) != 50_000 ||
    FrameHistory.Search(retentionPath, "").Count != 10) {
    throw new Exception("Legacy database did not load with the default and existing results.");
}
FrameHistory.SetDetailLimit(retentionPath, 12);
if (FrameHistory.GetDetailLimit(retentionPath) != 12 ||
    FrameHistory.Search(retentionPath, "").Count != 10) {
    throw new Exception("Legacy database migration did not preserve frame history.");
}
Console.WriteLine("Live limit updates, persistence and existing history migration passed.");

var profile = System.Reflection.DispatchProxy.Create<NINA.Profile.Interfaces.IProfileService, TestProfile>();
var options = new NINA.Profile.PluginOptionsAccessor(profile, Guid.Parse("96f846fc-6082-46fe-bef0-0cdc246f0d26"));
var mediator = new NINA.WPF.Base.Mediator.ImageSaveMediatorX86(profile);
var contrast = new ButtonTextBrushConverter();
System.Windows.Media.Color Palette(string value) =>
    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(value);
void CheckPalette(string foreground, string background, string expected) {
    var brush = (System.Windows.Media.SolidColorBrush)contrast.Convert(
        [Palette(foreground), Palette(background)], typeof(System.Windows.Media.Brush), null!,
        System.Globalization.CultureInfo.InvariantCulture);
    if (brush.Color != Palette(expected)) {
        throw new Exception($"Unexpected button text color on {background}: {brush.Color}");
    }
}
CheckPalette("#FFFFFF", "#0B3C5D", "#FFFFFF");
CheckPalette("#02010A", "#550C18", "#FFFFFF");
CheckPalette("#FFFFFF", "#007063", "#FFFFFF");
CheckPalette("#FFFFFF", "#2190DB", "#000000");
Console.WriteLine("Light, Dark and Persian Faint button text contrast passed.");
using var catalog = new System.ComponentModel.Composition.Hosting.AssemblyCatalog(typeof(EmptyFitsPlugin).Assembly);
using var container = new System.ComponentModel.Composition.Hosting.CompositionContainer(catalog);
var batch = new System.ComponentModel.Composition.Hosting.CompositionBatch();
var importProfile = new System.ComponentModel.Composition.Primitives.Export(
    System.ComponentModel.Composition.AttributedModelServices.GetContractName(typeof(NINA.Profile.Interfaces.IProfileService)),
    new Dictionary<string, object> { ["ExportTypeIdentity"] = typeof(NINA.Profile.Interfaces.IProfileService).FullName! },
    () => profile);
batch.AddExport(importProfile);
batch.AddExport(new System.ComponentModel.Composition.Primitives.Export(
    System.ComponentModel.Composition.AttributedModelServices.GetContractName(typeof(NINA.WPF.Base.Interfaces.Mediator.IImageSaveMediator)),
    new Dictionary<string, object> { ["ExportTypeIdentity"] = typeof(NINA.WPF.Base.Interfaces.Mediator.IImageSaveMediator).FullName! },
    () => mediator));
batch.AddExport(new System.ComponentModel.Composition.Primitives.Export(
    System.ComponentModel.Composition.AttributedModelServices.GetContractName(typeof(NINA.Image.Interfaces.IImageDataFactory)),
    new Dictionary<string, object> { ["ExportTypeIdentity"] = typeof(NINA.Image.Interfaces.IImageDataFactory).FullName! },
    () => new TestImages()));
container.Compose(batch);
var plugin = container.GetExportedValue<NINA.Plugin.Interfaces.IPluginManifest>();
if (plugin.Name != "Empty FITS Guard") throw new Exception("Invalid plugin name.");
Exception? xamlError = null;
var ui = new Thread(() => {
    try {
        var resources = container.GetExportedValue<System.Windows.ResourceDictionary>();
        var template = (System.Windows.DataTemplate)resources[plugin.Name + "_Options"];
        var page = (PluginOptions)template.LoadContent();
        page.DataContext = plugin;
        var historyWindow = new HistoryWindow();
        historyWindow.Close();
    } catch (Exception ex) { xamlError = ex; }
});
ui.SetApartmentState(ApartmentState.STA);
ui.Start();
ui.Join();
if (xamlError is not null) throw xamlError;
options.SetValueString("EmptyFitsSettings", System.Text.Json.JsonSerializer.Serialize(settings));
await plugin.Initialize();
string detectedPath = Directory.GetFiles(root).Single(file => file.Contains("NOCOMPRESS True"));
string emptyPath = Directory.GetFiles(root).Single(file => file.Contains("NOCOMPRESS False"));
string movePath = Path.Combine(root, "mediator-empty.fits");
string keepPath = Path.Combine(root, "mediator-stars.fits");
File.Copy(emptyPath, movePath);
File.Copy(detectedPath, keepPath);
var metadata = new ImageMetaData();
metadata.Image.ImageType = "LIGHT";
foreach (string path in new[] { keepPath, movePath }) {
    mediator.OnImageSaved(new NINA.WPF.Base.Interfaces.Mediator.ImageSavedEventArgs {
        FileType = FileTypeEnum.FITS, PathToImage = new Uri(path), MetaData = metadata
    });
}
for (int i = 0; i < 500 && File.Exists(movePath); i++) await Task.Delay(50);
await plugin.Teardown();
if (File.Exists(movePath) || !File.Exists(keepPath) || !File.Exists(Path.Combine(rejected, "mediator-empty_DARK.fits"))) {
    throw new Exception("MEF plugin and image save integration did not move the rejected frame correctly.");
}
Console.WriteLine("MEF composition, options XAML and ImageSaved move integration passed.");

foreach (var action in new[] { RejectionAction.Report, RejectionAction.Delete }) {
    options.SetValueString("EmptyFitsSettings", System.Text.Json.JsonSerializer.Serialize(settings with { Action = action }));
    var actionPlugin = new EmptyFitsPlugin(profile, mediator, new TestImages());
    await actionPlugin.Initialize();
    string light = Path.Combine(root, $"action-{action}.fits");
    string dark = Path.Combine(root, $"action-{action}-dark.fits");
    File.Copy(emptyPath, light);
    File.Copy(emptyPath, dark);
    using (var fits = new FitsImage(dark, writable: true)) fits.MarkDark();
    foreach (string path in new[] { dark, light }) {
        mediator.OnImageSaved(new NINA.WPF.Base.Interfaces.Mediator.ImageSavedEventArgs {
            FileType = FileTypeEnum.FITS, PathToImage = new Uri(path), MetaData = metadata
        });
    }
    await Task.Delay(1800);
    await actionPlugin.Teardown();
    if (!File.Exists(dark) || File.Exists(light) != (action == RejectionAction.Report)) {
        throw new Exception($"Invalid frame handling for {action}.");
    }
}
Console.WriteLine("Report, permanent deletion and DARK exclusion passed.");
var journal = FrameHistory.Search(FrameHistory.DefaultPath, "");
if (!journal.Any(f => f.Outcome == "Moved" && f.Destination?.EndsWith("_DARK.fits") == true && f.Stars == 0)
    || !journal.Any(f => f.Outcome == "Kept" && f.Stars == 3)
    || !journal.Any(f => f.Outcome == "Deleted" && f.Stars == 0)
    || !journal.Any(f => f.Outcome == "Below threshold, file kept" && f.Stars == 0)
    || !journal.Any(f => f.Outcome == "Skipped" && f.Stars is null)
    || journal.Any(f => f.Outcome == "Pending")) {
    throw new Exception("The plugin history does not match the observed actions.");
}
Console.WriteLine("ImageSaved decisions and outcomes are recorded in SQLite.");
// Run real plugin event handling on disposable input, including a real
// star field when a local fixture is supplied. Never modify that fixture.
async Task RunCase(string name, string input, Settings config, string outcome) {
    string capture = Directory.CreateDirectory(Path.Combine(root, "天文台-Ä")).FullName;
    string file = Path.Combine(capture, name + " [夜]" + (input.EndsWith(".fz") ? ".fits.fz" : ".fits"));
    File.Copy(input, file);
    options.SetValueString("EmptyFitsSettings", System.Text.Json.JsonSerializer.Serialize(config));
    var worker = new EmptyFitsPlugin(profile, mediator, new TestImages());
    await worker.Initialize();
    mediator.OnImageSaved(new NINA.WPF.Base.Interfaces.Mediator.ImageSavedEventArgs {
        FileType = FileTypeEnum.FITS, PathToImage = new Uri(file), MetaData = metadata
    });
    try {
        for (int attempt = 0; attempt < 400; attempt++) {
            var row = FrameHistory.Search(FrameHistory.DefaultPath, name).FirstOrDefault(f => f.Source == file);
            if (row is null || row.Outcome == "Pending") { await Task.Delay(100); continue; }
            if (row.Outcome != outcome || File.Exists(file) == (outcome == "Moved" || outcome == "Deleted"))
                throw new Exception($"Unexpected {name} result: {row}");
            if (outcome == "Moved") {
                if (!File.Exists(row.Destination)) throw new Exception("Missing published copy.");
                if (config.MarkDark) {
                    if (!Path.GetFileName(row.Destination).Contains("_DARK.")) throw new Exception("Missing DARK suffix");
                    using var bytes = File.OpenRead(row.Destination);
                    using var scratch = FitsPath.Copy(bytes, default);
                    using var edited = new FitsImage(scratch.Name);
                    edited.VerifyDark();
                } else if (!File.ReadAllBytes(input).SequenceEqual(File.ReadAllBytes(row.Destination))) {
                    throw new Exception("Move changed bytes.");
                }
            }
            Console.WriteLine($"{name}: {row.Outcome}, stars={row.Stars}");
            return;
        }
        throw new TimeoutException(name);
    } finally { await worker.Teardown(); }
}
var unicode = settings with { Destination = Directory.CreateDirectory(Path.Combine(root, "東京-Überwachung")).FullName };
string rice = Directory.GetFiles(root).Single(file => file.Contains("RICE_1 False"));
await RunCase("UnicodePlain", emptyPath, unicode with { MarkDark = false }, "Moved");
await RunCase("UnicodeRice", rice, unicode, "Moved");
await RunCase("UnicodeStars", detectedPath, unicode with { Action = RejectionAction.Delete }, "Kept");
await RunCase("RiceStars", Directory.GetFiles(root).Single(file => file.Contains("RICE_1 True")),
    unicode with { Action = RejectionAction.Delete }, "Kept");
await RunCase("Offline", emptyPath, settings with { Destination = Path.Combine(root, "missing") }, "Error");
if (args.Length > 1) {
    await RunCase("RealSky", args[1], unicode with { Action = RejectionAction.Delete }, "Kept");
}
if (args.Length > 2) {
    var remote = Directory.CreateDirectory(Path.Combine(args[2], Path.GetFileName(root), "Überwachung-日本"));
    await RunCase("SMBPlain", emptyPath, settings with { Destination = remote.FullName, MarkDark = false }, "Moved");
    await RunCase("SMBDark", rice, settings with { Destination = remote.FullName }, "Moved");
}

// Exercise the final verification independently of file ID and timestamps.
var published = Path.Combine(root, "published.tmp");
File.WriteAllText(published, "1234");
var expected = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(published));
File.SetLastWriteTimeUtc(published, new DateTime(2020,1,1,0,0,0,DateTimeKind.Utc));
using (await RejectedFile.ProtectAsync(published, expected, default)) { }
File.WriteAllText(published, "4321");
try {
    using var invalid = await RejectedFile.ProtectAsync(published, expected, default);
    throw new Exception("Same-size corruption went undetected");
} catch (IOException) { }
using (var initial = File.OpenRead(published)) identity = SourceFile.ReadIdentity(initial.SafeFileHandle);
if (SourceFile.DeleteIfUnchanged(published, identity, () => false) || !File.Exists(published))
    throw new Exception("Cancelled delete removed original");
Console.WriteLine("Rounded timestamps, same-size corruption and late cancellation passed.");

// Pause image loading and invalidate the configuration before allowing
// detection to finish. The operation must return without waiting for I/O.
var slow = new TestImages { Pause = true };
options.SetValueString("EmptyFitsSettings", System.Text.Json.JsonSerializer.Serialize(settings));
var delayed = new EmptyFitsPlugin(profile, mediator, slow);
await delayed.Initialize();
var waitFile = Path.Combine(root, "slow-storage.fits");
File.Copy(emptyPath, waitFile);
mediator.OnImageSaved(new NINA.WPF.Base.Interfaces.Mediator.ImageSavedEventArgs {
    FileType = FileTypeEnum.FITS, PathToImage = new Uri(waitFile), MetaData = metadata
});
await slow.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
try {
    var change = typeof(EmptyFitsPlugin).GetMethod("ReloadSettings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
    await Task.Run(() => change.Invoke(delayed, new object[]{profile, EventArgs.Empty})).WaitAsync(TimeSpan.FromSeconds(5));
} finally { slow.Resume.TrySetResult(true); }
for (int i = 0; i < 200 && !FrameHistory.Search(FrameHistory.DefaultPath, "slow-storage").Any(); i++) await Task.Delay(100);
await delayed.Teardown();
if (!File.Exists(waitFile) || FrameHistory.Search(FrameHistory.DefaultPath, "slow-storage").Single().Outcome != "Skipped")
    throw new Exception("Stale settings used.");
Console.WriteLine("Profile reload with stalled image loader and retained source passed.");
options.SetValueString("EmptyFitsSettings", System.Text.Json.JsonSerializer.Serialize(settings with { Action = RejectionAction.Delete }));

string blocked = Path.Combine(root, "not-a-directory");
File.WriteAllText(blocked, "block history path");
CoreUtil.APPLICATIONTEMPPATH = blocked;
string guardedLight = Path.Combine(root, "audit-unavailable.fits");
File.Copy(emptyPath, guardedLight);
var guardedPlugin = new EmptyFitsPlugin(profile, mediator, new TestImages());
await guardedPlugin.Initialize();
mediator.OnImageSaved(new NINA.WPF.Base.Interfaces.Mediator.ImageSavedEventArgs {
    FileType = FileTypeEnum.FITS, PathToImage = new Uri(guardedLight), MetaData = metadata
});
await Task.Delay(1800);
await guardedPlugin.Teardown();
if (!File.Exists(guardedLight)) throw new Exception("File was removed without a history database.");
Console.WriteLine("Source retention when the audit database is unavailable passed.");


public class TestProfile : System.Reflection.DispatchProxy {
    private readonly NINA.Profile.Profile profile = new();
    protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
        method?.Name == "get_ActiveProfile" ? profile : null;
}

public sealed class TestImages : NINA.Image.Interfaces.IImageDataFactory {
    public BaseImageData CreateBaseImageData(ushort[] input, int width, int height, int depth, bool bayered, ImageMetaData metadata) =>
        new(input, width, height, depth, bayered, metadata, null!, new StarDetection(), null!);
    public BaseImageData CreateBaseImageData(NINA.Image.Interfaces.IImageArray input, int width, int height, int depth, bool bayered, ImageMetaData metadata) =>
        throw new NotSupportedException();
    public bool Pause { get; set; }
    public TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<NINA.Image.Interfaces.IImageData> CreateFromFile(string path, int depth, bool bayered, RawConverterEnum converter, CancellationToken token) {
        if (Pause) {
            Entered.TrySetResult(true);
            await Resume.Task.WaitAsync(token);
        }
        return await FITS.Load(new Uri(path), bayered, this, token);
    }
}
