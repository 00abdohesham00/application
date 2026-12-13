using System.Diagnostics;
using PortingStudio.Services;

// "generate <input.mtl> <new-output-dir> [asset-root]" runs the converter; no arguments runs the tests.
if (args.Length >= 3 && args[0] == "generate")
{
    var converted = new MtlMaterialConversionService().Inspect(args[1], args.Length > 3 ? args[3] : null);
    var result = new Xbox360MaterialShaderGenerator().Generate(converted.MaterialDescriptions ?? []);
    Xbox360MaterialShaderGenerator.WritePackage(result, args[2]);
    Console.WriteLine($"{result.Materials.Count} materials, {result.Shaders.Count} shaders -> {args[2]}");
    return 0;
}

int failed = 0, passed = 0;
void Check(string name, bool ok) { if (ok) passed++; else failed++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}"); }
bool Throws<T>(Action action) where T : Exception { try { action(); return false; } catch (T) { return true; } }

var generator = new Xbox360MaterialShaderGenerator();
ConvertedMaterialDescription Material(string name, double opacity = 1, int? illum = null, double[]? kd = null,
    double[]? ks = null, params MaterialTextureReference[] maps) =>
    new(name, null, kd, ks, null, opacity, 32, 1, null, 60, null, null, illum, maps, []);
MaterialTextureReference Map(string property, string path = "a.dds", bool exists = true, params (string, string)[] options) =>
    new(property, path, exists, null, options.ToDictionary(o => o.Item1, o => o.Item2));
Xbox360MaterialBinding One(ConvertedMaterialDescription m, Xbox360ShaderGenerationOptions? o = null) =>
    generator.Generate([m], o).Materials[0];
float[] Constant(Xbox360MaterialBinding b, int register) => b.PixelConstants.Single(c => c.Register == register).Value;

var bump = One(Material("b", maps: Map("bump")));
Check("Height-convention bump maps are not sampled as normals", !bump.RequiresTangents && bump.Samplers.Count == 0);
Check("Bump reinterpretation is opt-in", One(Material("b", maps: Map("map_Bump")), new(TreatBumpAsNormalMap: true)).RequiresTangents);
Check("norm wins over a reinterpreted bump map",
    One(Material("n", maps: [Map("norm", "n.dds"), Map("bump", "h.dds")]), new(TreatBumpAsNormalMap: true)).Samplers.Single().RelativePath == "n.dds");
Check("Missing textures are never bound", One(Material("m", maps: Map("map_Kd", exists: false))).Samplers.Count == 0);
var cutout = One(Material("c", maps: [Map("map_Kd"), Map("map_d")]));
Check("Opaque map_d uses alpha test", cutout.AlphaMode == Xbox360AlphaMode.AlphaTest && cutout.DepthWrite);
Check("Opacity shared with diffuse reads alpha", Constant(cutout, 4)[3] == 1);
var faded = One(Material("f", opacity: 0.25, maps: Map("map_d")));
Check("Faded map_d material blends rather than clipping away", faded.AlphaMode == Xbox360AlphaMode.AlphaBlend && !faded.DepthWrite);
var tiled = Material("t", maps: Map("map_Kd", options: [("-s", "2 4"), ("-o", "0.25 0.5"), ("-clamp", "on")]));
Check("Scale, offset and clamp are applied", Constant(One(tiled), 8).SequenceEqual(new float[] { 2, 4, 0.25f, 0.5f }) && One(tiled).Samplers[0].AddressMode == "Clamp");
Check("Flipped-V offset is re-expressed", Constant(One(tiled, new(TextureVWasFlipped: true)), 8)[3] == -3.5f);
Check("Black Ks disables specular", !One(Material("s", ks: [0, 0, 0])).PixelShader.Equals(One(Material("s", ks: [1, 1, 1])).PixelShader));
var unlit = One(Material("u", illum: 0, ks: [1, 1, 1], maps: [Map("norm"), Map("map_Ks")]));
Check("Unlit materials bind no lighting maps", unlit.Samplers.Count == 0 && !unlit.RequiresTangents);
var hostile = generator.Generate([Material("\"; #include <evil>\n", maps: Map("map_Kd", "x\"*/ evil.dds"))]);
Check("Untrusted names and paths never reach HLSL", hostile.Shaders.Values.All(v => !v.Contains("evil")));
Check("Identical feature sets share shaders", generator.Generate([Material("a"), Material("b")]).Shaders.Count == 2);
Check("Non-finite values are rejected", Throws<InvalidDataException>(() => One(Material("x", kd: [double.NaN, 0, 0]))));
Check("Malformed map option is rejected", Throws<InvalidDataException>(() => One(Material("x", maps: Map("map_Kd", options: ("-s", "Infinity"))))));
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    Check("Cancellation is honored", Throws<OperationCanceledException>(() => generator.Generate([], null, cancelled.Token)));
}

