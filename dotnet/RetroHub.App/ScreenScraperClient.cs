using System.Net;
using System.Net.Http;
using System.Text;
using RetroHub.Sync;

namespace RetroHub.App;

// One ScreenScraper request at a time, for games already chosen from the library.
static class ScreenScraperClient
{
    const int MaxCover = 8 * 1024 * 1024;
    const long FreeReserve = 6L * 1024 * 1024 * 1024;
    static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(1200);

    public static async Task<string> ScrapeAsync(
        IReadOnlyList<LibraryEntry> games,
        ScreenScraperCredentials credentials,
        string coversDirectory,
        CancellationToken ct,
        Action<string>? progress)
    {
        var missed = new List<string>();
        var updated = 0;
        var requested = false;
        string? stopped = null;
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(40) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "RetroHub");
        foreach (var game in games)
        {
            ct.ThrowIfCancellationRequested();
            if (!ScreenScraper.TrySystemId(game.SystemName, out _))
            {
                missed.Add(Miss(game, "no ScreenScraper system id"));
                Report();
                continue;
            }
            var url = ScreenScraper.SearchUrl(credentials, game.SystemName, game.Title);
            if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var search))
            {
                missed.Add(Miss(game, "no matching title"));
                Report();
                continue;
            }
            await Pace();
            var info = await GetAsync(http, search, 1_500_000, ct);
            if (info.Halt != ScreenScraperHalt.None)
            {
                stopped = ScreenScraper.StopSentence(info.Halt);
                break;
            }
            if (info.TooLarge)
            {
                missed.Add(Miss(game, "response too large"));
                Report();
                continue;
            }
            if (info.Status is < 200 or >= 300)
            {
                missed.Add(Miss(game, "no matching title"));
                Report();
                continue;
            }
            var match = ScreenScraper.Match(info.Text, game.Title);
            if (string.IsNullOrWhiteSpace(match.BoxUrl))
            {
                missed.Add(Miss(game, match.Miss));
                Report();
                continue;
            }
            var media = ScreenScraper.AuthorizedMedia(match.BoxUrl, credentials);
            if (media is null)
            {
                missed.Add(Miss(game, "no box art"));
                Report();
                continue;
            }
            await Pace();
            var image = await GetAsync(http, media, MaxCover, ct);
            if (image.Halt != ScreenScraperHalt.None)
            {
                stopped = ScreenScraper.StopSentence(image.Halt);
                break;
            }
            if (image.Bytes is null || ScreenScraper.ImageExtension(image.Bytes) is null)
            {
                missed.Add(Miss(game, image.TooLarge ? "cover too large" : "no box art"));
                Report();
                continue;
            }
            if (!RoomFor(coversDirectory, image.Bytes.LongLength))
            {
                stopped = "stopped to keep at least 6 GiB of disk free";
                break;
            }
            if (!TrySave(coversDirectory, game.Id, image.Bytes))
            {
                missed.Add(Miss(game, "could not save the cover"));
                Report();
                continue;
            }
            updated++;
            Report();
        }
        var sentence = ScreenScraper.Summary(updated, missed, stopped);
        progress?.Invoke(sentence);
        return sentence;

        void Report() => progress?.Invoke(ScreenScraper.Summary(updated, missed, null));

        async Task Pace()
        {
            if (requested)
                await Task.Delay(Pause, ct);
            requested = true;
        }
    }

    static string Miss(LibraryEntry game, string reason)
    {
        var title = string.IsNullOrWhiteSpace(game.Title) ? "Untitled" : game.Title.Trim();
        return title + " (" + reason + ")";
    }

    static async Task<Reply> GetAsync(HttpClient http, Uri uri, int limit, CancellationToken ct)
    {
        try
        {
            var current = uri;
            for (var hop = 0; hop < 4; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                var status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    var location = response.Headers.Location;
                    if (location is null)
                        return new Reply { Halt = ScreenScraperHalt.Transport };
                    var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                    if (!string.Equals(next.Scheme, "https", StringComparison.OrdinalIgnoreCase) || !ScreenScraper.IsScreenScraperHost(next.IdnHost))
                        return new Reply { Halt = ScreenScraperHalt.Transport };
                    current = next;
                    continue;
                }
                var halt = ScreenScraper.HaltFor(status, "");
                if (halt != ScreenScraperHalt.None)
                    return new Reply { Halt = halt, Status = status };
                if (status is < 200 or >= 300)
                {
                    var detail = await ReadTextAsync(response.Content, 4096, ct);
                    return new Reply { Halt = ScreenScraper.HaltFor(status, detail), Status = status };
                }
                var bytes = await ReadBytesAsync(response.Content, limit, ct);
                if (bytes is null)
                    return new Reply { Status = status, TooLarge = true };
                if (ScreenScraper.ImageExtension(bytes) is not null)
                    return new Reply { Status = status, Bytes = bytes };
                return new Reply { Status = status, Text = Encoding.UTF8.GetString(bytes) };
            }
            return new Reply { Halt = ScreenScraperHalt.Transport };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            return new Reply { Halt = ScreenScraperHalt.Transport };
        }
    }

    static async Task<byte[]?> ReadBytesAsync(HttpContent content, int limit, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct);
            if (read == 0)
                break;
            if (buffer.Length + read > limit)
                return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    static async Task<string> ReadTextAsync(HttpContent content, int limit, CancellationToken ct)
    {
        var bytes = await ReadBytesAsync(content, limit, ct);
        return bytes is null ? "" : Encoding.UTF8.GetString(bytes);
    }

    static bool RoomFor(string directory, long bytes)
    {
        try
        {
            var probe = Directory.Exists(directory) ? directory : Path.GetDirectoryName(Path.GetFullPath(directory)) ?? directory;
            var root = Path.GetPathRoot(Path.GetFullPath(probe));
            if (string.IsNullOrEmpty(root))
                return true;
            return new DriveInfo(root).AvailableFreeSpace - bytes >= FreeReserve;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or DriveNotFoundException)
        {
            return true;
        }
    }

    static bool TrySave(string directory, string gameId, byte[] bytes)
    {
        if (!Identifiers.IsId(gameId))
            return false;
        var ext = ScreenScraper.ImageExtension(bytes);
        if (ext is null)
            return false;
        var target = Path.Combine(directory, gameId + ext);
        var temp = target + ".part";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, target, overwrite: true);
            foreach (var other in new[] { ".png", ".jpg", ".jpeg" })
            {
                if (other.Equals(ext, StringComparison.OrdinalIgnoreCase))
                    continue;
                var old = Path.Combine(directory, gameId + other);
                if (File.Exists(old))
                    File.Delete(old);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch (IOException)
            {
            }
            return false;
        }
    }

    sealed class Reply
    {
        public ScreenScraperHalt Halt { get; init; }
        public int Status { get; init; }
        public string Text { get; init; } = "";
        public byte[]? Bytes { get; init; }
        public bool TooLarge { get; init; }
    }
}
