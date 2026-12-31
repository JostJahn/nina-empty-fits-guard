using System.Globalization;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using NINA.Core.Enum;
using NINA.Core.Utility;
using NINA.Core.Utility.Notification;
using NINA.Image.ImageAnalysis;
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using NINA.Plugin;
using NINA.Plugin.Interfaces;
using NINA.Profile;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.Interfaces.Mediator;

namespace NinaEmptyFits;

[Export(typeof(IPluginManifest))]
public sealed class EmptyFitsPlugin : PluginBase, INotifyPropertyChanged {
    private const string SettingsKey = "EmptyFitsSettings";
    private const string PluginName = "Empty FITS Guard";
    private static readonly Settings DefaultSettings =
        new(true, RejectionAction.Report, "", false, 1, StarSensitivityEnum.Highest,
            NoiseReductionEnum.Normal, 0, 20);

    private readonly IProfileService profiles;
    private readonly IImageSaveMediator saves;
    private readonly IImageDataFactory images;
    private readonly PluginOptionsAccessor options;
    private readonly StarDetection detector = new();
    private readonly object stateLock = new();
    private readonly CancellationTokenSource stop = new();
    // Only metadata is queued. One worker bounds the number of decoded frames in memory.
    private readonly Channel<Frame> queue = Channel.CreateUnbounded<Frame>(
        new UnboundedChannelOptions { SingleReader = true });
    private Task? worker;
    private DateOnly? lastWarning;
    private RunConfiguration? active;
    public string LastResult { get; private set; } = "";
    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? SettingsReloaded;

    private sealed record RunConfiguration(Settings Settings, string Profile);
    private sealed record Frame(string Path, bool Bayered, DateTime SavedUtc,
        RunConfiguration Configuration);

    [ImportingConstructor]
    public EmptyFitsPlugin(IProfileService profiles, IImageSaveMediator saves, IImageDataFactory images) {
        this.profiles = profiles;
        this.saves = saves;
        this.images = images;
        options = new PluginOptionsAccessor(profiles, Guid.Parse("96f846fc-6082-46fe-bef0-0cdc246f0d26"));
    }

    public override Task Initialize() {
        ReloadSettings(this, EventArgs.Empty);
        profiles.ProfileChanged += ReloadSettings;
        worker = Task.Run(ProcessQueue);
        saves.ImageSaved += OnImageSaved;
        return Task.CompletedTask;
    }

    public override async Task Teardown() {
        saves.ImageSaved -= OnImageSaved;
        profiles.ProfileChanged -= ReloadSettings;
        stop.Cancel();
        queue.Writer.TryComplete();
        if (worker is not null) {
            await worker.ConfigureAwait(false);
        }
        stop.Dispose();
    }

    internal Settings CurrentSettings => Volatile.Read(ref active)?.Settings ?? DefaultSettings;

    internal void Apply(Settings settings) {
        if (!settings.IsValid) {
            throw new ArgumentException("Check the minimum star count, HFR limits and destination folder.");
        }
        lock (stateLock) {
            options.SetValueString(SettingsKey, JsonSerializer.Serialize(settings));
            Volatile.Write(ref active, new RunConfiguration(settings, profiles.ActiveProfile.Name));
        }
    }

    private void ReloadSettings(object? sender, EventArgs args) {
        lock (stateLock) {
            Volatile.Write(ref active, null);
            try {
                string json = options.GetValueString(SettingsKey, "");
                Settings? settings = json.Length == 0 ? DefaultSettings with { } : JsonSerializer.Deserialize<Settings>(json);
                if (settings is null || !settings.IsValid) {
                    throw new InvalidDataException("The saved plugin settings are invalid.");
                }
                Volatile.Write(ref active, new RunConfiguration(settings, profiles.ActiveProfile.Name));
            } catch (Exception ex) {
                ReportFailure("FITS checking was disabled. Save the settings again to resume.", ex);
            }
        }
        SettingsReloaded?.Invoke(this, EventArgs.Empty);
    }

