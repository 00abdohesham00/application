namespace PortingStudio.Models;

public sealed class CompatibilityIssue
{
    public string Severity { get; init; } = "Info";
    public string Category { get; init; } = "";
    public string Asset { get; init; } = "";
    public string Message { get; init; } = "";
    public string Recommendation { get; init; } = "";
    public string CheckStatus { get; init; } = "Checked";
}

public sealed class AssetValidationResult
{
    public string Asset { get; init; } = "";
    public string AssetType { get; init; } = "";
    public string StructuralStatus { get; init; } = "Not inspected";
    public string PlatformStatus { get; init; } = "Unverified";
    public long SizeBytes { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public int? BitsPerPixel { get; init; }
    public int? VertexCount { get; init; }
    public int? FaceCount { get; init; }
    public int? TriangleCount { get; init; }
    public int? UniquePositionCount { get; init; }
    public int? DuplicatePositionCount { get; init; }
    public int? DegenerateTriangleCount { get; init; }
    public int? InconsistentWindingEdgeCount { get; init; }
    public int? MissingUvReferences { get; init; }
    public int? InvalidUvReferences { get; init; }
    public int? MissingNormalReferences { get; init; }
    public int? InvalidNormalReferences { get; init; }
    public bool? FanTriangulationStructurallyPossible { get; init; }
    public long? EstimatedRgbaBytes { get; init; }
    public long? EstimatedMipChainBytes { get; init; }
    /// <summary>Alternative logical payload estimate using BC1 blocks; not a claim of Xbox 360 GPU compatibility.</summary>
    public long? EstimatedBc1MipChainBytes { get; init; }
    /// <summary>Alternative logical payload estimate using BC2/DXT3 blocks; not a claim of Xbox 360 GPU compatibility.</summary>
    public long? EstimatedBc2MipChainBytes { get; init; }
    /// <summary>Alternative logical payload estimate using BC3 blocks; not a claim of Xbox 360 GPU compatibility.</summary>
    public long? EstimatedBc3MipChainBytes { get; init; }
    /// <summary>Alternative logical payload estimate using BC4 single-channel blocks; not a claim of Xbox 360 GPU compatibility.</summary>
    public long? EstimatedBc4MipChainBytes { get; init; }
    /// <summary>Alternative logical payload estimate using BC5 blocks; not a claim of Xbox 360 GPU compatibility.</summary>
    public long? EstimatedBc5MipChainBytes { get; init; }
    public List<string> Notes { get; init; } = [];
}

public sealed class CompatibilityReport
{
    public string RootPath { get; init; } = "";
    public DateTime ScannedAtUtc { get; set; }
    public DateTime AnalyzedAtUtc { get; init; } = DateTime.UtcNow;
    public string ProfileId { get; set; } = "xbox360-conservative";
    public string ProfileName { get; set; } = "Xbox 360 — Conservative (Unverified)";
    public string TargetPlatform { get; set; } = "Xbox 360";
    public string ProfileAssumptions { get; set; } = "";
    public int RecommendedMaxTextureDimension { get; set; }
    public long RecommendedTextureMemoryBudgetBytes { get; set; }
    public int RecommendedMaxTrianglesPerModel { get; set; }
    public List<string> SupportedPreparationOutputs { get; init; } = [];
    public Dictionary<string, string> SeverityRules { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public int ReadinessScore { get; set; } = 100;
    public string Rating { get; set; } = "Not evaluated";
    public int VerifiedCheckCount { get; set; }
    public int UnknownCheckCount { get; set; }
    public int ObjModelCount { get; set; }
    public int ValidObjModelCount { get; set; }
    public int TotalVertices { get; set; }
    public int TotalFaces { get; set; }
    public int TotalTriangles { get; set; }
    public int TotalDuplicatePositions { get; set; }
    public int TotalDegenerateTriangles { get; set; }
    public int TotalInconsistentWindingEdges { get; set; }
    public int InvalidFaces { get; set; }
    public int PpmTextureCount { get; set; }
    public int UnsupportedTextureCount { get; set; }
    public long EstimatedPpmRgbaBytes { get; set; }
    public long EstimatedPpmRgbaWithMipmapsBytes { get; set; }
    public long EstimatedTextureRgbaBytes { get; set; }
    public long EstimatedTextureMipChainBytes { get; set; }
    /// <summary>Aggregate logical BC1 mip-chain estimate across inspected textures; not a target-runtime allocation.</summary>
    public long EstimatedTextureBc1MipChainBytes { get; set; }
    /// <summary>Aggregate logical BC2/DXT3 mip-chain estimate across inspected textures; not a target-runtime allocation.</summary>
    public long EstimatedTextureBc2MipChainBytes { get; set; }
    /// <summary>Aggregate logical BC3 mip-chain estimate across inspected textures; not a target-runtime allocation.</summary>
    public long EstimatedTextureBc3MipChainBytes { get; set; }
    /// <summary>Aggregate logical BC4 single-channel mip-chain estimate across inspected textures; not a target-runtime allocation.</summary>
    public long EstimatedTextureBc4MipChainBytes { get; set; }
    /// <summary>Aggregate logical BC5 mip-chain estimate across inspected textures; not a target-runtime allocation.</summary>
    public long EstimatedTextureBc5MipChainBytes { get; set; }
    public int MaterialLibraryCount { get; set; }
    public int MissingMaterialLibraries { get; set; }
    public int MissingMaterialTextures { get; set; }
    public int MissingMaterialDefinitions { get; set; }
    public int WarningCount => Issues.Count(i => i.Severity == "Warning") + SuppressedWarningIssueCount;
    public int CriticalCount => Issues.Count(i => i.Severity == "Critical") + SuppressedCriticalIssueCount;
    public int InfoCount => Issues.Count(i => i.Severity == "Info") + SuppressedInfoIssueCount;
    public int UnknownCount => Issues.Count(i => i.Severity == "Unknown") + SuppressedUnknownIssueCount;
    public int TotalIssueCount => Issues.Count + SuppressedIssueCount;
    internal HashSet<string> IssueKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal int SuppressedIssueCount { get; set; }
    internal int SuppressedCriticalIssueCount { get; set; }
    internal int SuppressedWarningIssueCount { get; set; }
    internal int SuppressedInfoIssueCount { get; set; }
    internal int SuppressedUnknownIssueCount { get; set; }
    public List<CompatibilityIssue> Issues { get; init; } = [];
    public List<AssetValidationResult> Assets { get; init; } = [];
    public List<string> ConversionRecommendations { get; init; } = [];
    public List<string> ChecksNotPerformed { get; init; } = [];
    public List<string> Limitations { get; init; } = [];
}
