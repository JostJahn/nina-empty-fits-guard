using System.Reflection;
using System.Runtime.InteropServices;

[assembly: ComVisible(false)]
[assembly: Guid("96f846fc-6082-46fe-bef0-0cdc246f0d26")]
[assembly: AssemblyMetadata("MinimumApplicationVersion", "3.2.0.9001")]
[assembly: AssemblyMetadata("License", "MPL-2.0")]
[assembly: AssemblyMetadata("LicenseURL", "https://www.mozilla.org/MPL/2.0/")]
[assembly: AssemblyMetadata("Tags", "fits,imaging,stars,quality")]
[assembly: AssemblyMetadata("LongDescription",
    "Analyzes saved FITS light frames using the built-in N.I.N.A. star detector. " +
    "Review the results in the plugin settings or configure rejection by moving " +
    "or deleting files below the selected star-count threshold. " +
    "Empty FITS Guard is especially useful for monitoring programs that keep " +
    "taking exposures even when clouds roll in. At remote observatories, " +
    "moving rejected frames out of the transfer folder before synchronization " +
    "can save bandwidth and avoid unnecessary uploads.")]
