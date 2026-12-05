using System.Buffers.Text;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace ItemPrices.Core;

/// <summary>
/// Trade search IDs are self-describing (site change verified live 2026-11-11, PoE1 trade and PoE2 trade2).
/// The site no longer stores a search server-side under a short ID. The ID in a search URL, and the
/// <c>id</c> the search API returns (which fetch requests pass as <c>?query=</c>), is the search's
/// <c>query</c> object itself: compact JSON, gzipped, base64url without padding. This mirrors the
/// site's <c>stateUrl()</c>: <c>btoa(gzip(JSON.stringify(query)))</c> with <c>+/</c> mapped to
/// <c>-_</c> and <c>=</c> stripped. <c>sort</c> is not part of it; the site uses its default (price asc).
/// The search API's <c>id</c> decodes to exactly the query JSON that was posted, so an ID encoded
/// here opens the same search as one the server returns. Only the gzip header's OS byte differs,
/// and the site ignores it.
/// </summary>
public static class TradeSearchId
{
    /// <summary>
    /// Encode a search for a trade URL. Accepts the full request body (<c>{"query":…,"sort":…}</c>,
    /// as <see cref="QueryBuilder.TradeQuerySerializer"/> emits) or a bare query object; only the
    /// query object is encoded, byte-for-byte as given.
    /// </summary>
    public static string FromRequestJson(string requestJson)
    {
        using var doc = JsonDocument.Parse(requestJson);
        var query = doc.RootElement.TryGetProperty("query", out var inner) ? inner : doc.RootElement;
        return Encode(query.GetRawText());
    }

    /// <summary>gzip + base64url (no padding) of <paramref name="queryJson"/>.</summary>
    public static string Encode(string queryJson)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(queryJson));
        }
        return Base64Url.EncodeToString(buffer.ToArray());
    }

    /// <summary>The query JSON inside a search ID, from either the site or <see cref="Encode"/>.</summary>
    public static string Decode(string searchId)
    {
        using var gzip = new GZipStream(new MemoryStream(Base64Url.DecodeFromChars(searchId)), CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
