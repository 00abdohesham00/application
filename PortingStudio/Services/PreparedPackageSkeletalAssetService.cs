using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record PreparedPackageSkeletalIntegrationResult(
    string PackageRoot,
    string SkeletalOutputDirectory,
    string InterchangePath,
    string PalettePartitionPath,
    string PackageManifestPath,
    int Vertices,
    int Triangles,
    int Joints,
    int WeightedVertices,
    int MaximumInfluencesPerVertex,
    int AnimationClips,
    int AnimationTracks,
    int AnimationKeyframes,
    int PaletteBatches,
    int FilesVerified,
    string SkinnedVertexStreamDirectory,
    int SkinnedVertexStreamBatches,
    long SkinnedVertexStreamPayloadBytes,
    string? AnimationStreamDirectory,
    long AnimationStreamPayloadBytes,
    bool CoordinateConversionApplied,
    IReadOnlyList<string> CoordinateConversionWarnings);

/// <summary>
/// Adds a validated neutral skeletal interchange and derived preparation streams
/// to an existing prepared package. By default the source document is preserved
/// byte-for-byte; an explicit coordinate transform instead writes a converted
/// neutral interchange and converts its mesh and animation consistently.
/// </summary>
public sealed class PreparedPackageSkeletalAssetService
{
    public const string PackageManifestFileName = "package-manifest.skeletal.json";
    private const int CopyBufferSize = 128 * 1024;

