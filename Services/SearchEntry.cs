using Clayzor.Lib.Web.Controls.Services;
using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace Kesco.App.Web.Themes.Services;

/// <summary>Назначение окна поиска. Режим не предоставляет полномочий.</summary>
public enum SearchMode
{
    /// <summary>Просмотр.</summary>
    Browse,
    /// <summary>Возврат одной темы.</summary>
    Single,
    /// <summary>Подтверждаемый выбор.</summary>
    Multiple,
    /// <summary>Независимые отметки.</summary>
    Independent,
    /// <summary>Выбор для чтения вызывающим окном.</summary>
    Hosted,
    /// <summary>Состав каталога.</summary>
    Catalog,
    /// <summary>Прямые назначения получателя.</summary>
    Assignments
}

/// <summary>Разобранный адрес search.aspx. Получатель прав не является текущим сотрудником.</summary>
public sealed record SearchEntry(SearchMode Mode, int? CatalogId, int? RecipientId, int? ClientId,
    int[] Selected, string Search, bool Add)
{
    /// <summary>Фиксированное раскрытие, включая явный сброс.</summary>
    public string? FixedTree { get; init; }
    /// <summary>Раскрытие при отсутствии параметра в БД.</summary>
    public string? FallbackTree { get; init; }
    /// <summary>Идентификатор вызова ClaySelect.</summary>
    public string? RequestId { get; init; }
    /// <summary>Явный формат выбора. Отсутствие параметра сохраняет формат legacy.</summary>
    public string? ReturnFormat { get; init; }

    /// <summary>Ссылка на шаблон обращения. Значения из адреса кодируются один раз.</summary>
    public string? RequestUrl(string? configured)
    {
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) return null;
        var values = new Dictionary<string, string?> { ["Priority"]="2", ["Type"]="3", ["PatternMsg"]="personTypeRequest" };
        if (RequestText != null)
        {
            if (RequestCode == null) values["PatternMsg"] += "1";
            values["p0"] = RequestCode ?? RequestText;
            if (RequestCode != null) values["p1"] = RequestText;
        }
        return QueryHelpers.AddQueryString(url.AbsoluteUri, values);
    }

    private string? RequestText { get; init; }
    private string? RequestCode { get; init; }

    /// <summary>Разбирает только контракт поиска, не исполняя команды из URL.</summary>
    public static SearchEntry Parse(Uri address, IEnumerable<string>? trustedOrigins = null)
    {
        var query = ClayPageQuery.Parse(address,
            "catid", "editCat", "uid", "themesrchmode", "return", "selectedid", "ThemeTreeTemplate",
            "_ThemeTreeTemplate", "pID", "pText", "requestId", "returnOrigin", "returnAck", "returnFormat", "add", "clid", "search",
            "_catid", "callbackUrl", "callbackKey", "control", "mvc");
        if (query.ContainsKey("_catid"))
            throw new FormatException("Неподдерживаемое ограничение каталога.");
        if (new[] { "callbackUrl", "callbackKey", "control", "mvc" }.Any(query.ContainsKey))
            throw new FormatException("Неподдерживаемый способ возврата.");
        string? Read(string key) => query.TryGetValue(key, out var value) ? value.ToString() : null;
        static int Code(string value, int minimum = 1) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id >= minimum
                ? id : throw new FormatException("Неверный код в адресе справочника.");
        bool Flag(string key) => Read(key)?.ToLowerInvariant() switch
        {
            null or "0" or "false" => false, "1" or "true" => true,
            _ => throw new FormatException("Неверный признак режима поиска.")
        };
        var mode = Read("return") switch
        {
            null => SearchMode.Browse, "1" => SearchMode.Single, "2" => SearchMode.Multiple,
            "3" => SearchMode.Independent, "4" => SearchMode.Hosted,
            _ => throw new FormatException("Неизвестный режим возврата.")
        };
        int? catalog = Read("catID") is string cat ? Code(cat) : null;
        int? recipient = Read("uid") is string uid ? Code(uid) : null;
        var assignments = Flag("themesrchmode");
        if (query.ContainsKey("editCat"))
        {
            if (Read("editCat") != "1" || catalog == null || recipient != null || assignments || mode != SearchMode.Independent)
                throw new FormatException("Неоднозначный режим изменения каталога.");
            mode = SearchMode.Catalog;
        }
        else if (assignments || recipient != null)
        {
            if (!assignments || recipient == null || catalog == null)
                throw new FormatException("Не указан каталог или получатель прав.");
            mode = SearchMode.Assignments;
        }
        var request = ValidateTransport(address, trustedOrigins, mode, Flag("add"), Read);
        var format = ParseFormat(Read("returnFormat"), request);
        var selected = Read("selectedid") is { Length: > 0 } ids
            ? ids.Split(',').Select(x => Code(x.Trim(), assignments ? 0 : 1)).Distinct().ToArray() : [];
        return new(mode, catalog, recipient, Read("clid") is string client ? Code(client, 0) : null,
            selected, Read("search") ?? "", Flag("add"))
        {
            RequestText = Read("pText"), RequestCode = Read("pID"),
            FixedTree = Read("ThemeTreeTemplate"), FallbackTree = Read("_ThemeTreeTemplate"), RequestId = request, ReturnFormat = format
        };
    }

    internal static string? ParseFormat(string? format, string? request) =>
        format == null || request != null && format is "items" or "ids"
            ? format : throw new FormatException("Недопустимый формат возврата.");

    internal static object Payload(string? format, int? single, int[] ids, Func<int,string> label)
    {
        if (format == "items") return ids.Select(id => new { value = id, label = label(id) }).ToArray();
        return single.HasValue ? single.Value : ids;
    }

    internal static string? ValidateTransport(Uri address, IEnumerable<string>? trustedOrigins, SearchMode mode,
        bool add, Func<string, string?> Read)
    {
        var request = Read("requestId");
        var origin = Read("returnOrigin");
        if (request != null || origin != null || Read("returnAck") != null)
        {
            if (mode is not (SearchMode.Single or SearchMode.Multiple) || add ||
                request?.Length != 32 || !Guid.TryParseExact(request, "N", out _) ||
                Read("returnAck") is not (null or "1") ||
                !ClayReturnOrigins.Allows(address, origin, trustedOrigins))
                throw new FormatException("Не подтверждён адрес вызывающего окна.");
        }
        return request;
    }
}
