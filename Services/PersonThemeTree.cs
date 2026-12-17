using Clayzor.Lib.Entities.PersonTypes;
using Microsoft.Data.SqlClient;
using Dapper;
using Clayzor.Lib.Web.Controls.Components.Tree.DataSources;
using Clayzor.Lib.Web.Controls.Components.Tree.Models;

namespace Kesco.App.Web.Themes.Services;

/// <summary>Отдаёт ClayTree только видимые узлы в порядке левой границы.</summary>
public sealed class PersonThemeTree : IClayTreeDataSource
{
    private readonly Func<string> _text;
    private readonly Func<CancellationToken, Task<PersonTheme[]>> _reload;
    private PersonTheme[] _rows;
    private Dictionary<int, int?> _parents;
    private ILookup<int?, PersonTheme> _levels;
    private bool _initial = true;

    /// <summary>Поднимает темы с невидимым родителем к доступному корню.</summary>
    public PersonThemeTree(IEnumerable<PersonTheme> source, Func<string> text,
        Func<CancellationToken, Task<PersonTheme[]>> reload)
    {
        _text = text;
        _reload = reload;
        (_rows, _parents, _levels) = Build(source);
    }

    private static (PersonTheme[], Dictionary<int, int?>, ILookup<int?, PersonTheme>) Build(IEnumerable<PersonTheme> source)
    {
        var rows = source.OrderBy(x => x.L).ThenBy(x => x.Id).ToArray();
        var ids = rows.Select(x => x.Id).ToHashSet();
        if (ids.Count != rows.Length) throw new FormatException("Найдены неоднозначные коды тем.");
        int? root = ids.Contains(0) ? 0 : null;
        var parents = rows.ToDictionary(x => x.Id, x => x.Id == 0 ? null :
            x.Parent is int parent && ids.Contains(parent) ? x.Parent : root);
        var visited = new HashSet<int>();
        foreach (var id in ids)
        {
            var path = new HashSet<int>();
            for (int? n = id; n.HasValue && !visited.Contains(n.Value); n = parents[n.Value])
                if (!path.Add(n.Value)) throw new FormatException("В дереве тем обнаружен цикл.");
            visited.UnionWith(path);
        }
        return (rows, parents, rows.ToLookup(x => parents[x.Id]));
    }

    private ClayTreeNode Node(PersonTheme row, ClayTreeNode? parent) => new()
    {
        Id = row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), RawId = row.Id,
        Text = row.Name, Parent = parent, ParentId = _parents[row.Id], Level = (parent?.Level ?? -1) + 1,
        HasChildren = _levels.Contains(row.Id)
    };

    private async Task<string?> RefreshAsync(CancellationToken ct)
    {
        try
        {
            var rows = await _reload(ct);
            ct.ThrowIfCancellationRequested();
            (_rows, _parents, _levels) = Build(rows);
            return null;
        }
        catch (SqlException) { return "Не удалось обновить дерево."; }
        catch (FormatException error) { return error.Message; }
    }

    /// <inheritdoc />
    public async Task<ClayTreeLoadResult> LoadLevelAsync(ClayTreeLoadRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var parent = request.Parent;
        // После поиска ClayTree запрашивает дополнительные корни, в том числе при нуле совпадений.
        // Все разрешённые пути уже переданы в LoadFilteredAsync.
        if (parent == null && !_initial)
        {
            if (!string.IsNullOrWhiteSpace(_text())) return new([]);
            if (await RefreshAsync(ct) is string error) return new([], error);
        }
        _initial = false;
        return new(_levels[(int?)parent?.RawId].Select(x => Node(x, parent)).ToArray());
    }

    /// <summary>Быстрый поиск ClayTree в доступном серверном наборе. Предки не занимают лимит.</summary>
    public async Task<ClayTreeLoadResult> LoadFilteredAsync(string whereClause, DynamicParameters dp, int max,
        CancellationToken ct = default)
    {
        _initial = false;
        var term = _text().Trim();
        if (term.Length == 0) return new([]);
        if (await RefreshAsync(ct) is string error) return new([], error);
        var matches = _rows.Where(x => x.Id > 0 && x.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Take(max).Select(x => x.Id).ToHashSet();
        var ancestors = new HashSet<int>();
        foreach (var id in matches)
            for (var n = _parents[id]; n.HasValue && ancestors.Add(n.Value); n = _parents[n.Value]) { }
        var result = new List<ClayTreeNode>();
        foreach (var row in _rows.Where(x => matches.Contains(x.Id) || ancestors.Contains(x.Id)))
        {
            var node = Node(row, null);
            node.IsMatch = matches.Contains(row.Id);
            node.HasMatchChildren = node.IsExpanded = node.IsLoaded = ancestors.Contains(row.Id);
            result.Add(node);
        }
        return new(result);
    }
}
