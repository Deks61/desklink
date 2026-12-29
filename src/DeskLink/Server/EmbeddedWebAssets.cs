using System.Reflection;

namespace DeskLink.Server;

public static class EmbeddedWebAssets
{
    private static readonly Assembly ResourceAssembly = typeof(EmbeddedWebAssets).Assembly;

    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "application/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".ico"] = "image/x-icon"
    };

    private static readonly Lazy<Dictionary<string, string>> ResourceMap = new(BuildResourceMap);

    public static bool TryRead(string requestPath, out byte[] content, out string contentType)
    {
        content = [];
        contentType = "application/octet-stream";

        string normalized = (requestPath ?? "/").Trim();
        if (normalized is "" or "/")
            normalized = "/index.html";

        if (normalized.Contains("..", StringComparison.Ordinal))
            return false;

        string key = "wwwroot" + normalized.Replace('\\', '/');
        if (!ResourceMap.Value.TryGetValue(key, out string? actualName))
            return false;

        using var stream = ResourceAssembly.GetManifestResourceStream(actualName);
        if (stream is null)
            return false;

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        content = ms.ToArray();

        string ext = Path.GetExtension(actualName);
        contentType = MimeTypes.GetValueOrDefault(ext, "application/octet-stream");
        return true;
    }

    private static Dictionary<string, string> BuildResourceMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in ResourceAssembly.GetManifestResourceNames())
        {
            string normalized = name.Replace('\\', '/');
            if (normalized.StartsWith("wwwroot/", StringComparison.OrdinalIgnoreCase))
                map[normalized] = name;
        }
        return map;
    }
}
