using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web;
using System.Xml;
using System.Xml.Linq;

internal enum QuickSerpSource
{
    YandexXml,
    YandexLive
}

internal sealed class QuickSerpRequest
{
    public readonly QuickSerpSource Source;
    public readonly int Depth;
    public readonly string Region;
    public readonly string Domain;
    public readonly string Language;
    public readonly string Device;
    public readonly string TargetHost;
    public readonly bool IncludeSubdomains;

    public QuickSerpRequest(QuickSerpSource source, int depth, string region, string domain, string language,
        string device, string target, bool includeSubdomains)
    {
        if (depth < 1 || depth > 100)
            throw new ArgumentOutOfRangeException("depth");
        Source = source;
        Depth = depth;
        if (!string.IsNullOrEmpty(region) && !region.All(c => c >= '0' && c <= '9'))
            throw new ArgumentException("Выбери один регион Яндекса.");
        Region = region;
        Domain = domain;
        Language = language;
        Device = device;
        IncludeSubdomains = includeSubdomains;
        TargetHost = NormalizeTargetHost(target);
    }

    internal static string NormalizeTargetHost(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return null;
        Uri uri;
        string value = target.Trim();
        if (!value.Contains("://"))
            value = "https://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out uri) ||
            (uri.Scheme != "https" && uri.Scheme != "http") || uri.HostNameType != UriHostNameType.Dns ||
            !uri.IdnHost.Contains(".") || uri.UserInfo.Length != 0)
            throw new ArgumentException("Укажи домен сайта, например example.ru.");
        return uri.IdnHost.TrimEnd('.');
    }

    public int PageSize { get { return Source == QuickSerpSource.YandexXml ? Depth : 10; } }
    public int PageCount { get { return (Depth + PageSize - 1) / PageSize; } }
    public decimal PricePerThousand { get { return Source == QuickSerpSource.YandexXml ? 28m : 25m; } }
    internal long RequestCount(long phrases) { return phrases * PageCount; }
    public decimal Estimate(long phrases) { return RequestCount(phrases) * PricePerThousand / 1000m; }

    public Uri BuildUri(string savedUrl, string phrase, int pageIndex)
    {
        Uri saved;
        if (!Uri.TryCreate(savedUrl, UriKind.Absolute, out saved) || saved.Host != "xmlriver.com" || !string.IsNullOrEmpty(saved.UserInfo))
            throw new ArgumentException("В настройках XMLRiver нужен URL из твоего кабинета.");
        var credentials = HttpUtility.ParseQueryString(saved.Query);
        if (string.IsNullOrWhiteSpace(credentials["user"]) || string.IsNullOrWhiteSpace(credentials["key"]))
            throw new ArgumentException("В URL XMLRiver отсутствуют параметры учётной записи.");
        if (string.IsNullOrWhiteSpace(phrase) || phrase.Length > 4096 || phrase.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            throw new ProviderException(2);
        if (pageIndex < 0 || pageIndex >= PageCount)
            throw new ArgumentOutOfRangeException("pageIndex");

        string endpoint = Source == QuickSerpSource.YandexXml ? "/yandex/xml" : "/search_yandex/xml";
        var parameters = new Dictionary<string, string>
        {
            { "user", credentials["user"] }, { "key", credentials["key"] }, { "query", phrase },
            { "page", pageIndex.ToString(CultureInfo.InvariantCulture) },
            { "device", Device }
        };
        if (Source == QuickSerpSource.YandexXml)
        {
            parameters["format"] = "xml";
            parameters["groupby"] = "attr=.mode=flat.groups-on-page=" + Depth.ToString(CultureInfo.InvariantCulture) + ".docs-in-group=1";
        }
        else
        {
            parameters["groupby"] = "10";
            AddIfSet(parameters, "lang", Language);
        }
        AddIfSet(parameters, "lr", Region);
        AddIfSet(parameters, "domain", Domain);
        return new UriBuilder("https", "xmlriver.com")
        {
            Path = endpoint,
            Query = string.Join("&", parameters.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)))
        }.Uri;
    }

    private static void AddIfSet(IDictionary<string, string> target, string name, string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            target[name] = value;
    }

    public bool Matches(Uri uri)
    {
        string host = uri.IdnHost.TrimEnd('.');
        return TargetHost != null && (string.Equals(host, TargetHost, StringComparison.OrdinalIgnoreCase) ||
            (IncludeSubdomains && host.EndsWith("." + TargetHost, StringComparison.OrdinalIgnoreCase)));
    }
}

internal sealed class QuickSerpItem
{
    public readonly int Position;
    public readonly Uri Url;
    public readonly string Title;
    public readonly string Snippet;

