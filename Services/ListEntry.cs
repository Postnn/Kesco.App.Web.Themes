using Clayzor.Lib.Web.Controls.Services;
using System.Globalization;

using Clayzor.Lib.Entities.PersonTypes;

namespace Kesco.App.Web.Themes.Services;

/// <summary>Вход в список каталогов или типов. Наличие return определяет режим списка.</summary>
public sealed record ListEntry(bool Types, SearchMode Mode, string? RequestId, int? Catalog,
    int Client, int[] Preselected)
{
    /// <summary>Явный формат результата выбора.</summary>
    public string? ReturnFormat { get; init; }

    /// <summary>Отделяет ограничения окна от предвыбора и отклоняет неоднозначный адрес.</summary>
    public static ListEntry Parse(Uri address, IEnumerable<string>? origins = null)
    {
        var types = Path.GetFileNameWithoutExtension(address.AbsolutePath).Equals("ListTypes", StringComparison.OrdinalIgnoreCase);
        var query = ClayPageQuery.Parse(address,
            "return", "returnFormat", "ids", "requestId", "returnOrigin", "returnAck", "catid", "clid", "search",
            "_catid", "callbackUrl", "callbackKey", "control", "mvc");
        if (query.ContainsKey("_catid"))
            throw new FormatException("Неподдерживаемое ограничение каталога.");
        if (new[] { "callbackUrl", "callbackKey", "control", "mvc" }.Any(query.ContainsKey))
            throw new FormatException("Неподдерживаемый способ возврата.");
        string? Read(string key) => query.TryGetValue(key, out var value) ? value.ToString() : null;
        static int Number(string value, int min) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture,
            out var result) && result >= min ? result : throw new FormatException("Неверный код в адресе списка.");
        var mode = Read("return") switch { null => SearchMode.Browse, "1" => SearchMode.Single, _ => SearchMode.Multiple };
        var request = SearchEntry.ValidateTransport(address, origins, mode, false, Read);
        if (request != null && Read("return") is not ("1" or "2"))
            throw new FormatException("Неподдерживаемый режим возврата.");
        if (!types && Read("catid") != null) throw new FormatException("Не указан список типов.");
        int? catalog = Read("catid") is string cat ? Number(cat, 1) : null;
        var ids = types && mode == SearchMode.Multiple && Read("ids") is { Length: > 0 } raw
            ? raw.Split(',').Select(x => Number(x.Trim(), 1)).Distinct().ToArray() : [];
        return new(types, mode, request, catalog, Read("clid") is string client ? Number(client, 0) : 0, ids)
        { ReturnFormat = SearchEntry.ParseFormat(Read("returnFormat"), request) };
    }

    /// <summary>Явное ограничение имеет приоритет. Восстановление возможно только среди доступных каталогов.</summary>
    public int? InitialCatalog(PersonTypeOption[] catalogs, int? saved)
    {
        if (Catalog.HasValue)
            return catalogs.Any(x => x.Id == Catalog) ? Catalog : throw new FormatException("Каталог не найден или недоступен.");
        return catalogs.Length == 1 ? catalogs[0].Id : catalogs.Any(x => x.Id == saved) ? saved : null;
    }

    /// <summary>Повторная проверка отсекает отозванные, изменённые и посторонние строки.</summary>
    public static bool CanSend(PersonTypeOption[] original, PersonTypeOption[] fresh, int[] ids)
    {
        if (fresh.Length == 0 || original.Length == 0) return false;
        var allowed = original.Intersect(fresh).Select(x => x.Id).ToHashSet();
        return ids.All(id => id > 0 && allowed.Contains(id));
    }

    /// <summary>Одна строка на код типа, совпадение названий не объединяет ключи.</summary>
    public static PersonTypeOption[] Options(IEnumerable<AvailablePersonType> pairs, int catalog) =>
        pairs.Where(x => x.CatalogId == catalog).DistinctBy(x => x.Id)
            .Select(x => new PersonTypeOption { Id = x.Id, Name = x.ThemeName }).ToArray();
}
