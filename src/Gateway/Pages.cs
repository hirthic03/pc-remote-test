using System.Collections.Frozen;

namespace PcRemote.Gateway;

/// <summary>
/// The web app's own files, read into memory at the start and served by exact name.
/// There is no path on the disk in any request, so no request can reach another file.
/// </summary>
internal static class Pages
{
    private static readonly FrozenDictionary<string, string> Types = new Dictionary<string, string>
    {
        [".html"] = "text/html; charset=utf-8", [".js"] = "text/javascript; charset=utf-8", [".css"] = "text/css; charset=utf-8",
        [".svg"] = "image/svg+xml", [".png"] = "image/png", [".webmanifest"] = "application/manifest+json", [".woff2"] = "font/woff2",
    }.ToFrozenDictionary();

    public static void Map(WebApplication app)
    {
        var files = Load(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
        // The pattern is written out because the usual one skips every address with a dot in it.
        app.MapFallback("{*path}", async http =>
        {
            var path = http.Request.Path.Value is "/" or null ? "/index.html" : http.Request.Path.Value;
            if (!HttpMethods.IsGet(http.Request.Method) || !files.TryGetValue(path, out var file))
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            http.Response.ContentType = file.Type;
            // Names under /assets change whenever their content changes, so the phone may keep them.
            if (path.StartsWith("/assets/", StringComparison.Ordinal)) http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            await http.Response.Body.WriteAsync(file.Bytes, http.RequestAborted);
        });
    }

    private static FrozenDictionary<string, (string Type, byte[] Bytes)> Load(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "index.html"))) throw new InvalidDataException("The phone app is missing from the program folder.");
        return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => Types.ContainsKey(Path.GetExtension(f)))
            .ToFrozenDictionary(f => "/" + Path.GetRelativePath(folder, f).Replace('\\', '/'), f => (Types[Path.GetExtension(f)], File.ReadAllBytes(f)));
    }
}
