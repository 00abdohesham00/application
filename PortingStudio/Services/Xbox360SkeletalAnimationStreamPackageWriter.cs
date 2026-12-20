using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Xbox360SkeletalAnimationTrackRecord(
    int JointIndex, int KeyframeCount, long OffsetBytes, long LengthBytes);

public sealed record Xbox360SkeletalAnimationStreamManifest(
    int SchemaVersion,
    string PackageKind,
    string SourceFileName,
    string SourceSha256,
    string ClipName,
    float DurationSeconds,
    int TrackCount,
    int KeyframeCount,
    int RecordSizeBytes,
    string PayloadFileName,
    long PayloadBytes,
    string PayloadSha256,
    IReadOnlyList<Xbox360SkeletalAnimationTrackRecord> Tracks,
    IReadOnlyList<string> Limitations);

public sealed record Xbox360SkeletalAnimationStreamVerification(
    bool IsValid,
    int FilesVerified,
    int TracksVerified,
    int KeyframesVerified,
    long PayloadBytes,
    IReadOnlyList<string> Issues);

public sealed record Xbox360SkeletalAnimationStreamPackageResult(
    string OutputDirectory,
    string ManifestPath,
    string PayloadPath,
    Xbox360SkeletalAnimationStreamManifest Manifest,
    Xbox360SkeletalAnimationStreamVerification Verification);

