using Clayzor.Lib.Entities.PersonTypes;

namespace Kesco.App.Web.Themes.Services;

/// <summary>Отметки одного окна. Фильтрация не меняет выбранный набор.</summary>
public sealed class ThemeSelection(SearchMode mode, IEnumerable<int> initial)
{
    private readonly HashSet<int> _ids = initial.ToHashSet();

    /// <summary>Темы в стабильном порядке для повторной доставки.</summary>
    public int[] Ids => _ids.Order().ToArray();

    /// <summary>Проверка отметки без изменения дерева.</summary>
    public bool Contains(int id) => _ids.Contains(id);

    /// <summary>Отдельные режимы просмотра и выбора. Исключается только конкретный ключ «прочие».</summary>
    public static PersonTheme[] Visible(PersonTheme[] rows, SearchMode mode) =>
        mode == SearchMode.Browse ? rows : rows.Where(x => x.Id != 179).ToArray();

    /// <summary>При снятии отметки остальные сохраняются. Новая отметка в 2/4 вытесняет родственные.</summary>
    public void Toggle(PersonTheme row, IEnumerable<PersonTheme> rows)
    {
        if (row.Id <= 0 || row.CanReturn != 1 || mode is not (SearchMode.Multiple or SearchMode.Hosted or SearchMode.Independent)) return;
        if (_ids.Remove(row.Id)) return;
        if (mode != SearchMode.Independent)
            foreach (var other in rows)
                if (other.L < row.L && other.R > row.R || other.L > row.L && other.R < row.R)
                    _ids.Remove(other.Id);
        _ids.Add(row.Id);
    }

    /// <summary>Восстанавливает пути только для доступных узлов. Повреждённые ключи игнорируются.</summary>
    public static HashSet<string> Expanded(PersonTheme[] rows, string? value)
    {
        var index = rows.ToDictionary(x => x.Id);
        var open = new HashSet<string>();
        if (index.ContainsKey(0)) open.Add("0");
        foreach (var part in (value ?? "").Split(','))
        {
            if (!int.TryParse(part, out var id) || id <= 0) continue;
            while (index.TryGetValue(id, out var row) && open.Add(id.ToString()) && row.Parent is int parent)
                id = parent;
        }
        return open;
    }
}
