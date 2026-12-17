using Clayzor.Lib.Web.Controls.Services;
using System.Globalization;

namespace Kesco.App.Web.Themes.Services;

/// <summary>Пустые поля не равны явному выбору всех тем или каталогов.</summary>
public sealed record GrantEntry(int? Employee, int? Catalog, int? Theme)
{
    /// <summary>Разрешает только положительные коды сотрудников и неотрицательные координаты.</summary>
    public static GrantEntry Parse(Uri address)
    {
        var query = ClayPageQuery.Parse(address, "uid", "catid", "thid");
        int? Read(string name, int min)
        {
            if (!query.TryGetValue(name, out var raw) || raw.ToString().Length == 0) return null;
            return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id >= min
                ? id : throw new FormatException($"Неверный код в параметре {name}.");
        }
        return new(Read("uid",1), Read("catid",0), Read("thid",0));
    }
}