/// <summary>
/// Writes validated neutral local-space animation samples to a bounded binary
/// intermediate with explicit track offsets and source/payload hashes. This is
/// not an Xbox 360-native animation resource or a proprietary game decoder.
/// </summary>
public sealed class Xbox360SkeletalAnimationStreamPackageWriter
{
    public const string ManifestFileName = "portingstudio-xbox360-animation.json";
    public const string PayloadFileName = "animation.bin";
    public const int KeyframeRecordSizeBytes = 44;
    private const int HeaderSizeBytes = 16;
    private const int TrackHeaderSizeBytes = 8;
    private const int MaximumTracks = 256;
    private const int MaximumKeyframes = 1_000_000;
    private const int MaximumPayloadBytes = 64 * 1024 * 1024;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("PS4ANM01");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        MaxDepth = 32
    };

    public Xbox360SkeletalAnimationStreamPackageResult Write(
        string skeletalInterchangePath,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skeletalInterchangePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(skeletalInterchangePath);
        string output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        if (!File.Exists(source))
            throw new FileNotFoundException("Skeletal animation source was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "Skeletal animation source");
        if (new FileInfo(source).Length is <= 0 or > SkeletalInterchangeFileService.MaximumFileBytes)
            throw new InvalidDataException("Skeletal animation source is outside the supported size limit.");
        if (Directory.Exists(output) || File.Exists(output))
            throw new IOException("Animation-stream output already exists; choose a new directory.");
        string parent = Path.GetDirectoryName(output)
            ?? throw new InvalidOperationException("Animation-stream output has no parent directory.");
        if (!Directory.Exists(parent))
            throw new DirectoryNotFoundException("Create the animation-stream output parent directory first.");
        FileSystemPathSafety.RejectReparsePoints(parent, "Animation-stream output parent");

        string sourceHash = HashFile(source, cancellationToken);
        SkeletalInterchangeLoadResult loaded =
            new SkeletalInterchangeFileService().Load(source, cancellationToken);
        SkeletalAnimationClip clip = loaded.Document.Animation
            ?? throw new InvalidDataException("The skeletal interchange contains no animation clip.");
        if (clip.Tracks.Count is < 1 or > MaximumTracks ||
            loaded.AnimationReport is null ||
            loaded.AnimationReport.KeyframeCount is < 1 or > MaximumKeyframes)
            throw new InvalidDataException("Animation track or keyframe counts exceed the stream package limits.");

        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(1);
            writer.Write(clip.Tracks.Count);
            var records = new List<Xbox360SkeletalAnimationTrackRecord>(clip.Tracks.Count);
            int totalKeyframes = 0;
            foreach (JointAnimationTrack track in clip.Tracks.OrderBy(item => item.JointIndex))
            {
                cancellationToken.ThrowIfCancellationRequested();
                long offset = payload.Position;
                writer.Write(track.JointIndex);
                writer.Write(track.Keyframes.Count);
                foreach (JointTransformKeyframe key in track.Keyframes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    WriteFloat(writer, key.TimeSeconds);
                    WriteFloat(writer, key.Translation.X);
                    WriteFloat(writer, key.Translation.Y);
                    WriteFloat(writer, key.Translation.Z);
                    WriteFloat(writer, key.Rotation.X);
                    WriteFloat(writer, key.Rotation.Y);
                    WriteFloat(writer, key.Rotation.Z);
                    WriteFloat(writer, key.Rotation.W);
                    WriteFloat(writer, key.Scale.X);
                    WriteFloat(writer, key.Scale.Y);
                    WriteFloat(writer, key.Scale.Z);
                }
                long length = checked(TrackHeaderSizeBytes +
                    (long)track.Keyframes.Count * KeyframeRecordSizeBytes);
                records.Add(new(track.JointIndex, track.Keyframes.Count, offset, length));
                totalKeyframes = checked(totalKeyframes + track.Keyframes.Count);
                if (payload.Length > MaximumPayloadBytes)
                    throw new InvalidDataException("Animation stream exceeds the 64 MiB payload limit.");
            }

            if (totalKeyframes != loaded.AnimationReport.KeyframeCount ||
                payload.Length is <= HeaderSizeBytes or > MaximumPayloadBytes)
                throw new InvalidDataException("Animation stream payload size or keyframe totals are invalid.");

            string staging = Path.Combine(parent, ".PortingStudio-AnimationStreams-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                FileSystemPathSafety.RejectReparsePoints(staging, "Animation-stream staging directory");
                string payloadPath = Path.Combine(staging, PayloadFileName);
                byte[] payloadBytes = payload.ToArray();
                using (var stream = new FileStream(payloadPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(payloadBytes);
                    stream.Flush(true);
                }

                var manifest = new Xbox360SkeletalAnimationStreamManifest(
                    1,
                    "PortingStudio.Xbox360SkeletalAnimationStreamIntermediate",
                    Path.GetFileName(source),
                    sourceHash,
                    clip.Name,
                    clip.DurationSeconds,
                    records.Count,
                    totalKeyframes,
                    KeyframeRecordSizeBytes,
                    PayloadFileName,
                    payloadBytes.LongLength,
                    Convert.ToHexString(SHA256.HashData(payloadBytes)),
                    records.AsReadOnly(),
                    [
                        "The binary stores neutral local-space time/translation/quaternion/scale samples in little-endian FLOAT32 form.",
                        "This is an application-defined animation intermediate, not an Xbox 360 XDK/XG/XPR animation resource or runtime animation controller.",
                        "No proprietary PS4 animation decoding, coordinate conversion, retargeting, interpolation, compression, skeleton binding or game-specific timing rules are performed."
                    ]);
                string manifestPath = Path.Combine(staging, ManifestFileName);
                using (var stream = new FileStream(manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, manifest, JsonOptions);
                    stream.Flush(true);
                }

                Xbox360SkeletalAnimationStreamVerification verification =
                    Verify(staging, source, cancellationToken);
                if (!verification.IsValid)
                    throw new InvalidDataException("Generated animation stream failed read-back verification: " +
                        string.Join("; ", verification.Issues.Take(12)));
                if (!string.Equals(sourceHash, HashFile(source, cancellationToken), StringComparison.Ordinal))
                    throw new IOException("Skeletal animation source changed while the stream package was generated.");
                cancellationToken.ThrowIfCancellationRequested();
                if (Directory.Exists(output) || File.Exists(output))
                    throw new IOException("Animation-stream destination appeared during generation; refusing to overwrite it.");
                Directory.Move(staging, output);
                return new(
                    output,
                    Path.Combine(output, ManifestFileName),
                    Path.Combine(output, PayloadFileName),
                    manifest,
                    verification);
            }
            finally
            {
                try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "Skeletal animation stream staging cleanup"); } catch { }
            }
        }
    }

    public Xbox360SkeletalAnimationStreamVerification Verify(
        string packageDirectory,
        string? originalSourcePath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(packageDirectory);
        if (!Directory.Exists(root))
            return Failure("Animation-stream package directory was not found.");
        FileSystemPathSafety.RejectReparsePoints(root, "Animation-stream package root");

        try
        {
            string manifestPath = Path.Combine(root, ManifestFileName);
            string payloadPath = Path.Combine(root, PayloadFileName);
            if (!File.Exists(manifestPath) || !File.Exists(payloadPath))
                return Failure("Animation-stream manifest or binary payload is missing.");
            FileSystemPathSafety.RejectReparsePoints(manifestPath, "Animation-stream manifest");
            FileSystemPathSafety.RejectReparsePoints(payloadPath, "Animation-stream payload");

            byte[] manifestBytes = ReadBoundedFile(manifestPath, 4 * 1024 * 1024);
            if (manifestBytes.Length is <= 0 or > 4 * 1024 * 1024)
                return Failure("Animation-stream manifest exceeds its size limit.");
            using JsonDocument json = JsonDocument.Parse(manifestBytes, new JsonDocumentOptions { MaxDepth = 32 });
            if (json.RootElement.ValueKind != JsonValueKind.Object || HasDuplicateProperties(json.RootElement))
                return Failure("Animation-stream manifest must be a JSON object without duplicate properties.");
            Xbox360SkeletalAnimationStreamManifest? manifest =
                json.RootElement.Deserialize<Xbox360SkeletalAnimationStreamManifest>(JsonOptions);
            if (manifest is null ||
                manifest.SchemaVersion != 1 ||
                manifest.PackageKind != "PortingStudio.Xbox360SkeletalAnimationStreamIntermediate" ||
                manifest.SourceFileName is "." or ".." ||
                string.IsNullOrWhiteSpace(manifest.SourceFileName) ||
                manifest.SourceFileName.Contains('/') || manifest.SourceFileName.Contains('\\') ||
                manifest.SourceFileName.Contains(':') || manifest.SourceFileName.Any(char.IsControl) ||
                !IsSha256(manifest.SourceSha256) ||
                string.IsNullOrWhiteSpace(manifest.ClipName) || manifest.ClipName.Length > 256 ||
                !float.IsFinite(manifest.DurationSeconds) || manifest.DurationSeconds <= 0 ||
                manifest.TrackCount is < 1 or > MaximumTracks ||
                manifest.KeyframeCount is < 1 or > MaximumKeyframes ||
                manifest.RecordSizeBytes != KeyframeRecordSizeBytes ||
                manifest.PayloadFileName != PayloadFileName ||
                manifest.PayloadBytes is <= HeaderSizeBytes or > MaximumPayloadBytes ||
                !IsSha256(manifest.PayloadSha256) ||
                manifest.Tracks is null || manifest.Tracks.Count != manifest.TrackCount ||
                manifest.Limitations is null || manifest.Limitations.Count is < 1 or > 32 ||
                manifest.Limitations.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 4096 || value.Any(char.IsControl)))
                return Failure("Animation-stream manifest schema, provenance or summary is invalid.");

            byte[] bytes = ReadBoundedFile(payloadPath, MaximumPayloadBytes);
            if (bytes.LongLength != manifest.PayloadBytes ||
                !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), manifest.PayloadSha256, StringComparison.OrdinalIgnoreCase))
                return Failure("Animation-stream payload size or SHA-256 does not match its manifest.");
            if (bytes.Length < HeaderSizeBytes ||
                !bytes.AsSpan(0, 8).SequenceEqual(Magic) ||
                BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8, 4)) != 1 ||
                BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12, 4)) != manifest.TrackCount)
                return Failure("Animation-stream binary header is invalid.");

            int cursor = HeaderSizeBytes;
            int totalKeys = 0;
            int tracksVerified = 0;
            int previousJoint = -1;
            foreach (Xbox360SkeletalAnimationTrackRecord track in manifest.Tracks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (track is null || track.JointIndex <= previousJoint ||
                    track.JointIndex is < 0 or > 255 ||
                    track.KeyframeCount is < 1 or > MaximumKeyframes ||
                    totalKeys > MaximumKeyframes - track.KeyframeCount ||
                    track.OffsetBytes != cursor ||
                    track.LengthBytes != TrackHeaderSizeBytes + (long)track.KeyframeCount * KeyframeRecordSizeBytes ||
                    track.LengthBytes > bytes.Length - cursor)
                    return Failure("Animation-stream track directory contains invalid offsets or counts.");
                previousJoint = track.JointIndex;
                if (BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(cursor, 4)) != track.JointIndex ||
                    BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(cursor + 4, 4)) != track.KeyframeCount)
                    return Failure("Animation-stream track header does not match its manifest.");
                cursor += TrackHeaderSizeBytes;
                float previousTime = -1;
                for (int keyIndex = 0; keyIndex < track.KeyframeCount; keyIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReadOnlySpan<byte> key = bytes.AsSpan(cursor, KeyframeRecordSizeBytes);
                    float time = ReadFloat(key, 0);
                    Vector3 translation = new(ReadFloat(key, 4), ReadFloat(key, 8), ReadFloat(key, 12));
                    Quaternion rotation = new(ReadFloat(key, 16), ReadFloat(key, 20), ReadFloat(key, 24), ReadFloat(key, 28));
                    Vector3 scale = new(ReadFloat(key, 32), ReadFloat(key, 36), ReadFloat(key, 40));
                    float rotationLength = rotation.Length();
                    if (!float.IsFinite(time) || time < 0 || time > manifest.DurationSeconds || time <= previousTime ||
                        !IsFinite(translation) || !IsFinite(rotation) || !IsFinite(scale) ||
                        Math.Abs(rotationLength - 1f) > 0.01f ||
                        Math.Abs(scale.X) < 1e-6f || Math.Abs(scale.Y) < 1e-6f || Math.Abs(scale.Z) < 1e-6f)
                        return Failure("Animation-stream keyframe contains invalid time or transform values.");
                    previousTime = time;
                    cursor += KeyframeRecordSizeBytes;
                    totalKeys++;
                }
                tracksVerified++;
            }

            if (cursor != bytes.Length || totalKeys != manifest.KeyframeCount)
                return Failure("Animation-stream payload has trailing bytes or inconsistent keyframe totals.");
            if (originalSourcePath is not null)
            {
                string source = Path.GetFullPath(originalSourcePath);
                FileSystemPathSafety.RejectReparsePoints(source, "Original skeletal animation source");
                if (!File.Exists(source) ||
                    new FileInfo(source).Length is <= 0 or > SkeletalInterchangeFileService.MaximumFileBytes ||
                    !string.Equals(Path.GetFileName(source), manifest.SourceFileName, StringComparison.Ordinal) ||
                    !string.Equals(HashFile(source, cancellationToken), manifest.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    return Failure("Animation-stream source provenance does not match the original skeletal interchange.");

                VerifyPayloadAgainstSource(bytes, manifest, source, cancellationToken);
                if (!string.Equals(HashFile(source, cancellationToken), manifest.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Skeletal animation source changed during source-aware stream verification.");
            }

            var actualFiles = new List<string>();
            var pendingDirectories = new Stack<string>();
            pendingDirectories.Push(root);
            while (pendingDirectories.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string directory = pendingDirectories.Pop();
                if (!string.Equals(directory, root, StringComparison.OrdinalIgnoreCase))
                    return Failure("Animation-stream package contains an unexpected subdirectory.");
                FileSystemPathSafety.RejectReparsePoints(directory, "Animation-stream package directory");
                foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileSystemPathSafety.RejectReparsePoints(entry, "Animation-stream package entry");
                    if (Directory.Exists(entry))
                        return Failure("Animation-stream package contains an unexpected subdirectory.");
                    actualFiles.Add(entry);
                    if (actualFiles.Count + pendingDirectories.Count > 8)
                        return Failure("Animation-stream package contains too many entries.");
                }
            }
            if (actualFiles.Count != 2 ||
                actualFiles.Any(path => !string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase)))
                return Failure("Animation-stream package contains unexpected files or directories.");

            return new(true, 2, tracksVerified, totalKeys, bytes.LongLength, Array.Empty<string>());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                   InvalidDataException or ArgumentException or OverflowException or
                                   InvalidOperationException or NotSupportedException)
        {
            return Failure(ex.Message);
        }

        Xbox360SkeletalAnimationStreamVerification Failure(string issue) =>
            new(false, 0, 0, 0, 0, new[] { issue });
    }

    private static void VerifyPayloadAgainstSource(
        byte[] payload,
        Xbox360SkeletalAnimationStreamManifest manifest,
        string sourcePath,
        CancellationToken cancellationToken)
    {
        SkeletalInterchangeLoadResult loaded =
            new SkeletalInterchangeFileService().Load(sourcePath, cancellationToken);
        SkeletalAnimationClip clip = loaded.Document.Animation
            ?? throw new InvalidDataException("The source skeletal interchange no longer contains an animation clip.");
        JointAnimationTrack[] expectedTracks = clip.Tracks
            .OrderBy(track => track.JointIndex).ToArray();
        int expectedKeyframes = expectedTracks.Sum(track => track.Keyframes.Count);
        if (!string.Equals(clip.Name, manifest.ClipName, StringComparison.Ordinal) ||
            !FloatBitsEqual(clip.DurationSeconds, manifest.DurationSeconds) ||
            expectedTracks.Length != manifest.TrackCount ||
            expectedKeyframes != manifest.KeyframeCount ||
            manifest.Tracks.Count != expectedTracks.Length)
            throw new InvalidDataException("Animation-stream clip identity or track/keyframe totals differ from the source interchange.");

        int cursor = HeaderSizeBytes;
        for (int trackIndex = 0; trackIndex < expectedTracks.Length; trackIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JointAnimationTrack expectedTrack = expectedTracks[trackIndex];
            Xbox360SkeletalAnimationTrackRecord actualTrack = manifest.Tracks[trackIndex];
            long expectedLength = checked(TrackHeaderSizeBytes +
                (long)expectedTrack.Keyframes.Count * KeyframeRecordSizeBytes);
            if (actualTrack.JointIndex != expectedTrack.JointIndex ||
                actualTrack.KeyframeCount != expectedTrack.Keyframes.Count ||
                actualTrack.OffsetBytes != cursor || actualTrack.LengthBytes != expectedLength ||
                BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(cursor, 4)) != expectedTrack.JointIndex ||
                BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(cursor + 4, 4)) != expectedTrack.Keyframes.Count)
                throw new InvalidDataException($"Animation-stream track {trackIndex} directory differs from its source track.");

            cursor += TrackHeaderSizeBytes;
            for (int keyIndex = 0; keyIndex < expectedTrack.Keyframes.Count; keyIndex++)
            {
                if ((keyIndex & 1023) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                JointTransformKeyframe expected = expectedTrack.Keyframes[keyIndex];
                ReadOnlySpan<byte> actual = payload.AsSpan(cursor, KeyframeRecordSizeBytes);
                if (!FloatBitsEqual(ReadFloat(actual, 0), expected.TimeSeconds) ||
                    !FloatBitsEqual(ReadFloat(actual, 4), expected.Translation.X) ||
                    !FloatBitsEqual(ReadFloat(actual, 8), expected.Translation.Y) ||
                    !FloatBitsEqual(ReadFloat(actual, 12), expected.Translation.Z) ||
                    !FloatBitsEqual(ReadFloat(actual, 16), expected.Rotation.X) ||
                    !FloatBitsEqual(ReadFloat(actual, 20), expected.Rotation.Y) ||
                    !FloatBitsEqual(ReadFloat(actual, 24), expected.Rotation.Z) ||
                    !FloatBitsEqual(ReadFloat(actual, 28), expected.Rotation.W) ||
                    !FloatBitsEqual(ReadFloat(actual, 32), expected.Scale.X) ||
                    !FloatBitsEqual(ReadFloat(actual, 36), expected.Scale.Y) ||
                    !FloatBitsEqual(ReadFloat(actual, 40), expected.Scale.Z))
                    throw new InvalidDataException(
                        $"Animation-stream track {trackIndex} keyframe {keyIndex} differs from its source transform.");
                cursor += KeyframeRecordSizeBytes;
            }
        }

        if (cursor != payload.Length)
            throw new InvalidDataException("Source-aware animation comparison found trailing or unconsumed payload bytes.");
    }

    private static bool FloatBitsEqual(float left, float right) =>
        BitConverter.SingleToInt32Bits(left) == BitConverter.SingleToInt32Bits(right);

    private static byte[] ReadBoundedFile(string path, int maximumBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        if (stream.Length is <= 0 || stream.Length > maximumBytes)
            throw new InvalidDataException("Animation-stream file is empty or exceeds its read limit.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1 || stream.Length != bytes.LongLength)
            throw new IOException("Animation-stream file changed while it was being read.");
        return bytes;
    }

    private static void WriteFloat(BinaryWriter writer, float value)
    {
        if (!float.IsFinite(value))
            throw new InvalidDataException("Animation contains a non-finite FLOAT32 value.");
        writer.Write(value);
    }

    private static float ReadFloat(ReadOnlySpan<byte> data, int offset) =>
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4)));

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFinite(Quaternion value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) && float.IsFinite(value.W);

    private static bool IsSha256(string value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static string HashFile(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool HasDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
                if (!names.Add(property.Name) || HasDuplicateProperties(property.Value)) return true;
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in element.EnumerateArray())
                if (HasDuplicateProperties(item)) return true;
        return false;
    }
}