    private void OnImageSaved(object? sender, ImageSavedEventArgs image) {
        RunConfiguration? configuration = Volatile.Read(ref active);
        // SNAPSHOT is written by N.I.N.A. as IMAGETYP=LIGHT. Check the actual header as well.
        if (configuration is not { Settings.Enabled: true } || image.FileType != FileTypeEnum.FITS ||
            image.PathToImage is not { IsAbsoluteUri: true, IsFile: true } uri ||
            image.MetaData?.Image.ImageType is not ("LIGHT" or "SNAPSHOT")) {
            return;
        }
        queue.Writer.TryWrite(new Frame(uri.LocalPath, image.IsBayered, DateTime.UtcNow, configuration));
    }

    private async Task ProcessQueue() {
        FrameHistory? history = null;
        try {
            await foreach (Frame frame in queue.Reader.ReadAllAsync(stop.Token).ConfigureAwait(false)) {
                try {
                    history ??= new FrameHistory(FrameHistory.DefaultPath);
                    if (ReferenceEquals(frame.Configuration, Volatile.Read(ref active))) {
                        await ProcessFrame(frame, history, stop.Token).ConfigureAwait(false);
                    } else {
                        Record(history, frame, null, "Skipped", "The active profile or settings changed.");
                    }
                } catch (OperationCanceledException) when (stop.IsCancellationRequested) {
                    return;
                } catch (Exception ex) {
                    ReportFailure($"Could not finish processing {Path.GetFileName(frame.Path)}.", ex);
                }
            }
        } catch (OperationCanceledException) when (stop.IsCancellationRequested) {
            // Shutdown keeps unprocessed images.
        } finally {
            history?.Dispose();
        }
    }

