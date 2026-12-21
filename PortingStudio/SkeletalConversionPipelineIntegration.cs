using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio.Services
{
    public sealed record SkeletalConversionPipelineManifest(
        string Schema,
        string SourceFileName,
        string SourceSha256,
        MeshCoordinateTransform CoordinateTransform,
        int MaximumPaletteJoints,
        string ConvertedSkeletalFile,
        string ConvertedSkeletalSha256,
        string PalettePartitionFile,
        string PalettePartitionSha256,
        string SkinnedStreamDirectory,
        string SkinnedStreamManifestSha256,
        int VertexCount,
        int TriangleCount,
        int JointCount,
        int PaletteBatchCount,
        IReadOnlyList<string> Limitations);

    public sealed record SkeletalConversionPipelineResult(
        string OutputDirectory,
        string ManifestPath,
        string ConvertedSkeletalPath,
        string PalettePartitionPath,
        Xbox360SkinnedVertexStreamPackageResult SkinnedStreams,
        SkeletalConversionPipelineManifest Manifest);

    public sealed record SkeletalConversionPipelineVerification(
        bool IsValid,
        IReadOnlyList<string> Issues,
        SkeletalConversionPipelineManifest? Manifest,
        Xbox360SkinnedVertexStreamVerification? StreamVerification);

    /// <summary>
    /// Runs neutral skeletal conversion, palette partitioning and verified
    /// application-defined vertex/index intermediate export as one staged,
    /// atomic directory operation. It does not produce native Xenos resources.
    /// </summary>
    public sealed class SkeletalConversionPipelineService
    {
        public const string ManifestFileName = "portingstudio-skeletal-conversion-pipeline.json";
        public const string CurrentSchema = "PortingStudio.SkeletalConversionPipeline.v1";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        public SkeletalConversionPipelineResult Build(
            string sourceSkeletalPath,
            string outputDirectory,
            MeshCoordinateTransform transform,
            int maximumPaletteJoints = 75,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sourceSkeletalPath);
            ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
            ArgumentNullException.ThrowIfNull(transform);
            cancellationToken.ThrowIfCancellationRequested();
            transform.Validate();
            if (transform.FlipTextureV)
                throw new ArgumentException(
                    "Texture-V flipping is not part of skeletal coordinate conversion.",
                    nameof(transform));
            if (maximumPaletteJoints is < 1 or > 75)
                throw new ArgumentOutOfRangeException(
                    nameof(maximumPaletteJoints), "Palette limit must be between 1 and 75 joints.");

            string source = Path.GetFullPath(sourceSkeletalPath);
            string output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
            if (!File.Exists(source))
                throw new FileNotFoundException("Skeletal interchange source was not found.", source);
            FileSystemPathSafety.RejectReparsePoints(source, "Skeletal conversion pipeline source");
            if (IsWithin(output, source))
                throw new InvalidOperationException(
                    "The output directory cannot contain the source skeletal interchange file.");
            if (Directory.Exists(output) || File.Exists(output))
                throw new IOException("Skeletal conversion pipeline output already exists; choose a new directory.");

            string parent = Path.GetDirectoryName(output)
                ?? throw new InvalidOperationException("Skeletal conversion output parent could not be determined.");
            Directory.CreateDirectory(parent);
            FileSystemPathSafety.RejectReparsePoints(parent, "Skeletal conversion output parent");

            string staging = Path.Combine(parent,
                "." + Path.GetFileName(output) + ".staging-" + Guid.NewGuid().ToString("N"));
            string sourceHash = HashFile(source, cancellationToken);
            Directory.CreateDirectory(staging);
            FileSystemPathSafety.RejectReparsePoints(staging, "Skeletal conversion staging directory");

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                SkeletalInterchangeFileService interchange = new();
                SkeletalInterchangeLoadResult loaded = interchange.Load(source, cancellationToken);
                CoordinateSystemConversionResult converted =
                    new CoordinateSystemConversionService().Convert(
                        loaded.Document.Mesh, transform, loaded.Document.Animation, cancellationToken);

                string convertedPath = Path.Combine(staging, "converted.psskel.json");
                interchange.Save(convertedPath, converted.Mesh, converted.Animation, cancellationToken);
                SkeletalInterchangeLoadResult convertedReadBack =
                    interchange.Load(convertedPath, cancellationToken);

                SkeletalPalettePartitionResult partition =
                    new SkeletalPalettePartitionService().Partition(
                        convertedReadBack.Document.Mesh, maximumPaletteJoints, cancellationToken);
                string palettePath = Path.Combine(staging, "partition.pspalette.json");
                SkeletalPalettePartitionFileService paletteService = new();
                paletteService.Save(
                    palettePath, Path.GetFileName(convertedPath), partition, cancellationToken);
                SkeletalPalettePartitionLoadResult paletteReadBack =
                    paletteService.Load(palettePath, convertedReadBack.Document.Mesh, cancellationToken);

                string streamDirectory = Path.Combine(staging, "skinned-streams");
                Xbox360SkinnedVertexStreamPackageWriter streamWriter = new();
                Xbox360SkinnedVertexStreamPackageResult streams = streamWriter.Write(
                    convertedPath, palettePath, streamDirectory, cancellationToken);
                Xbox360SkinnedVertexStreamVerification verification =
                    streamWriter.Verify(streamDirectory, cancellationToken);
                if (!verification.IsValid ||
                    verification.VerticesVerified != paletteReadBack.VerifiedVertices ||
                    verification.TrianglesVerified != paletteReadBack.VerifiedTriangles)
                    throw new InvalidDataException(
                        "Skinned vertex/index intermediate did not pass final read-back verification: " +
                        string.Join("; ", verification.Issues.Take(12)));

                cancellationToken.ThrowIfCancellationRequested();
                if (!string.Equals(sourceHash, HashFile(source, cancellationToken), StringComparison.Ordinal))
                    throw new IOException("The source skeletal interchange changed during conversion.");

                string convertedHash = HashFile(convertedPath, cancellationToken);
                string paletteHash = HashFile(palettePath, cancellationToken);
                string streamManifestPath = Path.Combine(
                    streamDirectory, Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName);
                string streamManifestHash = HashFile(streamManifestPath, cancellationToken);
                string[] limitations =
                [
                    "The output is a neutral skeletal interchange plus an application-defined skinned vertex/index intermediate.",
                    "The output is not an Xbox 360 XDK vertex declaration, XG/XPR resource, native GPU fetch descriptor, compiled shader, or console-ready package.",
                    "The 75-joint palette limit is a conservative planning constraint, not a verified title-specific or hardware limit.",
                    "No proprietary PS4 skeleton/animation decoder, retargeting, animation compression, runtime binding, or native Xenos serialization is performed."
                ];
                var manifest = new SkeletalConversionPipelineManifest(
                    CurrentSchema,
                    Path.GetFileName(source),
                    sourceHash,
                    transform,
                    maximumPaletteJoints,
                    Path.GetFileName(convertedPath),
                    convertedHash,
                    Path.GetFileName(palettePath),
                    paletteHash,
                    "skinned-streams",
                    streamManifestHash,
                    convertedReadBack.MeshReport.VertexCount,
                    convertedReadBack.MeshReport.TriangleCount,
                    convertedReadBack.MeshReport.JointCount,
                    paletteReadBack.VerifiedBatches,
                    limitations);

                string manifestPath = Path.Combine(staging, ManifestFileName);
                byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
                using (var manifestStream = new FileStream(
                    manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    32 * 1024, FileOptions.WriteThrough))
                {
                    manifestStream.Write(manifestBytes);
                    manifestStream.Flush(true);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (Directory.Exists(output) || File.Exists(output))
                    throw new IOException("Skeletal conversion output appeared during generation; refusing to overwrite it.");
                Directory.Move(staging, output);

                string finalStreamDirectory = Path.Combine(output, "skinned-streams");
                return new SkeletalConversionPipelineResult(
                    output,
                    Path.Combine(output, ManifestFileName),
                    Path.Combine(output, Path.GetFileName(convertedPath)),
                    Path.Combine(output, Path.GetFileName(palettePath)),
                    streams with
                    {
                        OutputDirectory = finalStreamDirectory,
                        ManifestPath = Path.Combine(
                            finalStreamDirectory, Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName)
                    },
                    manifest);
            }
            catch
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        public SkeletalConversionPipelineVerification Verify(
            string outputDirectory,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
            cancellationToken.ThrowIfCancellationRequested();
            var issues = new List<string>();
            string root = Path.GetFullPath(outputDirectory);
            if (!Directory.Exists(root))
                return new(false, new[] { "Pipeline output directory does not exist." }, null, null);

            try
            {
                FileSystemPathSafety.RejectReparsePoints(root, "Skeletal pipeline verification directory");
                string manifestPath = Path.Combine(root, ManifestFileName);
                if (!File.Exists(manifestPath))
                    return new(false, new[] { "Pipeline manifest is missing." }, null, null);
                FileSystemPathSafety.RejectReparsePoints(manifestPath, "Skeletal pipeline manifest");
                var manifestInfo = new FileInfo(manifestPath);
                if (manifestInfo.Length is <= 0 or > 1024 * 1024)
                    return new(false, new[] { "Pipeline manifest size is outside the 1 MiB verification limit." }, null, null);

                byte[] payload = ReadBoundedManifest(manifestPath, cancellationToken);
                using JsonDocument json = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 });
                if (json.RootElement.ValueKind != JsonValueKind.Object ||
                    HasDuplicateProperties(json.RootElement))
                    return new(false, new[] { "Pipeline manifest JSON is not a unique-property object." }, null, null);

                SkeletalConversionPipelineManifest? manifest =
                    json.RootElement.Deserialize<SkeletalConversionPipelineManifest>(JsonOptions);
                if (manifest is null || manifest.Schema != CurrentSchema ||
                    !IsSha256(manifest.SourceSha256) ||
                    !IsSha256(manifest.ConvertedSkeletalSha256) ||
                    !IsSha256(manifest.PalettePartitionSha256) ||
                    !IsSha256(manifest.SkinnedStreamManifestSha256) ||
                    manifest.MaximumPaletteJoints is < 1 or > 75 ||
                    manifest.VertexCount <= 0 || manifest.TriangleCount <= 0 ||
                    manifest.JointCount <= 0 || manifest.PaletteBatchCount <= 0 ||
                    manifest.Limitations is null || manifest.Limitations.Count == 0)
                    return new(false, new[] { "Pipeline manifest schema or required integrity metadata is invalid." }, manifest, null);

                if (!IsSafeLeafName(manifest.ConvertedSkeletalFile) ||
                    !IsSafeLeafName(manifest.PalettePartitionFile) ||
                    manifest.SkinnedStreamDirectory != "skinned-streams")
                    return new(false, new[] { "Pipeline manifest contains an unsafe artifact path." }, manifest, null);

                cancellationToken.ThrowIfCancellationRequested();
                var expectedRootEntries = new HashSet<string>(
                    [ManifestFileName, manifest.ConvertedSkeletalFile,
                     manifest.PalettePartitionFile, manifest.SkinnedStreamDirectory],
                    OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                foreach (string entry in Directory.EnumerateFileSystemEntries(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Skeletal pipeline packages cannot contain reparse points.");
                    string name = Path.GetFileName(entry);
                    if (!expectedRootEntries.Contains(name))
                        issues.Add($"Unexpected unmanifested item is present in the pipeline package: {name}");
                    bool shouldBeDirectory = string.Equals(
                        name, manifest.SkinnedStreamDirectory,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
                    bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                    if (shouldBeDirectory != isDirectory)
                        issues.Add($"Pipeline package item has the wrong file/directory type: {name}");
                }
                string convertedPath = Path.Combine(root, manifest.ConvertedSkeletalFile);
                string palettePath = Path.Combine(root, manifest.PalettePartitionFile);
                string streamDirectory = Path.Combine(root, manifest.SkinnedStreamDirectory);
                string streamManifestPath = Path.Combine(
                    streamDirectory, Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName);
                foreach (string file in new[] { convertedPath, palettePath, streamManifestPath })
                {
                    if (!File.Exists(file))
                        issues.Add($"Required pipeline artifact is missing: {Path.GetFileName(file)}");
                    else
                        FileSystemPathSafety.RejectReparsePoints(file, "Skeletal pipeline artifact");
                }

                if (issues.Count > 0)
                    return new(false, issues, manifest, null);
                if (!string.Equals(HashFile(convertedPath, cancellationToken),
                    manifest.ConvertedSkeletalSha256, StringComparison.OrdinalIgnoreCase))
                    issues.Add("Converted skeletal interchange SHA-256 does not match the pipeline manifest.");
                if (!string.Equals(HashFile(palettePath, cancellationToken),
                    manifest.PalettePartitionSha256, StringComparison.OrdinalIgnoreCase))
                    issues.Add("Palette partition SHA-256 does not match the pipeline manifest.");
                if (!string.Equals(HashFile(streamManifestPath, cancellationToken),
                    manifest.SkinnedStreamManifestSha256, StringComparison.OrdinalIgnoreCase))
                    issues.Add("Skinned stream manifest SHA-256 does not match the pipeline manifest.");

                SkeletalInterchangeLoadResult converted =
                    new SkeletalInterchangeFileService().Load(convertedPath, cancellationToken);
                if (converted.MeshReport.VertexCount != manifest.VertexCount ||
                    converted.MeshReport.TriangleCount != manifest.TriangleCount ||
                    converted.MeshReport.JointCount != manifest.JointCount)
                    issues.Add("Converted skeletal counts do not match the pipeline manifest.");
                SkeletalPalettePartitionLoadResult palette =
                    new SkeletalPalettePartitionFileService().Load(
                        palettePath, converted.Document.Mesh, cancellationToken);
                if (palette.VerifiedVertices != manifest.VertexCount ||
                    palette.VerifiedTriangles != manifest.TriangleCount ||
                    palette.VerifiedBatches != manifest.PaletteBatchCount)
                    issues.Add("Palette partition counts do not match the pipeline manifest.");

                Xbox360SkinnedVertexStreamVerification streamVerification =
                    new Xbox360SkinnedVertexStreamPackageWriter().Verify(streamDirectory, cancellationToken);
                if (!streamVerification.IsValid)
                    issues.AddRange(streamVerification.Issues.Take(12));
                if (streamVerification.VerticesVerified != manifest.VertexCount ||
                    streamVerification.TrianglesVerified != manifest.TriangleCount)
                    issues.Add("Skinned stream counts do not match the pipeline manifest.");

                return new(issues.Count == 0, issues, manifest, streamVerification);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                JsonException or ArgumentException or NotSupportedException)
            {
                issues.Add(ex.Message);
                return new(false, issues, null, null);
            }
        }

        private static byte[] ReadBoundedManifest(string path, CancellationToken cancellationToken)
        {
            const int maximumBytes = 1024 * 1024;
            using var input = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read,
                32 * 1024, FileOptions.SequentialScan);
            long initialLength = input.Length;
            if (initialLength is <= 0 or > maximumBytes)
                throw new InvalidDataException("Pipeline manifest size is outside the 1 MiB verification limit.");

            using var output = new MemoryStream((int)initialLength);
            byte[] buffer = new byte[32 * 1024];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (output.Length + read > maximumBytes)
                    throw new InvalidDataException("Pipeline manifest exceeded the 1 MiB verification limit while being read.");
                output.Write(buffer, 0, read);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (output.Length != initialLength)
                throw new IOException("Pipeline manifest changed while it was being read.");
            return output.ToArray();
        }

        private static bool IsSafeLeafName(string value) =>
            !string.IsNullOrWhiteSpace(value) &&
            string.Equals(value, Path.GetFileName(value), StringComparison.Ordinal) &&
            value is not "." and not "..";

        private static bool IsSha256(string value) =>
            value is { Length: 64 } && value.All(Uri.IsHexDigit);

        private static bool HasDuplicateProperties(JsonElement root)
        {
            var pending = new Stack<JsonElement>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                JsonElement current = pending.Pop();
                if (current.ValueKind == JsonValueKind.Object)
                {
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (JsonProperty property in current.EnumerateObject())
                    {
                        if (!names.Add(property.Name))
                            return true;
                        pending.Push(property.Value);
                    }
                }
                else if (current.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in current.EnumerateArray())
                        pending.Push(item);
                }
            }
            return false;
        }

        private static string HashFile(string path, CancellationToken cancellationToken)
        {
            using var input = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan);
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[128 * 1024];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        private static bool IsWithin(string directory, string candidate)
        {
            string fullDirectory = Path.GetFullPath(directory);
            string fullCandidate = Path.GetFullPath(candidate);
            string relative = Path.GetRelativePath(fullDirectory, fullCandidate);

            if (Path.IsPathRooted(relative))
                return false;

            if (relative == ".")
                return true;

            string parentPrefix = ".." + Path.DirectorySeparatorChar;
            string alternateParentPrefix = ".." + Path.AltDirectorySeparatorChar;
            return relative != ".." &&
                !relative.StartsWith(parentPrefix, StringComparison.Ordinal) &&
                !relative.StartsWith(alternateParentPrefix, StringComparison.Ordinal);
        }
    }
}

