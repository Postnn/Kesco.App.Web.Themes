using System.ServiceModel;
using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.PersonTypes;
using Microsoft.Data.SqlClient;

namespace Kesco.App.Web.Themes.Services;

/// <summary>Строковая подпись темы для клиентов ASMX.</summary>
[ServiceContract(Name = "srv", Namespace = "http://tempuri.org/")]
public interface IThemeSoapService
{
    /// <summary>Возвращает только видимое название по коду темы.</summary>
    [OperationContract(Action = "http://tempuri.org/GetCaption")]
    Task<string> GetCaption(int id);
}

/// <summary>Получает подпись в области текущего Windows-пользователя.</summary>
public sealed class ThemeSoapService(IHttpContextAccessor accessor, [FromKeyedServices("DS_user")] DbManager users,
    PersonTypeLookup lookup) : IThemeSoapService
{
    /// <inheritdoc />
    public async Task<string> GetCaption(int id)
    {
        var http = accessor.HttpContext;
        if (http?.User.Identity is not { IsAuthenticated: true, Name: { Length: > 0 } login })
            throw new FaultException("Не определён пользователь.");
        try
        {
            var current = await Employee.GetCurrentWithRolesAsync(users, login, http.RequestAborted);
            if (current is not { Id: > 0 }) throw new FaultException("Не определён сотрудник.");
            return await lookup.CaptionAsync(new(id), http.RequestAborted);
        }
        catch (SqlException) { throw new FaultException("Ошибка чтения справочника типов лиц."); }
    }
}
