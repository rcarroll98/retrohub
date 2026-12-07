using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace RetroHub.Sync;

public sealed record ArtworkTheme(string Name, string Accent, string Secondary, string Dark);
public static class ArtworkRecipe
{
    public static ArtworkTheme Theme(string system) => system.Trim().ToLowerInvariant() switch
    {
        "ps2" or "iso" or "chd" => new("PlayStation 2", "#4784F5", "#80C8EE", "#101B38"),
        "gamecube" or "gc" or "gcm" => new("GameCube", "#9271DF", "#C4B6F3", "#201934"),
        "wii" or "wbfs" or "rvz" => new("Wii", "#70CCD9", "#D5EBEE", "#16313B"),
        "wiiu" or "wii u" => new("Wii U", "#31BCE5", "#A7E8F8", "#142C3A"),
        "xbox" or "xiso" => new("Xbox", "#8ECF35", "#D0E697", "#182C1A"),
        "xbox360" or "xbox 360" or "xenia" => new("Xbox 360", "#A4CD40", "#D8E9A5", "#232E1A"),
        "psp" or "pbp" or "cso" => new("PSP", "#83ADC8", "#D9E0E8", "#1A2530"),
        "gba" => new("GBA", "#9370E0", "#BFC1F1", "#241D3B"),
        _ => new("Retro", "#75A6AC", "#C7DED8", "#1C2B32")
    };
    public static string Prompt(LibraryEntry game, string description)
    {
        var theme = Theme(game.SystemName);
        string foreground = theme.Name switch { "GameCube" or "GBA" => "lavender", "Xbox" or "Xbox 360" => "lime green", "PlayStation 2" => "blue", "PSP" => "steel blue", "Wii" or "Wii U" => "cyan", _ => "teal" };
        string background = theme.Name switch { "GameCube" or "GBA" => "deep violet", "Xbox" or "Xbox 360" => "dark forest green", "PlayStation 2" => "navy", _ => "charcoal" };
        return "Minimal flat SVG-style silhouette of " + description[..Math.Min(700, description.Length)] + ". "
            + $"Exactly two solid colors: {foreground} silhouette on a solid {background} background. "
            + "One centered object or tightly grouped action, a clean silhouette with gentle curves, slightly more recognizable contour detail, a few essential cutouts, generous empty space, consistent icon scale, straight-on view, wide landscape canvas. "
            + "No shading, no gradients, no texture, no highlights, no shadows, no outlines, no decorative lines, no scenery, no text, no lettering, no logos, no game screenshot, no picture frame.";
    }
    public static Uri LocalEndpoint(string value, int examplePort = 8188)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "http" || uri.UserInfo.Length != 0
            || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/"
            || !(uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip)))
            throw new IOException($"Use a local server address, such as http://127.0.0.1:{examplePort}.");
        return uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? new UriBuilder(uri) { Host = "127.0.0.1" }.Uri : uri;
    }
    // A small standard checkpoint workflow; no cloud/API nodes or custom code.
    public static JsonObject Workflow(string checkpoint, LibraryEntry game, string description, ArtworkFormat format = ArtworkFormat.Compact)
    {
        if (string.IsNullOrWhiteSpace(checkpoint) || checkpoint.Length > 256) throw new IOException("Select an installed image checkpoint first.");
        var graph = JsonNode.Parse("""
        {"3":{"class_type":"KSampler","inputs":{"seed":1,"steps":20,"cfg":6,"sampler_name":"euler","scheduler":"normal","denoise":1,"model":["4",0],"positive":["6",0],"negative":["7",0],"latent_image":["5",0]}},
         "4":{"class_type":"CheckpointLoaderSimple","inputs":{"ckpt_name":""}},
         "5":{"class_type":"EmptyLatentImage","inputs":{"width":512,"height":320,"batch_size":1}},
         "6":{"class_type":"CLIPTextEncode","inputs":{"text":"","clip":["4",1]}},
         "7":{"class_type":"CLIPTextEncode","inputs":{"text":"video game screenshot, gameplay, HUD, user interface, score, text, letters, typography, logo, watermark, human, person, character, photorealistic, busy, excessive detail, border, picture frame","clip":["4",1]}},
         "8":{"class_type":"VAEDecode","inputs":{"samples":["3",0],"vae":["4",2]}},
         "9":{"class_type":"SaveImage","inputs":{"images":["8",0],"filename_prefix":"RetroHub"}}}
        """)!.AsObject();
        graph["4"]!["inputs"]!["ckpt_name"] = checkpoint;
        graph["6"]!["inputs"]!["text"] = Prompt(game, description);
        var size=ArtworkDimensions.Size(format);
        graph["5"]!["inputs"]!["width"]=size.Width; graph["5"]!["inputs"]!["height"]=size.Height;
        if(format==ArtworkFormat.Cover) graph["6"]!["inputs"]!["text"]=Prompt(game,description).Replace("wide landscape canvas","portrait cover canvas");
        // Keep the visual starting point identical across the collection; only motif/palette vary.
        graph["3"]!["inputs"]!["seed"] = 1;
        return graph;
    }
}

