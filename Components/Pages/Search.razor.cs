using Clayzor.Lib.Entities.PersonTypes;
using Clayzor.Lib.Web.Controls.Components.Form;
using Clayzor.Lib.Web.Controls.Components.Tree.Models;
using Clayzor.Lib.Web.Controls.Components.Tree.State;
using Kesco.App.Web.Themes.Services;
using Microsoft.Data.SqlClient;
using Microsoft.JSInterop;
using MudBlazor;

namespace Kesco.App.Web.Themes.Components.Pages;

/// <summary>Состояние отображения и возврат темы в подтверждённое окно.</summary>
public partial class Search
{
    private readonly SemaphoreSlim _writes = new(1,1);
    private readonly ClayToolbarButtonOptions _ok = new() { Text = "ОК", Icon = Icons.Material.Filled.Check };
    private readonly ClayToolbarButtonOptions _cancel = new() { Text = "Отмена", Icon = Icons.Material.Filled.Close };
    private bool _sending, _collapsing;
    private PersonThemeTree? _initializedTree;

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_busy || _view == null || _tree == null || _initializedTree == _tree) return;
        _initializedTree = _tree;
        if (_entry.RequestId != null && !string.IsNullOrWhiteSpace(_entry.Search))
            await _view.QuickSearchAsync(_entry.Search);
    }
    private string? _lastExpansion;

    private async Task CollapsedAsync(ClayTreeNode node)
    {
        if (_collapsing || _view == null) return;
        _collapsing = true;
        try
        {
            var pending = new Stack<ClayTreeNode>(node.Children);
            while (pending.TryPop(out var child))
            {
                foreach (var nested in child.Children) pending.Push(nested);
                if (child.IsExpanded) await _view.CollapseNodeAsync(child.Id);
            }
            if (node.Id == "0") await _view.ExpandNodeAsync(node.Id);
        }
        finally { _collapsing = false; }
        await SaveAsyncCore(_options.TreeId, default);
    }

    private void Toggle(PersonTheme item)
    {
        if (!_sending) _marks.Toggle(item, _rows.Values);
    }

    private async Task CancelAsync()
    {
        if (!_sending) await JS.InvokeVoidAsync("claySelectAdvancedSearch.close");
    }

    private async Task SendAsync(int? id)
    {
        if (_sending || _entry.Mode != (id.HasValue ? SearchMode.Single : SearchMode.Multiple)) return;
        var entry = _entry;
        var token = _pending!.Token;
        _sending = true;
        var sent = false;
        try
        {
            if (entry.RequestId == null) throw new FormatException("Не задано окно для возврата выбора.");
            int[] ids = id.HasValue ? [id.Value] : _marks.Ids;
            var fresh = ThemeSelection.Visible(await PersonTheme.ReadAsync(Persons, entry.CatalogId, token), entry.Mode);
            token.ThrowIfCancellationRequested();
            if (ids.Any(key => key <= 0 || !_rows.TryGetValue(key, out var old) ||
                !fresh.Any(x => x.Id == key && x.Name == old.Name && x.CanReturn == 1)))
                throw new FormatException("Выбранные темы изменились или недоступны. Обновите дерево.");
            object payload = id.HasValue ? id.Value : ids;
            if (!id.HasValue && (entry.ReturnFormat == "items" || entry.ReturnFormat == null && entry.ReturnOrigin != null &&
                Config.GetSection("Themes:LabelReturnOrigins").GetChildren().Any(x => x.Value == entry.ReturnOrigin)))
            {
                var captions = fresh.ToDictionary(row => row.Id, row => row.Name);
                payload = ids.Select(key => new { value = key, label = captions[key] }).ToArray();
            }
            sent = await JS.InvokeAsync<bool>("claySelectAdvancedSearch.returnValue", token, entry.RequestId, payload);
            if (!sent && !token.IsCancellationRequested)
                Snackbar.Add("Окно не подтвердило выбор. Проверьте получателя и повторите отправку.", Severity.Warning);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SqlException) { /* DbManager передаёт ошибку в ClayErrorBar. */ }
        catch (FormatException error) { if (!token.IsCancellationRequested) Snackbar.Add(error.Message, Severity.Warning); }
        catch (JSException) { if (!token.IsCancellationRequested) Snackbar.Add("Нет связи с вызывающим окном.", Severity.Warning); }
        finally { if (!token.IsCancellationRequested) _sending = sent; }
    }

    async Task<ClayTreeState?> IClayTreeStateStore.LoadAsync(string treeId, CancellationToken ct)
    {
        if (treeId != _options.TreeId || _pending == null) return null;
        var entry = _entry;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, _pending.Token);
        var token = lifetime.Token;
        var raw = entry.FixedTree;
        if (raw == null)
        {
            await _writes.WaitAsync(token);
            try { raw = await PersonTheme.ExpansionAsync(Users, entry.ClientId ?? 0, token); }
            catch (SqlException) { /* Отказ настройки не блокирует чтение дерева. */ }
            finally { _writes.Release(); }
        }
        if (token.IsCancellationRequested) return null;
        _lastExpansion = raw ?? entry.FallbackTree ?? "";
        return new ClayTreeState { ExpandedIds = ThemeSelection.Expanded(_rows.Values.ToArray(), raw ?? entry.FallbackTree) };
    }

    Task IClayTreeStateStore.SaveAsync(string treeId, ClayTreeState state, CancellationToken ct) =>
        SaveAsyncCore(treeId, ct);

    private async Task SaveAsyncCore(string treeId, CancellationToken ct)
    {
        if (_collapsing || _pending == null || treeId != _options.TreeId || _entry.FixedTree != null ||
            _view == null || _view.HasActiveFilter || _view.QuickSearchText.Length != 0) return;
        var entry = _entry;
        var ids = _view.ExpandedIds.Select(int.Parse).Where(x => x > 0 && _rows.ContainsKey(x)).Order().ToArray();
        var raw = entry.CatalogId.HasValue && entry.Mode != SearchMode.Catalog && !_view.ExpandedIds.Contains("0")
            ? "" : string.Join(",", ids);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, _pending.Token);
        var token = lifetime.Token;
        try
        {
            await _writes.WaitAsync(token);
            try
            {
                if (raw == _lastExpansion) return;
                await PersonTheme.SaveExpansionAsync(Users, entry.ClientId ?? 0, raw, token);
                if (!token.IsCancellationRequested) _lastExpansion = raw;
            }
            finally { _writes.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SqlException) { /* Диагностика в ClayErrorBar. */ }
        catch (InvalidOperationException error) { Snackbar.Add(error.Message, Severity.Warning); }
    }
}