    internal QuickSerpItem(int position, Uri url, string title, string snippet)
    {
        Position = position;
        Url = url;
        Title = title;
        Snippet = snippet;
    }
}

internal sealed class QuickSerpPage
{
    public readonly QuickSerpItem[] Items;
    public readonly int Slots;
    public readonly long? DocsCount;

    internal QuickSerpPage(QuickSerpItem[] items, int slots, long? docsCount)
    {
        Items = items;
        Slots = slots;
        DocsCount = docsCount;
    }

    public static QuickSerpPage Parse(string text, int offset)
    {
        if (text.TrimStart().StartsWith("{", StringComparison.Ordinal))
        {
            var error = WordstatData.Json().DeserializeObject(text) as Dictionary<string, object>;
            if (error != null)
                WordstatData.CheckProviderError(error);
            throw new InvalidDataException("XMLRiver returned JSON instead of search XML.");
        }
        XDocument xml;
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16000000 };
        using (var raw = new StringReader(text))
        using (var reader = XmlReader.Create(raw, settings))
            xml = XDocument.Load(reader);
        var response = xml.Root == null ? null : Child(xml.Root, "response");
        if (response == null)
            throw new InvalidDataException("Missing XMLRiver response.");
        var fault = Child(response, "error");
        if (fault != null)
        {
            int code;
            if (!int.TryParse((string)fault.Attribute("code"), NumberStyles.None, CultureInfo.InvariantCulture, out code))
                throw new InvalidDataException("Missing XMLRiver error code.");
            if (code == 15)
                return new QuickSerpPage(new QuickSerpItem[0], 0, 0);
            throw new ProviderException(code);
        }
        var results = Child(response, "results");
        if (results == null)
            throw new InvalidDataException("Missing search results in XMLRiver response.");
        var grouped = Child(results, "grouping");
        var groups = (grouped ?? results).Elements().Where(item => item.Name.LocalName == "group").ToArray();
        if (groups.Length == 0)
            throw new InvalidDataException("Missing search result groups in XMLRiver response.");

        var items = new List<QuickSerpItem>();
        for (int i = 0; i < groups.Length; i++)
        {
            var organic = groups[i].Elements().FirstOrDefault(doc =>
                doc.Name.LocalName == "doc" && IsOrganic(Child(doc, "contenttype")));
            if (organic == null)
                continue;
            Uri url;
            if (!Uri.TryCreate(Read(organic, "url"), UriKind.Absolute, out url) ||
                (url.Scheme != "http" && url.Scheme != "https") || !string.IsNullOrEmpty(url.UserInfo))
                throw new InvalidDataException("Invalid organic result URL.");
            var snippet = Child(organic, "passages");
            string content = snippet == null ? "" : string.Join(" ", snippet.Elements().Where(p => p.Name.LocalName == "passage").Select(p => p.Value));
            items.Add(new QuickSerpItem(offset + i + 1, url, Read(organic, "title"), content));
        }
        long docs;
        var found = response.Elements().FirstOrDefault(node => node.Name.LocalName == "found" && (string)node.Attribute("priority") == "all");
        long? total = found != null && long.TryParse(found.Value, NumberStyles.None, CultureInfo.InvariantCulture, out docs) ? (long?)docs : null;
        return new QuickSerpPage(items.ToArray(), groups.Length, total);
    }

    private static bool IsOrganic(XElement type)
    {
        return type == null || string.IsNullOrWhiteSpace(type.Value) ||
            string.Equals(type.Value.Trim(), "organic", StringComparison.OrdinalIgnoreCase);
    }

    private static XElement Child(XElement parent, string name)
    {
        return parent.Elements().FirstOrDefault(node => node.Name.LocalName == name);
    }

    private static string Read(XElement parent, string name)
    {
        var value = Child(parent, name);
        return value == null ? "" : value.Value;
    }
}

internal sealed class QuickSerpResult
{
    public readonly List<QuickSerpItem> Items = new List<QuickSerpItem>();
    public QuickSerpItem Match;
    public long? DocsCount;

    public static QuickSerpResult Collect(QuickSerpRequest request, string phrase,
        Func<QuickSerpRequest, string, int, CancellationToken, QuickSerpPage> fetch, CancellationToken token)
    {
        var result = new QuickSerpResult();
        for (int page = 0; page < request.PageCount; page++)
        {
            token.ThrowIfCancellationRequested();
            var next = fetch(request, phrase, page, token);
            if (page == 0)
                result.DocsCount = next.DocsCount;
            var items = next.Items.Where(item => item.Position <= request.Depth).ToArray();
            result.Items.AddRange(items);
            result.Match = items.FirstOrDefault(item => request.Matches(item.Url));
            if (result.Match != null || next.Slots < request.PageSize)
                break;
        }
        return result;
    }
}
