using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DoubleClickDictionary;

internal enum Accent { British = 1, American = 2 }
internal sealed record Definition(string PartOfSpeech, string Meaning);
internal sealed record DictionaryEntry(string Word, string British, string American, List<Definition> Definitions);

internal sealed partial class YoudaoClient : IDisposable
{
    private const string Origin = "https://dict.youdao.com";
    private const int CacheSize = 256;
    private readonly Dictionary<string, DictionaryEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _cacheOrder = new();

    private readonly HttpClient _http = new(new HttpClientHandler
    {
        UseCookies = false,
        UseDefaultCredentials = false,
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 2 * 1024 * 1024
    };

    [GeneratedRegex(@"^([A-Za-z]+(?:\.[A-Za-z]+)*\.)\s+(.+)$")]
    private static partial Regex DefinitionWithPos();

    internal async Task<DictionaryEntry?> LookupAsync(string word, CancellationToken cancellation)
    {
        if (_cache.TryGetValue(word, out var cached))
            return cached;

        var url = $"{Origin}/jsonapi?q={Uri.EscapeDataString(word)}";
        using var response = await _http.GetAsync(url, cancellation);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        using var data = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation);
        var entry = Parse(data.RootElement, word);

        if (entry is not null && _cache.TryAdd(word, entry))
        {
            _cacheOrder.Enqueue(word);
            if (_cacheOrder.Count > CacheSize)
                _cache.Remove(_cacheOrder.Dequeue());
        }
        return entry;
    }

    internal Task<byte[]> GetAudioAsync(string word, Accent accent, CancellationToken cancellation) =>
        _http.GetByteArrayAsync($"{Origin}/dictvoice?audio={Uri.EscapeDataString(word)}&type={(int)accent}", cancellation);

    internal static DictionaryEntry? Parse(JsonElement data, string queriedWord)
    {
        var word = Get(Get(data, "ec"), "word");
        if (word.ValueKind == JsonValueKind.Array)
            word = word.EnumerateArray().FirstOrDefault();

        var definitions = new List<Definition>();
        foreach (var item in Items(Get(word, "trs")))
        {
            var translation = Text(Get(item, "tran"));
            if (translation.Length != 0)
            {
                definitions.Add(new Definition(Text(Get(item, "pos")), translation));
                continue;
            }

            foreach (var nested in Items(Get(item, "tr")))
            {
                var raw = Get(Get(nested, "l"), "i");
                if (raw.ValueKind == JsonValueKind.String)
                    AddNestedDefinition(definitions, Text(raw));
                else
                    foreach (var line in Items(raw))
                        AddNestedDefinition(definitions, Text(line));
            }
        }

        if (definitions.Count == 0)
        {
            var web = Get(Get(data, "web_trans"), "web-translation");
            var translations = Get(Items(web).FirstOrDefault(), "trans");
            var meanings = Items(translations).Select(item => Text(Get(item, "value")))
                .Where(meaning => meaning.Length != 0).Take(4).ToArray();
            if (meanings.Length == 0)
                return null;
            definitions.Add(new Definition("网络", string.Join("；", meanings)));
        }

        var phrase = Get(word, "return-phrase");
        var title = Text(phrase.ValueKind == JsonValueKind.Object ? Get(Get(phrase, "l"), "i") : phrase);
        return new DictionaryEntry(title.Length > 0 ? title : queriedWord,
            Text(Get(word, "ukphone")), Text(Get(word, "usphone")), definitions);
    }

    private static void AddNestedDefinition(List<Definition> definitions, string line)
    {
        if (line.Length == 0)
            return;

        var parts = DefinitionWithPos().Match(line);
        definitions.Add(parts.Success ?
            new Definition(parts.Groups[1].Value, parts.Groups[2].Value.Trim()) :
            new Definition("", line));
    }

    private static JsonElement Get(JsonElement node, string property) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(property, out var item) ? item : default;

    private static IEnumerable<JsonElement> Items(JsonElement node) =>
        node.ValueKind == JsonValueKind.Array ? node.EnumerateArray() : Array.Empty<JsonElement>();

    private static string Text(JsonElement node) =>
        node.ValueKind == JsonValueKind.String ? node.GetString()?.Trim() ?? "" : "";

    public void Dispose() => _http.Dispose();
}
