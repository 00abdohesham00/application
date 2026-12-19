using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Xbox360TextureResourcePackageVerificationReport(
    string LayoutPath,
    string PackagePath,
    bool IsValid,
    long ActualPackageBytes,
    long RequiredPackageBytes,
    string PackageSha256,
    Xbox360TextureResourceLayout? Layout,
    IReadOnlyList<string> Errors);

/// <summary>
/// Verifies that an explicit Xenos resource-layout descriptor references byte
/// ranges contained by a real package file, and computes the package SHA-256
/// from the same bounded read-only handle. This validates file/descriptor
/// consistency only; it does not certify GPU allocation sizes or native XPR/XG.
/// </summary>
public sealed class Xbox360TextureResourcePackageVerifier
{
    public Xbox360TextureResourcePackageVerificationReport Verify(
        string layoutPath,
        string packagePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        cancellationToken.ThrowIfCancellationRequested();

        string fullLayoutPath = Path.GetFullPath(layoutPath);
        string fullPackagePath = Path.GetFullPath(packagePath);
        Xbox360TextureResourceLayout? layout = null;
        long actualBytes = 0;
        long requiredBytes = 0;
        string sha256 = string.Empty;
        var errors = new List<string>();

        try
        {
            layout = new Xbox360TextureResourceLayoutReader().Read(
                fullLayoutPath, cancellationToken);
            Xbox360TextureResourceLayoutValidation validation =
                new Xbox360TextureResourceLayoutReader().Validate(layout, cancellationToken);
            if (!validation.IsValid)
                errors.AddRange(validation.Errors);
            requiredBytes = validation.DeclaredPackageEnd;

            if (!File.Exists(fullPackagePath))
                throw new FileNotFoundException("Xenos resource package was not found.", fullPackagePath);
            FileSystemPathSafety.RejectReparsePoints(fullPackagePath, "Xenos resource package");

            using var stream = new FileStream(
                fullPackagePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.SequentialScan);
            actualBytes = stream.Length;
            if (actualBytes <= 0 || actualBytes > Xbox360TextureResourceLayoutReader.MaximumPackageBytes)
                throw new InvalidDataException("Xenos resource package is empty or exceeds the 512 MiB safety limit.");
            if (actualBytes < requiredBytes)
                errors.Add($"Package contains {actualBytes} bytes but the layout requires at least {requiredBytes} bytes.");

            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[64 * 1024];
            long bytesRead = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = stream.Read(buffer, 0, buffer.Length);
                if (count == 0)
                    break;
                hash.AppendData(buffer, 0, count);
                bytesRead = checked(bytesRead + count);
            }

            if (bytesRead != actualBytes || stream.Length != actualBytes)
                throw new IOException("Xenos resource package length changed while it was being verified.");
            sha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(layout.PackageSha256) ||
                layout.PackageSha256.Length != 64 ||
                !layout.PackageSha256.All(Uri.IsHexDigit))
                errors.Add("Xenos resource layout does not contain a valid package SHA-256 identity.");
            else if (!string.Equals(layout.PackageSha256, sha256, StringComparison.OrdinalIgnoreCase))
                errors.Add("Xenos resource package SHA-256 does not match the identity recorded in its layout descriptor.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or
                                   UnauthorizedAccessException or ArgumentException or
                                   JsonException or NotSupportedException or OverflowException or
                                   InvalidOperationException)
        {
            errors.Add(ex.Message);
        }

        return new(
            fullLayoutPath,
            fullPackagePath,
            errors.Count == 0 && layout is not null,
            actualBytes,
            requiredBytes,
            sha256,
            layout,
            errors.AsReadOnly());
    }
}