    public PreparedPackageSkeletalIntegrationResult Integrate(
        string preparedPackageRoot,
        string skeletalInterchangePath,
        int maximumPaletteJoints = 75,
        CancellationToken cancellationToken = default,
        MeshCoordinateTransform? coordinateTransform = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(preparedPackageRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(skeletalInterchangePath);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(preparedPackageRoot);
        string source = Path.GetFullPath(skeletalInterchangePath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        if (!File.Exists(source))
            throw new FileNotFoundException("Skeletal interchange file was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");
        FileSystemPathSafety.RejectReparsePoints(source, "Skeletal interchange source");
        if (IsWithin(root, source))
            throw new InvalidOperationException("Select a skeletal interchange source outside the prepared package to avoid importing a package file into itself.");

        var sourceInfo = new FileInfo(source);
        if (sourceInfo.Length is <= 0 or > SkeletalInterchangeFileService.MaximumFileBytes)
            throw new InvalidDataException("Skeletal interchange source is outside the supported size limit.");

        string outputDirectory = Path.Combine(root, "Xbox360-Preparation", "SkeletalAssets");
        string packageManifest = Path.Combine(root, PackageManifestFileName);
        if (Directory.Exists(outputDirectory) || File.Exists(outputDirectory))
            throw new IOException("The prepared package already contains SkeletalAssets output. Use a fresh package or remove that output deliberately.");
        if (File.Exists(packageManifest))
            throw new IOException($"The supplemental package manifest already exists: {PackageManifestFileName}");

        SkeletalInterchangeLoadResult loaded =
            new SkeletalInterchangeFileService().Load(source, cancellationToken);
        CoordinateSystemConversionResult? coordinateConversion = coordinateTransform is null
            ? null
            : new CoordinateSystemConversionService().Convert(
                loaded.Document.Mesh, coordinateTransform, loaded.Document.Animation, cancellationToken);
        SkeletalMeshData outputMesh = coordinateConversion?.Mesh ?? loaded.Document.Mesh;
        SkeletalAnimationClip? outputAnimation =
            coordinateConversion?.Animation ?? loaded.Document.Animation;
        SkeletalPalettePartitionResult partition =
            new SkeletalPalettePartitionService().Partition(
                outputMesh, maximumPaletteJoints, cancellationToken);

        string outputParent = Path.GetDirectoryName(outputDirectory)!;
        FileSystemPathSafety.RejectReparsePoints(outputParent, "Prepared skeletal output parent");
        Directory.CreateDirectory(outputParent);
        FileSystemPathSafety.RejectReparsePoints(outputParent, "Prepared skeletal output parent");

        string staging = Path.Combine(outputParent, ".portingstudio-skeletal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "Prepared skeletal staging directory");
        bool published = false;
        bool manifestCreated = false;
        try
        {
            string interchangeOutput = Path.Combine(staging, "skeleton.psskel.json");
            if (coordinateConversion is null)
                CopyBounded(source, interchangeOutput, sourceInfo.Length, cancellationToken);
            else
                new SkeletalInterchangeFileService().Save(
                    interchangeOutput, outputMesh, outputAnimation, cancellationToken);
            string paletteOutput = Path.Combine(staging, "skeleton.pspalette.json");
            new SkeletalPalettePartitionFileService().Save(
                paletteOutput, Path.GetFileName(source), partition, cancellationToken);

            _ = new SkeletalPalettePartitionFileService().Load(
                paletteOutput, outputMesh, cancellationToken);
            string skinnedStreamDirectory = Path.Combine(staging, "SkinnedVertexStreams");
            Xbox360SkinnedVertexStreamPackageResult skinnedStreams =
                new Xbox360SkinnedVertexStreamPackageWriter().Write(
                    interchangeOutput, paletteOutput, skinnedStreamDirectory, cancellationToken);
            if (!skinnedStreams.Verification.IsValid)
                throw new InvalidDataException("Generated skinned vertex streams failed verification: " +
                    string.Join("; ", skinnedStreams.Verification.Issues));

            Xbox360SkeletalAnimationStreamPackageResult? animationStreams = null;
            if (loaded.Document.Animation is not null)
            {
                animationStreams = new Xbox360SkeletalAnimationStreamPackageWriter().Write(
                    interchangeOutput, Path.Combine(staging, "AnimationStreams"), cancellationToken);
                if (!animationStreams.Verification.IsValid)
                    throw new InvalidDataException("Generated skeletal animation streams failed verification: " +
                        string.Join("; ", animationStreams.Verification.Issues));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (new FileInfo(source).Length != sourceInfo.Length)
                throw new IOException("Skeletal interchange source length changed while it was being integrated.");
            FileSystemPathSafety.RejectReparsePoints(outputParent, "Prepared skeletal output parent");
            if (Directory.Exists(outputDirectory) || File.Exists(outputDirectory))
                throw new IOException("Skeletal output was created by another process during integration.");

            Directory.Move(staging, outputDirectory);
            published = true;

            PreparedPackageManifest manifest = new PreparedPackageManifestService().Create(
                root, packageManifest, source,
                "Prepared package with neutral skeletal mesh, animation and palette-partition sidecars",
                cancellationToken);
            manifestCreated = true;

            PreparedPackageVerificationResult verification =
                new PreparedPackageManifestService().Verify(root, packageManifest, cancellationToken);
            if (!verification.IsValid)
                throw new InvalidDataException(
                    "Supplemental skeletal package manifest failed read-back verification: " +
                    string.Join("; ", verification.Issues));

            SkeletalMeshValidationReport mesh = loaded.MeshReport;
            SkeletalAnimationValidationReport? animation = loaded.AnimationReport;
            return new PreparedPackageSkeletalIntegrationResult(
                root,
                outputDirectory,
                Path.Combine(outputDirectory, "skeleton.psskel.json"),
                Path.Combine(outputDirectory, "skeleton.pspalette.json"),
                packageManifest,
                mesh.VertexCount,
                mesh.TriangleCount,
                mesh.JointCount,
                mesh.WeightedVertexCount,
                mesh.MaximumInfluencesPerVertex,
                animation is null ? 0 : 1,
                animation?.TrackCount ?? 0,
                animation?.KeyframeCount ?? 0,
                partition.Batches.Count,
                verification.VerifiedFileCount,
                Path.Combine(outputDirectory, "SkinnedVertexStreams"),
                skinnedStreams.Manifest.Batches.Count,
                skinnedStreams.Verification.PayloadBytes,
                animationStreams is null ? null : Path.Combine(outputDirectory, "AnimationStreams"),
                animationStreams?.Verification.PayloadBytes ?? 0,
                coordinateConversion is not null,
                coordinateConversion?.Warnings ?? Array.Empty<string>());
        }
        catch
        {
            if (manifestCreated)
            {
                try { File.Delete(packageManifest); } catch { }
            }
            if (published)
            {
                try { if (Directory.Exists(outputDirectory)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    outputDirectory, "Skeletal asset rollback output cleanup"); } catch { }
            }
            throw;
        }
        finally
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "Skeletal asset staging cleanup"); } catch { }
        }
    }

    private static void CopyBounded(
        string source,
        string destination,
        long expectedLength,
        CancellationToken cancellationToken)
    {
        using var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            CopyBufferSize, FileOptions.SequentialScan);
        if (input.Length != expectedLength)
            throw new IOException("Skeletal interchange source changed before it could be copied.");
        using var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            CopyBufferSize, FileOptions.WriteThrough);
        byte[] buffer = new byte[CopyBufferSize];
        long copied = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            copied = checked(copied + read);
            if (copied > expectedLength)
                throw new IOException("Skeletal interchange source grew beyond its inspected length.");
            output.Write(buffer, 0, read);
        }
        if (copied != expectedLength || input.Length != expectedLength)
            throw new IOException("Skeletal interchange source changed or ended early during copy.");
        output.Flush(true);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static bool IsWithin(string root, string path)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string normalizedPath = Path.GetFullPath(path);
        if (string.Equals(normalizedRoot, normalizedPath, StringComparison.OrdinalIgnoreCase))
            return true;
        return normalizedPath.StartsWith(
            normalizedRoot + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }
}