// Every combination of source features, so every reachable permutation gets generated.
var matrix = new List<ConvertedMaterialDescription>();
string[] properties = ["map_Kd", "norm", "map_Ks", "map_Ke", "map_d"];
for (int bits = 0; bits < 32; bits++)
    foreach (int? illum in new int?[] { 0, 1, 2 })
        foreach (double opacity in new[] { 1.0, 0.5 })
            matrix.Add(Material($"p{bits}-{illum}-{opacity}", opacity, illum, null, [1, 1, 1],
                properties.Where((_, i) => (bits & (1 << i)) != 0).Select(p => Map(p)).ToArray()));
var all = generator.Generate(matrix);

string root = Path.Combine(Path.GetTempPath(), "shader-tests-" + Guid.NewGuid().ToString("N"));
try
{
    string output = Path.Combine(root, "package");
    Xbox360MaterialShaderGenerator.WritePackage(all, output);
    Check("Package contains every shader and the bindings", Directory.GetFiles(output).Length == all.Shaders.Count + 1);
    Check("Existing output is never overwritten", Throws<IOException>(() => Xbox360MaterialShaderGenerator.WritePackage(all, output)));

    File.WriteAllText(Path.Combine(root, "d.dds"), "fixture");
    File.WriteAllText(Path.Combine(root, "m.mtl"), "newmtl Brick\nKd 1 1 1\nmap_Kd -s 2 2 1 d.dds\n");
    var parsed = new MtlMaterialConversionService().Inspect(Path.Combine(root, "m.mtl"));
    var brick = One(parsed.MaterialDescriptions![0]);
    Check("Real MTL parser output flows into bindings", brick.Samplers.Count == 1 && Constant(brick, 8)[0] == 2);

    string? compiler = Environment.GetEnvironmentVariable("PORTINGSTUDIO_VKD3D_COMPILER");
    if (string.IsNullOrWhiteSpace(compiler))
        Console.WriteLine("SKIP  HLSL compilation (set PORTINGSTUDIO_VKD3D_COMPILER to vkd3d-compiler)");
    else
    {
        var errors = new List<string>();
        foreach (string name in all.Shaders.Keys)
        {
            var start = new ProcessStartInfo(compiler) { RedirectStandardError = true };
            foreach (string a in new[] { "-x", "hlsl", "-b", "d3dbc", "-p", name.StartsWith("vs") ? "vs_3_0" : "ps_3_0",
                "-e", "main", "-o", Path.Combine(root, name + ".cso"), Path.Combine(output, name) })
                start.ArgumentList.Add(a);
            using var process = Process.Start(start)!;
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) errors.Add($"{name}: {error}");
        }
        errors.Take(3).ToList().ForEach(Console.WriteLine);
        Check($"All {all.Shaders.Count} shaders compile as Shader Model 3.0", errors.Count == 0);
    }
}
finally { if (Directory.Exists(root)) Directory.Delete(root, true); }

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
