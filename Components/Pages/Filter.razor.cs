using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.PersonTypes;
using Clayzor.Lib.Web.Controls.Components;
using Clayzor.Lib.Web.Controls.Components.Form;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Extensions.Options;

namespace Kesco.App.Web.Themes.Components.Pages;

/// <summary>Управление прямыми правами в текущей области поиска.</summary>
public partial class Filter
{
    private readonly ClayToolbarButtonOptions _save = new() { Text="Сохранить", Icon=Icons.Material.Filled.Save };
    private readonly ClayToolbarButtonOptions _cancel = new() { Text="Отмена", Icon=Icons.Material.Filled.Close };
    private bool _saved, _single, _delegate, _finished, _mayDelegate;
    private GrantScope? SelectedScope => _catalog is int c && _theme is int t && (c > 0 || t > 0) ? new(c,t) : null;
    private bool CanIssue => _single && !_finished && !_changing && !_busy && _ready && _loaded && _eligible &&
        _employee > 0 && _employee != CurrentUser?.Id && SelectedScope is GrantScope scope && _allowed.Contains(scope);
    private bool CanDelegate => CanIssue && _mayDelegate;
    private string ScopeDescription => $"Каталог — {_catalogName}. Тема — {_themeName}." +
        (_catalog == 0 ? " Включая будущие каталоги этой темы." : _theme == 0 ? " Включая будущие темы каталога." : "");

    private async Task PrepareIssueAsync(int version, CancellationToken token)
    {
        _mayDelegate = false;
        if (_employee == CurrentUser?.Id && _employee.HasValue)
            throw new FormatException("Собственные права менять нельзя.");
        if (_catalog == 0 && _theme == 0)
            throw new FormatException("Укажите конкретный каталог или тему. Выдать право сразу на все каталоги и темы нельзя.");
        if (SelectedScope is not GrantScope scope) return;
        if (!_allowed.Contains(scope)) throw new FormatException("Нет полномочий для назначения в выбранной области.");
        var allowed = await ThemeGrants.CanDelegateAsync(Persons, CurrentUser!, scope, token);
        if (version == _version) _mayDelegate = allowed;
    }

    private Task HandleKeyAsync(KeyboardEventArgs args) =>
        _single && args.Key == "Escape" ? CancelGrantAsync() : Task.CompletedTask;

    private Task CancelGrantAsync() => !_single || _changing || _finished ? Task.CompletedTask : FinishAsync(false);

    private async Task FinishAsync(bool saved)
    {
        _finished = true;
        _saved = saved;
        _warning = null;
        _error = null;
        try { await JS.InvokeVoidAsync("claySelectAdvancedSearch.finishGrant", saved); }
        catch (JSException) { Snackbar.Add("Не удалось закрыть окно.", Severity.Warning); }
    }

    private Task IssueAsync() => CanIssue && (!_delegate || CanDelegate)
        ? ChangeRightAsync(null, _delegate) : Task.CompletedTask;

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
        long? focus = null;
        _changing = true;
        try
        {
            if (_focus != null) focus = await _focus.CaptureDialogReturnAsync();
            var byTheme = Criteria.Action == AssignmentAction.CatalogsByTheme;
            var dialog = await Dialogs.ShowExAsync<GrantDialog>(byTheme ? "Каталоги темы" : "Темы каталога",
                new DialogParameters
                {
                    [nameof(GrantDialog.Actor)] = CurrentUser, [nameof(GrantDialog.ByTheme)] = byTheme,
                    [nameof(GrantDialog.FixedId)] = (byTheme ? _theme : _catalog)!.Value,
                    [nameof(GrantDialog.Caption)] = byTheme ? _themeName : _catalogName,
                    [nameof(GrantDialog.Recipient)] = _recipient
                }, new DialogOptionsEx { DragMode=MudDialogDragMode.Simple, FullWidth=true, MaxWidth=MaxWidth.Small, BackdropClick=false });
            if (await dialog.Result is { Canceled:false, Data:int } && version == _version)
            {
                await RefreshAsync();
            }
        }
        finally
        {
            _changing = false;
            if (!_finished && focus is long id && _focus != null && !_life.IsCancellationRequested)
                await _focus.RestoreDialogReturnAsync(id);
        }
    }

    private async Task ChangeRightAsync(ThemeAssignment? row, bool? value)
    {
        if (_changing || CurrentUser == null || (row == null ? (_single ? !CanIssue : !CanAdd) : !CanEdit(row))) return;
        var version = _version;
        var target = row?.EmployeeId ?? _employee!.Value;
        var scope = row == null ? new GrantScope(_catalog!.Value,_theme!.Value) : GrantScope.From(row);
        var operation = row == null ? "Выдать право" : value == null ? "Удалить право" :
            value.Value ? "Разрешить выдавать права" : "Снять полномочия ответственного";
        var text = $"{operation}? Сотрудник — {row?.EmployeeName ?? _recipient?.Name}. Каталог — {row?.Catalog ?? _catalogName}. Тема — {row?.Theme ?? _themeName}.";
        if (row == null && scope.Theme == 0) text += " Право распространяется и на будущие темы каталога.";
        if (row == null && scope.Catalog == 0) text += " Право распространяется и на будущие каталоги темы.";
        if (row == null) text += value == true ? " Сотрудник сможет давать права." : " Без права делегирования.";
        long? focus = null;
        _changing = true;
        try
        {
            if (_focus != null) focus = await _focus.CaptureDialogReturnAsync();
            if (value == true && !await ThemeGrants.CanDelegateAsync(Persons, CurrentUser, scope, _life.Token))
                throw new FormatException("Нет полномочий для передачи права делегирования.");
            var snapshot = await ThemeGrants.LoadAsync(Persons,CurrentUser,target,_life.Token);
            if (version != _version) return;
            if (row != null) snapshot.Verify(row);
            else if (snapshot.Initial(false,scope.Catalog).Contains(scope.Theme))
                throw new FormatException("Сотруднику уже выдано это право.");
            var dialog = await Dialogs.ShowExAsync<ConfirmDialog>(operation,
                new DialogParameters { [nameof(ConfirmDialog.Message)]=text },
                new DialogOptionsEx { DragMode=MudDialogDragMode.Simple, CloseOnEscapeKey=true });
            if (await dialog.Result is not { Canceled:false } || version != _version) return;
            await snapshot.SaveAsync(Persons,Users,new Dictionary<GrantScope,bool?> { [scope]=value },_life.Token);
            if (version == _version)
            {
                if (_single)
                {
                    await FinishAsync(true);
                    return;
                }
                Snackbar.Add("Права обновлены.",Severity.Success);
                await RefreshAsync();
            }
        }
        catch (FormatException error) { if (version == _version) _error = error.Message; }
        catch (SqlException) { if (version == _version) { _loaded=false; _error="Обновите список перед повторной операцией."; } }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        finally
        {
            _changing = false;
            if (!_finished && focus is long id && _focus != null && !_life.IsCancellationRequested)
                await _focus.RestoreDialogReturnAsync(id);
        }
    }
}
