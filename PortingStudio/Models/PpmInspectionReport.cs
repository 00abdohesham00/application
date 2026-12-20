namespace PortingStudio.Models;

public sealed class PpmInspectionReport
{
    public string FilePath { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public int MaxColorValue { get; init; }
    public int PixelCount => Width * Height;
    public int UniqueColors { get; set; }
    public byte[] RgbPixels { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public bool IsValid => Width > 0 && Height > 0 && RgbPixels.Length == Width * Height * 3 && Warnings.Count == 0;
}
