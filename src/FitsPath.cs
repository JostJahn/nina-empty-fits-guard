using System.Runtime.InteropServices;
using System.Text;
using System.Security.Cryptography;

namespace NinaEmptyFits;

/// <summary>
/// Only DARK editing needs a native disk path. Keep user paths in .NET,
/// even on SMB shares without 8.3 aliases. CFITSIO gets a private copy.
/// </summary>
internal sealed class FitsPath : IDisposable {
    internal string Name { get; }
    private FitsPath(string name) => Name = name;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathName(string path, StringBuilder result, uint length);

    internal static FitsPath Copy(Stream source, CancellationToken token) {
        string folder = Path.GetTempPath();
        if (!folder.All(char.IsAscii)) {
            var alias = new StringBuilder(32768);
            uint count = GetShortPathName(folder, alias, (uint)alias.Capacity);
            if (count == 0 || count >= alias.Capacity || !alias.ToString().All(char.IsAscii)) {
                throw new IOException("DARK editing requires an ASCII-compatible temporary directory. Original kept.");
            }
            folder = alias.ToString();
        }
        string name = Path.Combine(folder, $"efg-{Guid.NewGuid():N}.fits");
        var copy = new FitsPath(name);
        using var output = new FileStream(name, FileMode.CreateNew, FileAccess.ReadWrite);
        try {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[128 * 1024];
            int length;
            while ((length = source.Read(buffer)) != 0) {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, length);
                output.Write(buffer, 0, length);
            }
            output.Flush();
            output.Position = 0;
            if (!SHA256.HashData(output).AsSpan().SequenceEqual(hash.GetHashAndReset())) {
                throw new IOException("Temporary DARK copy verification failed.");
            }
            return copy;
        } catch {
            output.Dispose();
            copy.Dispose();
            throw;
        }
    }

    public void Dispose() => File.Delete(Name);
}