namespace PortingStudio
{
    public partial class MainWindow
    {
        private Button? _buildSkeletalConversionPipelineButton;
        private Button? _cancelSkeletalConversionPipelineButton;
        private CancellationTokenSource? _skeletalConversionPipelineCancellation;

        private void AddSkeletalConversionPipelineButton(WrapPanel toolbar)
        {
            if (_buildSkeletalConversionPipelineButton is null)
            {
                _buildSkeletalConversionPipelineButton = toolbar.Children
                    .OfType<Button>()
                    .FirstOrDefault(button => string.Equals(
                        button.Content?.ToString(), "Build Skeletal Conversion Package",
                        StringComparison.OrdinalIgnoreCase));
                if (_buildSkeletalConversionPipelineButton is null)
                {
                    _buildSkeletalConversionPipelineButton = new Button
                    {
                        Content = "Build Skeletal Conversion Package",
                        Padding = new Thickness(10, 5, 10, 5),
                        Margin = new Thickness(3),
                        ToolTip = "Run coordinate conversion, joint-palette partitioning and verified skinned vertex/index intermediate export as one staged operation."
                    };
                    toolbar.Children.Add(_buildSkeletalConversionPipelineButton);
                }
                _buildSkeletalConversionPipelineButton.Click -= BuildSkeletalConversionPipelineButton_Click;
                _buildSkeletalConversionPipelineButton.Click += BuildSkeletalConversionPipelineButton_Click;
            }

            if (_cancelSkeletalConversionPipelineButton is null)
            {
                _cancelSkeletalConversionPipelineButton = toolbar.Children
                    .OfType<Button>()
                    .FirstOrDefault(button => string.Equals(
                        button.Content?.ToString(), "Cancel Skeletal Pipeline",
                        StringComparison.OrdinalIgnoreCase));
                if (_cancelSkeletalConversionPipelineButton is null)
                {
                    _cancelSkeletalConversionPipelineButton = new Button
                    {
                        Content = "Cancel Skeletal Pipeline",
                        Padding = new Thickness(10, 5, 10, 5),
                        Margin = new Thickness(3),
                        IsEnabled = false,
                        ToolTip = "Cancel the active staged skeletal conversion pipeline."
                    };
                    toolbar.Children.Add(_cancelSkeletalConversionPipelineButton);
                }
                _cancelSkeletalConversionPipelineButton.Click -= CancelSkeletalConversionPipelineButton_Click;
                _cancelSkeletalConversionPipelineButton.Click += CancelSkeletalConversionPipelineButton_Click;
                _cancelSkeletalConversionPipelineButton.IsEnabled = false;
            }
        }