    private async Task ProcessFrame(Frame frame, FrameHistory history, CancellationToken token) {
        string? stage = null;
        string? destination = null;
        Settings settings = frame.Configuration.Settings;
        int? stars = null;
        long? pending = null;
        bool sourceRemoved = false;
        try {
            // Deny writes and renames while decoding and staging this exact file.
            using (var source = new FileStream(frame.Path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                var original = new FileInfo(frame.Path);
                // N.I.N.A. loads the pixels through its Unicode-capable file
                // API. Independently reject ambiguous or missing type cards.
                if (!FitsImage.IsLight(source)) {
                    Record(history, frame, null, "Skipped", "FITS header is not LIGHT.");
                    return;
                }
                var image = await images.CreateFromFile(frame.Path, 16, frame.Bayered,
                    RawConverterEnum.FREEIMAGE, token).ConfigureAwait(false);
                if (image.Properties.Width < 16 || image.Properties.Height < 16 ||
                        image.MetaData.Image.ImageType != "LIGHT") {
                    Record(history, frame, null, "Skipped", "Image size or LIGHT metadata could not be verified.");
                    return;
                }
                var rendered = image.RenderImage();
                var pattern = image.MetaData.Camera.SensorType;
                if (frame.Bayered && pattern is SensorType.RGGB or SensorType.BGGR or SensorType.GBRG or SensorType.GRBG) {
                    rendered = rendered.Debayer(saveLumChannel: true, bayerPattern: pattern);
                }
                // The built-in detector expects the same auto-stretched luminance as
                // N.I.N.A.'s imaging view. HFR still uses the original pixel array.
                rendered = await rendered.Stretch(0.2, -2.8, unlinked: false).ConfigureAwait(false);
                var result = await detector.Detect(rendered, rendered.Image.Format, new StarDetectionParams {
                    Sensitivity = settings.Sensitivity,
                    NoiseReduction = settings.NoiseReduction
                }, null, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (result?.StarList is null) {
                    throw new InvalidDataException("The star detector did not return a usable result.");
                }
                stars = result.StarList.Count(star => double.IsFinite(star.HFR) && star.HFR > 0 &&
                    star.HFR >= settings.MinimumHfr && star.HFR <= settings.MaximumHfr);
                if (stars >= settings.MinimumStars || settings.Action == RejectionAction.Report) {
                    string outcome = stars >= settings.MinimumStars ? "Kept" : "Below threshold, file kept";
                    Record(history, frame, stars, outcome);
                    ReportResult(frame, stars.Value, outcome);
                    return;
                }
                if (!ReferenceEquals(frame.Configuration, Volatile.Read(ref active))) {
                    Record(history, frame, stars, "Skipped", "The active profile or settings changed.");
                    return;
                }
                var identity = SourceFile.ReadIdentity(source.SafeFileHandle);
                bool StillCurrent() => !token.IsCancellationRequested &&
                    ReferenceEquals(frame.Configuration, Volatile.Read(ref active));
                byte[] expected = [];
                if (settings.Action == RejectionAction.Move) {
                    stage = RejectedFile.Stage(source, original, settings, token, out expected);
                }

                // No UI lock spans a disk or network call. Each profile or
                // settings change replaces the immutable configuration.
                pending = Record(history, frame, stars, "Pending");
                if (StillCurrent()) {
                    if (stage is not null) {
                        destination = RejectedFile.Publish(stage, original.Name, settings.MarkDark);
                        stage = null;
                    }
                    using var protection = destination is null ? null :
                        await RejectedFile.ProtectAsync(destination, expected, token).ConfigureAwait(false);
                    source.Dispose();
                    if (StillCurrent()) {
                        sourceRemoved = SourceFile.DeleteIfUnchanged(frame.Path, identity, StillCurrent);
                    }
                }
            }
            if (!sourceRemoved) {
                history.Update(pending.Value, token.IsCancellationRequested ? "Cancelled" : "Skipped",
                    destination, "Processing stopped or settings changed. Original kept.");
                return;
            }
            history.Update(pending.Value, destination is null ? "Deleted" : "Moved", destination);
            ReportResult(frame, stars.Value, destination is null ? "Deleted" : $"Moved to {destination}");
        } catch (Exception ex) {
            if (!sourceRemoved) {
                string outcome = ex is OperationCanceledException ? "Cancelled" : "Error";
                try {
                    if (pending.HasValue) {
                        history.Update(pending.Value, outcome, destination, ex.Message);
                    } else {
                        Record(history, frame, stars, outcome, ex.Message);
                    }
                } catch (Exception auditError) {
                    Logger.Error($"[{PluginName}] Could not write FITS history.", auditError);
                }
            } else {
                Logger.Warning($"[{PluginName}] File removal completed, but history could not be finalized for {Path.GetFileName(frame.Path)}.");
            }
            throw;
        } finally {
            if (stage is not null) {
                File.Delete(stage);
            }
        }
    }

    private static long Record(FrameHistory history, Frame frame, int? stars,
        string outcome, string? detail = null) =>
        history.Add(frame.Path, frame.SavedUtc, frame.Configuration.Profile,
            frame.Configuration.Settings, stars, outcome, detail);

    private void ReportResult(Frame frame, int stars, string action) {
        string message = $"{Path.GetFileName(frame.Path)} · Valid stars: {stars} · {action}";
        Logger.Info($"[{PluginName}] {message}");
        UpdateStatus(message);
    }

    private void ReportFailure(string message, Exception exception) {
        string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string visible = $"[{PluginName}] {message} ({now})";
        Logger.Error(visible, exception);
        UpdateStatus(visible);
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (lastWarning != today) {
            lastWarning = today;
            Notification.ShowError(visible);
        }
    }

    private void UpdateStatus(string message) {
        string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        Application.Current?.Dispatcher.BeginInvoke(new Action(() => {
            LastResult = $"{timestamp} · {message}";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LastResult)));
        }));
    }
}
