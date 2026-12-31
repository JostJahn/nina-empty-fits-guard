using System.Security.Cryptography;

namespace NinaEmptyFits;

/// <summary>Stages cross-volume moves and only removes a source after verification.</summary>
internal static class RejectedFile {
    internal static string Stage(
        FileStream source, FileInfo original, Settings settings, CancellationToken token, out byte[] expected) {
        string directory = Path.GetFullPath(settings.Destination);
        if (!Directory.Exists(directory)) {
            throw new DirectoryNotFoundException("The selected destination folder is unavailable.");
        }
        if (string.Equals(Path.TrimEndingDirectorySeparator(directory), original.DirectoryName,
                StringComparison.OrdinalIgnoreCase)) {
            throw new IOException("The selected destination is the capture folder.");
        }

        string stage = Path.Combine(directory, $".{Guid.NewGuid():N}.fits-part");
        try {
            source.Position = 0;
            if (settings.MarkDark) {
                // Edit a private copy. The digest must cover the final DARK
                // header, not the LIGHT header of the camera file.
                using var scratch = FitsPath.Copy(source, token);
                using (var fits = new FitsImage(scratch.Name, writable: true)) {
                    fits.MarkDark();
                }
                using (var fits = new FitsImage(scratch.Name)) fits.VerifyDark();
                using var edited = File.OpenRead(scratch.Name);
                expected = CopyWithHash(edited, stage, token);
            } else {
                expected = CopyWithHash(source, stage, token);
            }
            // FAT and SMB can round timestamps or reject attribute writes.
            TrySetTime(() => File.SetCreationTimeUtc(stage, original.CreationTimeUtc));
            TrySetTime(() => File.SetLastWriteTimeUtc(stage, original.LastWriteTimeUtc));
            token.ThrowIfCancellationRequested();
            return stage;
        } catch {
            File.Delete(stage);
            throw;
        }
    }

    private static void TrySetTime(Action apply) {
        try {
            apply();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentOutOfRangeException) {
            NINA.Core.Utility.Logger.Warning("[Empty FITS Guard] Could not preserve a destination timestamp: " + ex.Message);
        }
    }

    // Keep the published copy protected from writes and renames until
    // removal of the verified original has completed.
    internal static async Task<FileStream> ProtectAsync(string destination,
            byte[] expected, CancellationToken token) {
        var file = File.OpenRead(destination);
        try {
            var actual = await SHA256.HashDataAsync(file, token).ConfigureAwait(false);
            if (!actual.AsSpan().SequenceEqual(expected)) {
                throw new IOException("Destination verification failed. The original was kept.");
            }
            return file;
        } catch {
            file.Dispose();
            throw;
        }
    }

    private static byte[] CopyWithHash(FileStream source, string destination, CancellationToken token) {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var copy = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
        byte[] buffer = new byte[128 * 1024];
        int length;
        while ((length = source.Read(buffer)) != 0) {
            token.ThrowIfCancellationRequested();
            copy.Write(buffer, 0, length);
            hash.AppendData(buffer, 0, length);
        }
        copy.Flush(flushToDisk: true);
        return hash.GetHashAndReset();
    }

    internal static string Publish(string stage, string originalName, bool markDark) {
        string directory = Path.GetDirectoryName(stage)!;
        string extension = originalName.EndsWith(".fits.fz", StringComparison.OrdinalIgnoreCase)
            ? originalName[^8..] : Path.GetExtension(originalName);
        string stem = originalName[..^extension.Length] + (markDark ? "_DARK" : "");
        for (int attempt = 0; ; attempt++) {
            string suffix = attempt == 0 ? "" : $"_{attempt}";
            string destination = Path.Combine(directory, stem + suffix + extension);
            try {
                File.Move(stage, destination, overwrite: false);
                return destination;
            } catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) {
                // N.I.N.A. file patterns can produce the same name on different nights.
            }
        }
    }
}