        private async void BuildSkeletalConversionPipelineButton_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog sourceDialog = new()
            {
                Title = "Select a validated neutral skeletal interchange file",
                Filter = "Skeletal interchange (*.psskel.json;*.json)|*.psskel.json;*.json|All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            if (sourceDialog.ShowDialog(this) != true)
                return;

            var optionsDialog = new SkeletalCoordinateOptionsWindow { Owner = this };
            if (optionsDialog.ShowDialog() != true)
                return;

            OpenFolderDialog folderDialog = new()
            {
                Title = "Choose the parent folder for the skeletal conversion package",
                InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(sourceDialog.FileName)) ??
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Multiselect = false
            };
            if (folderDialog.ShowDialog(this) != true)
                return;

            string sourceName = Path.GetFileName(sourceDialog.FileName);
            const string suffix = ".psskel.json";
            string stem = sourceName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                ? sourceName[..^suffix.Length]
                : Path.GetFileNameWithoutExtension(sourceName);
            string outputDirectory = Path.Combine(
                folderDialog.FolderName, stem + ".xbox360-skinning-intermediate");

            using var cancellation = new CancellationTokenSource();
            _skeletalConversionPipelineCancellation = cancellation;
            if (_buildSkeletalConversionPipelineButton is not null)
                _buildSkeletalConversionPipelineButton.IsEnabled = false;
            if (_cancelSkeletalConversionPipelineButton is not null)
                _cancelSkeletalConversionPipelineButton.IsEnabled = true;
            StatusText.Text = "Building skeletal conversion intermediate…";

