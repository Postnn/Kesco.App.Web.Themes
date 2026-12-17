using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.PersonTypes;
using Clayzor.Lib.Web.Controls.Components;
using Clayzor.Lib.Web.Controls.Components.Form;
using Microsoft.Data.SqlClient;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Extensions.Options;

namespace Kesco.App.Web.Themes.Components.Pages;

/// <summary>Управление прямыми правами в текущей области поиска.</summary>
public partial class Filter
{
    private readonly ClayToolbarButtonOptions _add = new() { Text="Добавить", Icon=Icons.Material.Filled.Add };
    private HashSet<GrantScope> _allowed = [];
    private bool _changing, _eligible;
    private string? _warning;
    private Employee? _recipient;
    private string? _catalogName, _themeName;
    private AssignmentFilter Criteria => new(_employee,_catalog,_theme);
    private bool CanEdit(ThemeAssignment row) => row.EmployeeId != CurrentUser?.Id && _allowed.Contains(GrantScope.From(row));
    private bool CanAdd => _eligible && _loaded && !_changing && !_busy && _employee != CurrentUser?.Id &&
        (Criteria.Action switch
        {
            AssignmentAction.Direct => _allowed.Contains(new(_catalog!.Value,_theme!.Value)),
            AssignmentAction.CatalogsByTheme => _allowed.Any(x => x.Theme == _theme),
            AssignmentAction.ThemesByCatalog => _allowed.Any(x => x.Catalog == _catalog),
            _ => false
        });

    private async Task AddAsync()
    {
        if (!CanAdd || CurrentUser == null) return;
        if (Criteria.Action == AssignmentAction.Direct)
        {
            await ChangeRightAsync(null,false);
            return;
        }
        var version = _version;
        _changing = true;
        try
        {
            var byTheme = Criteria.Action == AssignmentAction.CatalogsByTheme;
            var dialog = await Dialogs.ShowExAsync<GrantDialog>(byTheme ? "Каталоги темы" : "Темы каталога",
                new DialogParameters
                {
                    [nameof(GrantDialog.Actor)] = CurrentUser, [nameof(GrantDialog.ByTheme)] = byTheme,
                    [nameof(GrantDialog.FixedId)] = (byTheme ? _theme : _catalog)!.Value,
                    [nameof(GrantDialog.Caption)] = byTheme ? _themeName : _catalogName,
                    [nameof(GrantDialog.Recipient)] = _recipient
                }, new DialogOptionsEx { DragMode=MudDialogDragMode.Simple, FullWidth=true, MaxWidth=MaxWidth.Small, BackdropClick=false });
            if (await dialog.Result is { Canceled:false, Data:int target } && version == _version)
            {
                _employee = target;
                await RefreshAsync();
            }
        }
        finally { _changing = false; }
    }

    private async Task ChangeRightAsync(ThemeAssignment? row, bool? value)
    {
        if (_changing || CurrentUser == null || (row == null ? !CanAdd : !CanEdit(row))) return;
        var version = _version;
        var target = row?.EmployeeId ?? _employee!.Value;
        var scope = row == null ? new GrantScope(_catalog!.Value,_theme!.Value) : GrantScope.From(row);
        var operation = row == null ? "Выдать право" : value == null ? "Удалить право" :
            value.Value ? "Разрешить выдавать права" : "Снять полномочия ответственного";
        var text = $"{operation}? Сотрудник — {row?.EmployeeName ?? _recipient?.Name}. Каталог — {row?.Catalog ?? _catalogName}. Тема — {row?.Theme ?? _themeName}.";
        if (row == null && scope.Theme == 0) text += " Право распространяется и на будущие темы каталога.";
        _changing = true;
        try
        {
            var snapshot = await ThemeGrants.LoadAsync(Persons,CurrentUser,target,_life.Token);
            if (version != _version) return;
            if (row != null) snapshot.Verify(row);
            else if (snapshot.Initial(false,scope.Catalog).Contains(scope.Theme))
                throw new FormatException("Сотруднику уже выдано это право.");
            var dialog = await Dialogs.ShowExAsync<ConfirmDialog>(operation,
                new DialogParameters { [nameof(ConfirmDialog.Message)]=text },
                new DialogOptionsEx { DragMode=MudDialogDragMode.Simple });
            if (await dialog.Result is not { Canceled:false } || version != _version) return;
            await snapshot.SaveAsync(Persons,Users,new Dictionary<GrantScope,bool?> { [scope]=value },_life.Token);
            if (version == _version)
            {
                Snackbar.Add("Права обновлены.",Severity.Success);
                await RefreshAsync();
            }
        }
        catch (FormatException error) { if (version == _version) _error = error.Message; }
        catch (SqlException) { if (version == _version) { _loaded=false; _error="Обновите список перед повторной операцией."; } }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        finally { _changing = false; }
    }
}
