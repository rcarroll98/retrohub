using RetroHub.Sync;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;

if (args.Length is < 3 or > 7) throw new ArgumentException("Usage: <app database> <generated covers directory> <test output PNG> [title substring] [abstract] [cached raw model JSON] [Compact|Cover|Banner]");
string temporary = Path.Combine(Path.GetTempPath(), "retrohub-local-art-test-" + Guid.NewGuid().ToString("N") + ".db");
// Caller supplies a SQLite backup, so no live database files are copied mid-transaction.
File.Copy(args[0], temporary);
try
{
    using var catalog = Catalog.Open(temporary, "local_art_test", "Local artwork test");
    var game = catalog.Library().First(g => g.Title.Contains(args.Length >= 4 ? args[3] : "Luigi", StringComparison.OrdinalIgnoreCase));
    var description = catalog.OfflineDescriptionFor(game) ?? throw new Exception("No matching offline description.");
    using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromMinutes(10) };
    var client = new ComfyArtworkClient(http, new Uri("http://127.0.0.1:8188/"));
    using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(10));
    bool minimal = args.Length >= 5 && args[4] == "abstract";
    var textEndpoint = new Uri("http://127.0.0.1:11434/");
    SilhouettePlan plan;
    if(args.Length>=6) plan=OllamaSilhouette.Validate(await File.ReadAllTextAsync(args[5]),description.Text,"cached local-model output");
    else
    {
        var textModels = await new OllamaMetadata(http, textEndpoint).ModelsAsync(stop.Token);
        string textModel = Environment.GetEnvironmentVariable("RETROHUB_ART_TEST_MODEL") ?? textModels.First();
        plan = await new OllamaSilhouette(http, textEndpoint).GenerateAsync(textModel, game.Title, description.Text, stop.Token,
            json => File.WriteAllText(Path.ChangeExtension(args[2], ".model-output.json"), json));
    }
    Console.WriteLine("AI subject: " + plan.Subject + "; evidence: " + plan.Evidence);
    string checkpoint = minimal ? "AI-generated vector geometry" : (await client.CheckpointsAsync(stop.Token)).First(n => n.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase));
    Console.WriteLine($"Generating {game.Title} with {checkpoint}; source: {description.SourceTitle}");
    var timer = Stopwatch.StartNew();
    var format=args.Length==7?Enum.Parse<ArtworkFormat>(args[6],true):ArtworkFormat.Compact;
    byte[] png = minimal ? AbstractArtwork.Render(game, plan,format) : await client.GenerateAsync(checkpoint, game, plan.Subject, stop.Token,format);
    int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)), height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
    if ((width,height) != ArtworkDimensions.Size(format)) throw new Exception($"Unexpected render dimensions: {width}x{height}");
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[2]))!);
    await File.WriteAllBytesAsync(args[2], png);
    if (minimal)
        await File.WriteAllTextAsync(Path.ChangeExtension(args[2], ".svg"), AbstractArtwork.Svg(game, plan,format));
    await File.WriteAllTextAsync(Path.ChangeExtension(args[2], ".plan.json"), JsonSerializer.Serialize(plan));
    Directory.CreateDirectory(args[1]); string cover = Path.Combine(args[1], game.Id + ".png");
    // Never replace an existing generated or official/imported cover.
    string parent = Directory.GetParent(args[1])!.FullName;
    if (!File.Exists(cover) && !new[] { ".png", ".jpg", ".jpeg" }.Any(ext => File.Exists(Path.Combine(parent, game.Id + ext))))
        await File.WriteAllBytesAsync(cover, png);
    Console.WriteLine($"PASS: {(minimal ? "abstract template" : "real local model")} rendered {width}x{height} in {timer.Elapsed.TotalSeconds:F1}s; {png.Length:N0} bytes. Saved {Path.GetFullPath(args[2])}");
}
finally
{
    foreach (string suffix in new[] { "", "-wal", "-shm" }) if (File.Exists(temporary + suffix)) File.Delete(temporary + suffix);
}