            try
            {
                SkeletalConversionPipelineResult result = await Task.Run(
                    () => new SkeletalConversionPipelineService().Build(
                        sourceDialog.FileName, outputDirectory, optionsDialog.Transform,
                        cancellationToken: cancellation.Token),
                    cancellation.Token);

                string summary =
                    "SKELETAL CONVERSION INTERMEDIATE COMPLETE\n\n" +
                    $"Source: {sourceDialog.FileName}\n" +
                    $"Vertices / triangles / joints: {result.Manifest.VertexCount:N0} / {result.Manifest.TriangleCount:N0} / {result.Manifest.JointCount:N0}\n" +
                    $"Palette batches: {result.Manifest.PaletteBatchCount:N0}\n" +
                    $"Verified stream files: {result.SkinnedStreams.Verification.FilesVerified:N0}\n" +
                    $"Verified vertices / triangles: {result.SkinnedStreams.Verification.VerticesVerified:N0} / {result.SkinnedStreams.Verification.TrianglesVerified:N0}\n" +
                    $"Output: {result.OutputDirectory}\n" +
                    $"Pipeline manifest: {result.ManifestPath}\n\n" +
                    string.Join("\n\n", result.Manifest.Limitations);
                InspectionText.Text = summary;
                StatusText.Text = "Skeletal conversion intermediate complete";
                MessageBox.Show(this, summary, "Skeletal conversion pipeline",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                StatusText.Text = "Skeletal conversion pipeline cancelled";
                FooterText.Text = "The staging directory was discarded; source files were not modified.";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Skeletal conversion pipeline failed";
                MessageBox.Show(this,
                    "The skeletal conversion pipeline could not complete:\n\n" + ex.Message,
                    "Skeletal conversion pipeline error",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _skeletalConversionPipelineCancellation = null;
                if (_buildSkeletalConversionPipelineButton is not null)
                    _buildSkeletalConversionPipelineButton.IsEnabled = true;
                if (_cancelSkeletalConversionPipelineButton is not null)
                    _cancelSkeletalConversionPipelineButton.IsEnabled = false;
            }
        }

        private void CancelSkeletalConversionPipelineButton_Click(object sender, RoutedEventArgs e)
        {
            _cancelSkeletalConversionPipelineButton?.IsEnabled = false;
            StatusText.Text = "Cancelling skeletal conversion pipeline…";
            _skeletalConversionPipelineCancellation?.Cancel();
        }
    }
}
