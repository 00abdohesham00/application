using System.Buffers.Binary;
using System.Text.Json;
using PortingStudio.Services;

// "convert <input.dds> <output.bin>" writes the tiled payload plus <output.bin>.json; no arguments runs the tests.
if (args.Length == 3 && args[0] == "convert")
{
    if (new FileInfo(args[1]).Length > 256L * 1024 * 1024) throw new InvalidDataException("DDS exceeds 256 MiB.");
    var s = Xbox360TextureTiler.ConvertDdsBaseLevel(File.ReadAllBytes(args[1]));
    if (File.Exists(args[2]) || File.Exists(args[2] + ".json")) throw new IOException("Output already exists.");
    File.WriteAllBytes(args[2], s.Data);
    File.WriteAllText(args[2] + ".json", JsonSerializer.Serialize(new
    {
        s.Format, s.Width, s.Height, s.PitchInBlocks, s.BytesPerBlock,
        EndianMode = s.EndianMode.ToString(), s.SourceMipCount, ConvertedMipCount = 1, ByteLength = s.Data.Length
    }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"{s.Format} {s.Width}x{s.Height} -> {s.Data.Length:N0} bytes (base level only)");
    return 0;
}

int passed = 0, failed = 0;
void Check(string name, bool ok) { if (ok) passed++; else failed++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}"); }
bool Rejects(byte[] dds) { try { Xbox360TextureTiler.ConvertDdsBaseLevel(dds); return false; } catch (InvalidDataException) { return true; } }

byte[] Dds(string fourCc, int width, int height, int blockBytes)
{
    var data = new byte[128 + (width + 3) / 4 * ((height + 3) / 4) * blockBytes];
    void Put(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    "DDS "u8.CopyTo(data);
    Put(4, 124); Put(12, (uint)height); Put(16, (uint)width); Put(76, 32); Put(80, 4);
    System.Text.Encoding.ASCII.GetBytes(fourCc).CopyTo(data, 84);
    new Random(width * 31 + height).NextBytes(data.AsSpan(128));
    return data;
}

foreach (var (fourCc, blockBytes) in new[] { ("DXT1", 8), ("DXT3", 16), ("DXT5", 16), ("ATI2", 16) })
foreach (var (width, height) in new[] { (1, 1), (4, 4), (132, 68), (256, 256), (640, 360), (1024, 32), (32, 1024) })
{
    byte[] dds = Dds(fourCc, width, height, blockBytes);
    var s = Xbox360TextureTiler.ConvertDdsBaseLevel(dds);
    byte[] back = Xbox360TextureTiling.Untile2D(s.Data, s.WidthInBlocks, s.HeightInBlocks, s.PitchInBlocks, s.BytesPerBlock);
    Xbox360TextureEndian.ApplyInPlace(back, s.EndianMode);
    Check($"{fourCc} {width}x{height} round-trips through the existing untiler",
        back.AsSpan().SequenceEqual(dds.AsSpan(128)) && s.Data.Length % 4096 == 0);
}

Check("Truncated payload is rejected", Rejects(Dds("DXT5", 64, 64, 16)[..^1]));
Check("Uncompressed or unknown formats are rejected", Rejects(Dds("ABCD", 16, 16, 16)));
var cube = Dds("DXT1", 16, 16, 8); cube[113] = 2;
Check("Cubemaps are rejected", Rejects(cube));
var huge = Dds("DXT1", 16, 16, 8); BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(16), uint.MaxValue);
Check("Oversized dimensions are rejected", Rejects(huge));
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