public sealed class ComfyArtworkClient(HttpClient http, Uri endpoint)
{
    readonly Uri _endpoint = ArtworkRecipe.LocalEndpoint(endpoint.AbsoluteUri);
    public async Task<IReadOnlyList<string>> CheckpointsAsync(CancellationToken ct)
    {
        using var response = await http.GetAsync(new Uri(_endpoint, "object_info/CheckpointLoaderSimple"), ct); response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await ReadBounded(response.Content, 1024 * 1024, ct));
        return json.RootElement.GetProperty("CheckpointLoaderSimple").GetProperty("input").GetProperty("required").GetProperty("ckpt_name")[0]
            .EnumerateArray().Select(v => v.GetString() ?? "").Where(v => v.Length > 0).Take(256).ToArray();
    }
    public async Task<byte[]> GenerateAsync(string checkpoint, LibraryEntry game, string description, CancellationToken ct, ArtworkFormat format = ArtworkFormat.Compact)
    {
        if (string.IsNullOrWhiteSpace(description)) throw new IOException("A game description is required before generating artwork.");
        using var queued = await http.PostAsJsonAsync(new Uri(_endpoint, "prompt"), new { prompt = ArtworkRecipe.Workflow(checkpoint, game, description,format) }, ct);
        if (!queued.IsSuccessStatusCode) throw new IOException("The local model rejected the image workflow. Select a compatible standard checkpoint.");
        using var accepted = JsonDocument.Parse(await ReadBounded(queued.Content, 256 * 1024, ct));
        string id = accepted.RootElement.GetProperty("prompt_id").GetString() ?? throw new IOException("No local image job was returned.");
        if (!Identifiers.IsId(id)) throw new IOException("Invalid local image job ID.");
        while (true)
        {
            await Task.Delay(1000, ct);
            using var response = await http.GetAsync(new Uri(_endpoint, "history/" + Uri.EscapeDataString(id)), ct); response.EnsureSuccessStatusCode();
            using var history = JsonDocument.Parse(await ReadBounded(response.Content, 1024 * 1024, ct));
            if (!history.RootElement.TryGetProperty(id, out var job)) continue;
            if (job.TryGetProperty("status", out var status) && status.TryGetProperty("status_str", out var state) && state.GetString() == "error")
                throw new IOException("Local image generation failed. Check the model server for memory or model errors.");
            if (!job.TryGetProperty("outputs", out var outputs) || !outputs.TryGetProperty("9", out var output) || !output.TryGetProperty("images", out var images) || images.GetArrayLength() == 0) continue;
            var image = images[0];
            string filename = image.GetProperty("filename").GetString() ?? "", folder = image.GetProperty("subfolder").GetString() ?? "";
            string query = "view?type=output&filename=" + Uri.EscapeDataString(filename) + "&subfolder=" + Uri.EscapeDataString(folder);
            using var picture = await http.GetAsync(new Uri(_endpoint, query), HttpCompletionOption.ResponseHeadersRead, ct); picture.EnsureSuccessStatusCode();
            byte[] bytes = await ReadBounded(picture.Content, 8 * 1024 * 1024, ct);
            if (ScreenScraper.ImageExtension(bytes) != ".png") throw new IOException("The image server did not return a PNG.");
            return bytes;
        }
    }
    static async Task<byte[]> ReadBounded(HttpContent content, int limit, CancellationToken ct)
    {
        using var output = new MemoryStream(); await using var input = await content.ReadAsStreamAsync(ct); byte[] buffer = new byte[8192]; int count;
        while ((count = await input.ReadAsync(buffer, ct)) > 0)
        { if (output.Length + count > limit) throw new IOException("Model response is too large."); output.Write(buffer, 0, count); }
        return output.ToArray();
    }
}
