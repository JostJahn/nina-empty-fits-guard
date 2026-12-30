using System.Security.Cryptography;

namespace NinaEmptyFits;

/// <summary>Stages cross-volume moves and only removes a source after verification.</summary>
internal static class RejectedFile {
    internal static string Stage(
        FileStream source, FileInfo original, Settings settings, CancellationToken token) {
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
            byte[] expected = CopyWithHash(source, stage, token);
            using (var copy = File.OpenRead(stage)) {
                if (!SHA256.HashData(copy).AsSpan().SequenceEqual(expected)) {
                    throw new IOException("The copy does not match the source file.");
                }
            }

            if (settings.MarkDark) {
                using (var fits = new FitsImage(stage, writable: true)) {
                    fits.MarkDark();
                }
                using (var fits = new FitsImage(stage)) {
                    fits.VerifyDark();
                }
                using var durable = new FileStream(stage, FileMode.Open, FileAccess.Write);
                durable.Flush(flushToDisk: true);
            }

            File.SetCreationTimeUtc(stage, original.CreationTimeUtc);
            File.SetLastWriteTimeUtc(stage, original.LastWriteTimeUtc);
            var copyInfo = new FileInfo(stage);
            if (copyInfo.CreationTimeUtc != original.CreationTimeUtc ||
                copyInfo.LastWriteTimeUtc != original.LastWriteTimeUtc) {
                throw new IOException("The destination could not preserve the FITS timestamps.");
            }
            token.ThrowIfCancellationRequested();
            return stage;
        } catch {
            File.Delete(stage);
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
