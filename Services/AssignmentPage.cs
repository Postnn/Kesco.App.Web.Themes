using Clayzor.Lib.Entities.PersonTypes;
using Clayzor.Lib.Web.Controls.Components.Grid;

namespace Kesco.App.Web.Themes.Services;

/// <summary>Постраничный вывод доступных назначений в заданном пользователем порядке.</summary>
public static class AssignmentPage
{
    /// <summary>Сортирует до разбиения на страницы. Равные значения упорядочены по ключу права.</summary>
    public static IEnumerable<ThemeAssignment> Read(ThemeAssignment[] rows, IEnumerable<SortColumn> order, int page, int size)
    {
        IOrderedEnumerable<ThemeAssignment>? sorted = null;
        foreach (var sort in order)
        {
            object? Key(ThemeAssignment row) => sort.Column switch
            {
                "Responsible" => row.Responsible, "Catalog" => row.Catalog, "Theme" => row.Theme,
                "Author" => row.Author, "Edited" => row.Edited, _ => row.EmployeeName
            };
            sorted = sorted == null ? sort.Desc ? rows.OrderByDescending(Key) : rows.OrderBy(Key)
                : sort.Desc ? sorted.ThenByDescending(Key) : sorted.ThenBy(Key);
        }
        return (sorted ?? rows.OrderBy(x => x.EmployeeName)).ThenBy(x => x.Id).Skip((page-1)*size).Take(size);
    }
}
