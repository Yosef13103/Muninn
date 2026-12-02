using QuickClip.Gallery;
using QuickClip.Library;

namespace QuickClip.Recording;

// Private packet proofs live in a directory owned by this catalog's database, not beside media.
internal sealed partial class ReplaySegmentCatalog
{
    private const string PrivateProofSuffix = ".proof";
    private const int PrivateProofIdLength = 32;

    internal string ProofDirectory => Path.Combine(Path.GetDirectoryName(_database)!,
        Path.GetFileNameWithoutExtension(_database) + ".proofs");

    /// <summary>True only for a GUID-named proof directly inside <see cref="ProofDirectory"/>.
    /// A name check only: file identity and shape are verified separately.</summary>
    internal bool IsPrivateProof(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            string full = Path.GetFullPath(path);
            string name = Path.GetFileName(full);
            return string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(ProofDirectory),
                    StringComparison.OrdinalIgnoreCase) &&
                name.Length == PrivateProofIdLength + PrivateProofSuffix.Length &&
                name.EndsWith(PrivateProofSuffix, StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParseExact(name.AsSpan(0, PrivateProofIdLength), "N", out _);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or
            System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>Pick an unused private proof name. Nothing is created at that name: the native
    /// create-new owns the file. Existing and legacy proofs are never swept, copied or moved.</summary>
    internal string ReserveProofPath()
    {
        string directory = ProofDirectory;
        // Reject known linked/unavailable ancestors before creating anything.
        if (ClipLibrary.IsMomentsPath(directory) ||
            LibraryFiles.InspectPath(directory, directory: true) == ClipAvailability.Unavailable)
            throw new IOException("The private proof directory is unavailable.");
        Directory.CreateDirectory(directory);
        if (LibraryFiles.InspectPath(directory, directory: true) != ClipAvailability.Available)
            throw new IOException("The private proof directory is unavailable.");
        return Path.Combine(directory, Guid.NewGuid().ToString("N") + PrivateProofSuffix);
    }
}
