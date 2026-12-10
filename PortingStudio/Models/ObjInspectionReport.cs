namespace PortingStudio.Models;

public sealed class ObjInspectionReport
{
    public string FilePath { get; init; } = "";
    public int VertexCount { get; set; }
    public int TextureCoordinateCount { get; set; }
    public int NormalCount { get; set; }
    public int FaceCount { get; set; }
    public int TriangleCount { get; set; }
    public int InvalidFaceCount { get; set; }
    public int MissingUvReferenceCount { get; set; }
    public int InvalidUvReferenceCount { get; set; }
    public int MissingNormalReferenceCount { get; set; }
    public int InvalidNormalReferenceCount { get; set; }
    public int MaximumPolygonVertices { get; set; }
    public int ObjectDeclarationCount { get; set; }
    public int GroupDeclarationCount { get; set; }
    public int MaterialAssignmentCount { get; set; }
    public int MaterialLibraryReferenceCount { get; set; }
    public double MinX { get; set; }
    public double MinY { get; set; }
    public double MinZ { get; set; }
    public double MaxX { get; set; }
    public double MaxY { get; set; }
    public double MaxZ { get; set; }
    public List<string> Warnings { get; init; } = [];
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
    public double Depth => MaxZ - MinZ;
    public bool HasBounds { get; set; }
    public bool CanFanTriangulateStructurally { get; set; }
    public bool IsValid => HasBounds && FaceCount > 0 && InvalidFaceCount == 0;
}
