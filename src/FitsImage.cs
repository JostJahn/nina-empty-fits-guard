using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NINA.Image.FileFormat.FITS;
using static NINA.Image.FileFormat.FITS.CfitsioNative;

namespace NinaEmptyFits;

/// <summary>Reads or edits the image HDU, including tile-compressed N.I.N.A. FITS.</summary>
internal sealed class FitsImage : IDisposable {
    private IntPtr handle;

    // The disk-only entry point treats characters such as '[' literally.
    [DllImport("cfitsionative.dll", EntryPoint = "ffdkopn", CallingConvention = CallingConvention.Cdecl, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern int OpenDisk(out IntPtr file, string path, IOMODE mode, ref int status);

    [DllImport("cfitsionative.dll", EntryPoint = "ffvcks", CallingConvention = CallingConvention.Cdecl)]
    private static extern int VerifyChecksum(IntPtr file, out int data, out int header, ref int status);

    [DllImport("cfitsionative.dll", EntryPoint = "ffgipr", CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetImageParameters(IntPtr file, int maximumAxes, out BITPIX bitPix,
        out int axes, [Out] int[] sizes, ref int status);

    internal FitsImage(string path, bool writable = false) {
        // Initialize N.I.N.A.'s native loader before calling additional CFITSIO functions.
        RuntimeHelpers.RunClassConstructor(typeof(CfitsioNative).TypeHandle);
        int status = 0;
        OpenDisk(out handle, path, writable ? IOMODE.READWRITE : IOMODE.READONLY, ref status);
        CheckStatus("Open FITS", status);
        try {
            fits_get_img_dim(handle, out int dimensions, out status);
            CheckStatus("Check FITS dimensions", status);
            if (dimensions == 0) {
                fits_movabs_hdu(handle, 2, out _, out status);
                CheckStatus("Open FITS image extension", status);
                fits_get_img_dim(handle, out dimensions, out status);
                CheckStatus("Check FITS dimensions", status);
            }
            if (dimensions != 2) {
                throw new InvalidDataException("The FITS file does not contain a two-dimensional image.");
            }
        } catch {
            Dispose();
            throw;
        }
    }

    internal Dictionary<string, string> ReadHeader() {
        var header = new Dictionary<string, string>(StringComparer.Ordinal);
        fits_get_hdrspace(handle, out int count, out _, out int status);
        CheckStatus("Read FITS header", status);
        for (int index = 1; index <= count; index++) {
            fits_read_keyn(handle, index, out string name, out string value, out _);
            if (!header.TryAdd(name, value.Trim().Trim('\'').Trim()) && name == "IMAGETYP") {
                throw new InvalidDataException("The FITS header contains duplicate IMAGETYP entries.");
            }
        }
        return header;
    }

    internal (ushort[] Pixels, int Width, int Height) ReadPixels() {
        int[] sizes = new int[2];
        int status = 0;
        GetImageParameters(handle, sizes.Length, out BITPIX bitPix, out _, sizes, ref status);
        CheckStatus("Read FITS image parameters", status);
        int width = sizes[0];
        int height = sizes[1];
        if (width < 16 || height < 16) {
            throw new InvalidDataException("The FITS image is too small for star detection.");
        }
        return (read_ushort_pixels(handle, bitPix, 2, checked(width * height)), width, height);
    }

    internal void MarkDark() {
        fits_update_key_str(handle, "IMAGETYP", "DARK", "Originally saved as LIGHT", out int status);
        CheckStatus("Set FITS image type", status);
        fits_write_chksum(handle, out status);
        CheckStatus("Write FITS checksums", status);
    }

    internal void VerifyDark() {
        int status = 0;
        VerifyChecksum(handle, out int data, out int header, ref status);
        CheckStatus("Verify FITS checksums", status);
        if (data != 1 || header != 1 || ReadHeader().GetValueOrDefault("IMAGETYP") != "DARK") {
            throw new InvalidDataException("The DARK label could not be verified.");
        }
    }

    public void Dispose() {
        if (handle == IntPtr.Zero) {
            return;
        }
        IntPtr file = handle;
        handle = IntPtr.Zero;
        fits_close_file(file, out int status);
        CheckStatus("Close FITS", status);
    }
}



