using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities;
using Clayzor.Lib.Entities.Tree;
using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.PersonTypes;
using Clayzor.Lib.Web.Controls.Components;
using Clayzor.Lib.Web.Controls.Components.Form;
using Clayzor.Lib.Web.Controls.Components.Grid;
using Clayzor.Lib.Web.Controls.Components.Select;
using Clayzor.Lib.Web.Controls.Components.Tree;
using Clayzor.Lib.Web.Controls.Components.Tree.Models;
using Clayzor.Lib.Web.Controls.Services;
using Clayzor.Lib.Web.DBSelect.PersonTypes;
using Kesco.App.Web.Themes.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Data.SqlClient;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Extensions.Options;

namespace Kesco.App.Web.Themes.Components.Pages;

/// <summary>Редактор состава каталога с выбором фиксированной оси по маршруту.</summary>
public partial class Membership
{
    /// <summary>Зафиксированный каталог из search.aspx в режиме editCat.</summary>
    [Parameter] public int? InitialCatalog { get; set; }
    [Inject(Key="DS_user")] private DbManager Users { get; set; } = null!;
    private readonly CancellationTokenSource _life = new();
    private readonly ClayToolbarButtonOptions _close = new() { Text="Закрыть", Icon=Icons.Material.Filled.Close };
    private readonly ClayGridOptions _grid = new()
    {
        Id="theme-catalogs", ShowToolbar=false, ShowAddButton=false, AllowColumnReorder=false,
        ShowPagination=false, AutoHeight=true, EmptyText="Нет доступных каталогов"
    };
    private readonly ClayTreeOptions _options = new()
    {
        TreeId="catalog-themes", PanelTitle="Темы", AccessibleLabel="Темы",
        SelectSql=SQLQueries.SELECT_PersonThemeTree,
        Schema=new() { IdColumn="Id", TextColumn="Name", ParentColumn="Parent" },
        HierarchyMode=ClayTreeHierarchyMode.ParentKey, ShowLines=true, PersistExpandedState=true,
        ShowFilterToolbar=false, EmptyText="Нет доступных тем"
    };
    private ClaySelectOptions _selector = null!;
    private PersonTypeSelectDataSource? _source;
    private Employee? CurrentUser;
    private int? _id;
    private int _version, _readRevision;
    private string? _warning, _caption;
    private bool _needsRefresh;
    private bool _byTheme, _loading, _loaded, _changing, _descending, _byMark;
    private ClayTreeView? _view;
    private PersonThemeTree? _tree;
    private Dictionary<int, ThemeMembership> _pairs = [];

    private IEnumerable<ThemeMembership> SortedRows
    {
        get
        {
            var rows = _pairs.Values;
            if (_byMark)
                return rows.OrderBy(x => x.TypeId.HasValue != _descending).ThenBy(x => x.Catalog).ThenBy(x => x.CatalogId);
            return (_descending ? rows.OrderByDescending(x => x.Catalog) : rows.OrderBy(x => x.Catalog)).ThenBy(x => x.CatalogId);
        }
    }

    private void Sort(ClayDataQuery query)
    {
        var sort = query.SortColumns.FirstOrDefault();
        _descending = sort?.Desc == true;
        _byMark = sort?.Column == "TypeId";
    }

    /// <inheritdoc />
    protected override async Task OnParametersSetAsync()
    {
        if (!RendererInfo.IsInteractive) return;
        var address = new Uri(Navigation.Uri);
        _byTheme = InitialCatalog == null && Path.GetFileNameWithoutExtension(address.AbsolutePath).Equals("theme", StringComparison.OrdinalIgnoreCase);
        var version = ++_version;
        _loaded = false;
        _loading = true;
        _changing = false;
        _warning = null;
        _source = null;
        try
        {
            var login = (await Auth.GetAuthenticationStateAsync()).User.Identity?.Name;
            if (string.IsNullOrWhiteSpace(login)) throw new FormatException("Не определён пользователь.");
            CurrentUser ??= await Employee.GetCurrentWithRolesAsync(Users, login, _life.Token);
            if (version != _version) return;
            if (CurrentUser is not { Id: > 0 }) throw new FormatException("Не определён сотрудник.");
            _selector = new() { Label=_byTheme ? "Тема" : "Каталог", LabelPlacement=ClayLabelPlacement.Left, AutoSelectSingle=true };
            _source = new(Lookup, _byTheme ? PersonLookupKind.Theme : PersonLookupKind.Catalog);
            _id = InitialCatalog;
            if (InitialCatalog == null)
            {
                var query = ClayPageQuery.Parse(address, "id");
                if (query.TryGetValue("id", out var value) && value.ToString().Length > 0)
                    _id = int.TryParse(value, out var key) && key > 0 ? key : throw new FormatException("Неверный код.");
            }
            await RefreshAsync();
        }
        catch (FormatException error) { if (version == _version) _warning = error.Message; }
        catch (SqlException) { /* Диагностика зарегистрирована в ClayErrorBar. */ }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        finally { if (version == _version) _loading = false; }
    }

    private Task ChooseAsync(int? id)
    {
        if (_changing || id == _id) return Task.CompletedTask;
        _id = id;
        return RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_changing || _source == null || CurrentUser == null) return;
        var version = ++_version;
        _loaded = false;
        _loading = true;
        _warning = null;
        _needsRefresh = false;
        _pairs = [];
        _tree = null;
        var token = _life.Token;
        try
        {
            if (_id is not int id) return;
            var option = await _source.GetByIdAsync(id, token);
            if (version != _version) return;
            if (option == null)
            {
                if (InitialCatalog == null) _id = null;
                throw new FormatException(_byTheme ? "Тема не найдена или недоступна." : "Каталог не найден или недоступен.");
            }
            _caption = option.Name;
            if (_byTheme)
            {
                var pairs = await LoadPairsAsync(version, token);
                if (version != _version) return;
                _pairs = pairs;
            }
            else
            {
                async Task<PersonTheme[]> ReadTree(CancellationToken ct)
                {
                    var revision = ++_readRevision;
                    var themes = ThemeSelection.Visible(await PersonTheme.ReadAsync(Persons, null, ct), SearchMode.Catalog);
                    var pairs = await LoadPairsAsync(version, ct);
                    if (version == _version && revision == _readRevision && !ct.IsCancellationRequested)
                    {
                        _pairs = pairs;
                        _needsRefresh = false;
                    }
                    return themes;
                }
                var rows = await ReadTree(token);
                if (version != _version) return;
                _options.TreeId = $"catalog-themes-{CurrentUser.Id}-{id}";
                _tree = new(rows, () => _view?.QuickSearchText ?? "", ReadTree);
            }
            if (version == _version) _loaded = true;
        }
        catch (FormatException error) { if (version == _version) _warning = error.Message; }
        catch (SqlException) { /* ClayErrorBar */ }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        finally { if (version == _version) _loading = false; }
    }

    private async Task<Dictionary<int, ThemeMembership>> LoadPairsAsync(int version, CancellationToken token)
    {
        if (version != _version) return [];
        var byTheme = _byTheme;
        var rows = await ThemeMembership.ReadAsync(Persons, CurrentUser!, byTheme ? null : _id, byTheme ? _id : null, token);
        return rows.ToDictionary(x => byTheme ? x.CatalogId : x.ThemeId);
    }

    private bool CanEdit(ThemeMembership pair) => _loaded && !_needsRefresh && pair.Administered &&
        _pairs.GetValueOrDefault(_byTheme ? pair.CatalogId : pair.ThemeId) == pair;

    private async Task ChangeAsync(ThemeMembership pair, bool include)
    {
        if (_changing || !CanEdit(pair) || pair.TypeId.HasValue == include || CurrentUser == null) return;
        var version = _version;
        var token = _life.Token;
        _changing = true;
        _selector.Disabled = true;
        _warning = null;
        var saved = false;
        try
        {
            await pair.ValidateAsync(Persons, CurrentUser, token);
            if (version != _version) return;
            var text = include ? $"Включить тему «{pair.Theme}» в каталог «{pair.Catalog}»?"
                               : $"Исключить тему «{pair.Theme}» из каталога «{pair.Catalog}»?";
            var dialog = await Dialogs.ShowExAsync<ConfirmDialog>("Изменение состава каталога",
                new DialogParameters { [nameof(ConfirmDialog.Message)] = text },
                new DialogOptionsEx { DragMode=MudDialogDragMode.Simple, CloseOnEscapeKey=true });
            if (await dialog.Result is not { Canceled:false } || version != _version || !CanEdit(pair)) return;
            await pair.SaveAsync(Persons, CurrentUser, include, token);
            saved = true;
            _readRevision++;
            var rows = await LoadPairsAsync(version, token);
            if (version == _version) _pairs = rows;
        }
        catch (FormatException error)
        {
            if (version != _version) return;
            _warning = saved ? "Изменение сохранено. Обновите список. " + error.Message : error.Message;
            _needsRefresh = saved;
        }
        catch (SqlException)
        {
            if (version != _version) return;
            _needsRefresh = true;
            _warning = saved ? "Изменение сохранено. Обновите список." : "Обновите список перед повторной операцией.";
        }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        finally
        {
            if (version == _version)
            {
                _changing = false;
                _selector.Disabled = false;
            }
        }
    }

    private bool _dialogOpen;

    private async Task RightsAsync(ClayTreeNode node)
    {
        if (_dialogOpen || _changing || node.RawId is not int id || !_pairs.ContainsKey(id)) return;
        _dialogOpen = true;
        try
        {
            var dialog = await Dialogs.ShowExAsync<AssignmentDialog>("Назначения", new DialogParameters
            {
                [nameof(AssignmentDialog.Actor)] = CurrentUser,
                [nameof(AssignmentDialog.Catalog)] = _id,
                [nameof(AssignmentDialog.Theme)] = id
            }, new DialogOptionsEx { DragMode=MudDialogDragMode.Simple, CloseButton=true, CloseOnEscapeKey=true,
                FullWidth=true, MaxWidth=MaxWidth.Large });
            await dialog.Result;
        }
        finally { _dialogOpen = false; }
    }

    private Task CloseAsync() => JS.InvokeVoidAsync("claySelectAdvancedSearch.close").AsTask();

    /// <inheritdoc />
    public void Dispose()
    {
        _version++;
        _life.Cancel();
        _life.Dispose();
    }
}
