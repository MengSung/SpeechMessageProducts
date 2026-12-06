/*
檔案整體說明

目的與定位：提供 G1-6 管理中心的教會識別卡、牧養樹、層名及祝福卡讀寫，並掛接角色清單。由線 B 組合，
重用共用 LIFF filter、Host 的 F8 權限檢查與權威設定交易。

主要功能與流程：限制請求至 1 KiB UTF-8 JSON，拒絕未知、缺少或重複欄位。正式
組織、教會、操作者與事件均由伺服器提供。交易讀回同版本現況後只套用名稱與主題色，
保留 Logo、署名及其他已存值。主題色改變時先提交原換版識別，再交 F4 排程。回應禁止快取。ETag 綁定組織、教會、當次主體及列版本，
寫入前核對 If-Match 可防止其他分頁切換教會後誤用舊表單。
牧養樹回傳整樹及同版編輯標記，新增由伺服器配置節點 ID，搬移只接受同教會正式節點。
祝福卡分別保存三種開關，以及後續排程需要的發送時間、身分門檻與次數上限。

使用邊界與維護：HTTP 主機仍擁有請求串流，本次緩衝於 finally 清除。JSON 暫存
節點及主體只在呼叫期間留存。格式、授權及已知版本衝突回固定狀態，其餘 SDK 故障
交共用診斷，不回顯本文或自動重送。實機另驗證 F8 角色與 D365 資料。
*/
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>線 B 的教會識別卡及牧養樹路由，所有操作須先經官方 LIFF 身分驗證。</summary>
internal static class SettingsEndpoints
{
    private const int MaximumBodyBytes = 1024;
    private const string ChurchIdentityRoute = "/api/gs2/admin/settings/church-identity";
    private const string PastoralTreeRoute = "/api/gs2/admin/settings/pastoral-tree";
    private const string PastoralLayerNamesRoute = "/api/gs2/admin/settings/pastoral-layer-names";
    private const string BlessingRoute = "/api/gs2/admin/settings/blessing";
    private static readonly JsonSerializerOptions RequestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 3
    };

    /// <summary>固定路徑不接受教會、組織或權限參數。</summary>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(ChurchIdentityRoute,
            (Delegate)((HttpContext context) => ReadChurchIdentityAsync(context,
                context.RequestServices.GetService<TenantSettingsHostService>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPut(ChurchIdentityRoute,
            (Delegate)((HttpContext context) => SaveChurchIdentityAsync(context,
                context.RequestServices.GetService<TenantSettingsHostService>(),
                context.RequestServices.GetService<MenuJobChannelAuthority>(),
                context.RequestServices.GetService<IMenuSetService>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapGet(PastoralTreeRoute,
            (Delegate)((HttpContext context) => ReadPastoralTreeAsync(context,
                context.RequestServices.GetService<TenantSettingsHostService>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost(PastoralTreeRoute,
            (Delegate)((HttpContext context) => EditPastoralTreeAsync(context,
                context.RequestServices.GetService<TenantSettingsHostService>(), create: true)))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPut(PastoralTreeRoute,
            (Delegate)((HttpContext context) => EditPastoralTreeAsync(context,
                context.RequestServices.GetService<TenantSettingsHostService>(), create: false)))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapGet(PastoralLayerNamesRoute,
            (Delegate)((HttpContext context) => ReadPastoralLayerNamesAsync(context,
                context.RequestServices.GetService<TenantSettingsHostService>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPut(PastoralLayerNamesRoute,
            (Delegate)((HttpContext context) => SavePastoralLayerNamesAsync(context,
                context.RequestServices.GetService<TenantSettingsHostService>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapGet(BlessingRoute,
            (Delegate)((HttpContext context) => ReadBlessingAsync(context,
                context.RequestServices.GetService<TenantSettingsHostService>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPut(BlessingRoute,
            (Delegate)((HttpContext context) => SaveBlessingAsync(context,
                context.RequestServices.GetService<TenantSettingsHostService>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        RoleEndpoints.MapEndpoints(endpoints);
    }

    /// <summary>經 F8 檢查後回傳同教會四個固定位置的層名及編輯標記，禁止回應快取。</summary>
    internal static async Task<IResult> ReadPastoralLayerNamesAsync(HttpContext context, TenantSettingsHostService? service)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        try
        {
            var value = await service.ReadPastoralLayerNamesAsync(actor, context.RequestAborted).ConfigureAwait(false);
            context.Response.Headers.ETag = service.CreatePastoralLayerNamesEditTag(actor, value.Version);
            return Results.Ok(value);
        }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    }

    /// <summary>驗證層名與專用編輯標記後，以牧養設定版本條件保存，只有明確衝突才回 409。</summary>
    internal static async Task<IResult> SavePastoralLayerNamesAsync(HttpContext context, TenantSettingsHostService? service)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var (edit, rejection) = await ReadEditAsync<PastoralLayerNamesEdit>(context).ConfigureAwait(false);
        if (rejection is not null)
            return rejection;
        if (edit is null || !edit.IsValid())
            return Results.BadRequest();

        var tag = context.Request.Headers.IfMatch;
        if (tag.Count != 1 || !string.Equals(tag[0], service.CreatePastoralLayerNamesEditTag(actor, edit.ExpectedVersion), StringComparison.Ordinal))
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        try
        {
            var value = await service.SavePastoralLayerNamesAsync(actor, edit, context.RequestAborted).ConfigureAwait(false);
            context.Response.Headers.ETag = service.CreatePastoralLayerNamesEditTag(actor, value.Version);
            return Results.Ok(new { version = value.Version });
        }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
        catch (TenantSettingVersionConflictException) { return Results.Conflict(); }
        catch (FaultException<OrganizationServiceFault> ex) when (IsSettingsWriteConflict(ex.Detail)) { return Results.Conflict(); }
    }

    /// <summary>經 F8 檢查後回傳同教會的設定純值與編輯標記，禁止回應快取。</summary>
    internal static async Task<IResult> ReadBlessingAsync(HttpContext context, TenantSettingsHostService? service)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        try
        {
            var value = await service.ReadBlessingAsync(actor, context.RequestAborted).ConfigureAwait(false);
            context.Response.Headers.ETag = service.CreateBlessingEditTag(actor, value.Version);
            return Results.Ok(value);
        }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    }

    /// <summary>驗證同次表單及資料界限後，交由 F8 和權威設定交易儲存，未知結果保留原始故障。</summary>
    internal static async Task<IResult> SaveBlessingAsync(HttpContext context, TenantSettingsHostService? service)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var (edit, rejection) = await ReadEditAsync<BlessingSettingsEdit>(context).ConfigureAwait(false);
        if (rejection is not null)
            return rejection;
        if (edit is null || !edit.IsValid())
            return Results.BadRequest();

        var editTag = context.Request.Headers.IfMatch;
        if (editTag.Count != 1 || !string.Equals(editTag[0], service.CreateBlessingEditTag(actor, edit.ExpectedVersion), StringComparison.Ordinal))
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        try
        {
            var value = await service.SaveBlessingAsync(actor, edit, context.RequestAborted).ConfigureAwait(false);
            context.Response.Headers.ETag = service.CreateBlessingEditTag(actor, value.Version);
            return Results.Ok(new { version = value.Version });
        }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
        catch (TenantSettingVersionConflictException) { return Results.Conflict(); }
        catch (FaultException<OrganizationServiceFault> ex) when (IsSettingsWriteConflict(ex.Detail)) { return Results.Conflict(); }
    }

    /// <summary>返回當次 LIFF 主體可讀取的完整牧養樹節點，回應不能被瀏覽器或代理快取。</summary>
    /// <param name="context">目前 HTTP 請求及經 filter 驗證的 LIFF 主體。</param>
    /// <param name="service">當次解析的設定服務，未配置時停止讀取。</param>
    /// <returns>已驗證的唯讀節點清單或固定拒絕狀態。</returns>
    internal static async Task<IResult> ReadPastoralTreeAsync(HttpContext context, TenantSettingsHostService? service)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        try
        {
            var value = await service.ReadPastoralTreeAsync(actor, context.RequestAborted).ConfigureAwait(false);
            context.Response.Headers.ETag = service.CreatePastoralEditTag(actor, value.Version);
            return Results.Ok(value);
        }
        catch (TenantSettingVersionConflictException) { return Results.Conflict(); }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    }

    /// <summary>在已驗 LIFF 主體與匹配表單標記下新增或搬移牧養節點。只有明確拒絕才回固定業務狀態。</summary>
    /// <param name="context">目前 HTTP 請求及經 filter 驗證的主體。</param>
    /// <param name="service">當次設定服務，未配置時停止。</param>
    /// <param name="create">由固定 HTTP 路由決定是否為新增。</param>
    /// <returns>已確認的版本及節點身分，或可辨識的拒絕狀態。</returns>
    internal static async Task<IResult> EditPastoralTreeAsync(HttpContext context, TenantSettingsHostService? service, bool create)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var (edit, rejection) = await ReadEditAsync<PastoralTreeEdit>(context).ConfigureAwait(false);
        if (rejection is not null)
            return rejection;
        if (edit is null || edit.ExpectedVersion < 0 || edit.ParentId == Guid.Empty ||
            (create
                ? edit.NodeId is not null || string.IsNullOrWhiteSpace(edit.Name) || edit.Name.Length > 100
                : edit.NodeId is null || edit.NodeId == Guid.Empty || edit.Name is not null))
            return Results.BadRequest();

        var editTag = context.Request.Headers.IfMatch;
        if (editTag.Count != 1 || !string.Equals(editTag[0], service.CreatePastoralEditTag(actor, edit.ExpectedVersion), StringComparison.Ordinal))
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        try
        {
            var result = await service.EditPastoralTreeAsync(actor, edit, context.RequestAborted).ConfigureAwait(false);
            context.Response.Headers.ETag = service.CreatePastoralEditTag(actor, result.Version);
            return Results.Ok(result);
        }
        catch (PastoralTreeInputException) { return Results.BadRequest(); }
        catch (TenantSettingVersionConflictException) { return Results.Conflict(); }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
        catch (FaultException<OrganizationServiceFault> ex) when (IsSettingsWriteConflict(ex.Detail))
        {
            return Results.Conflict();
        }
    }

    /// <summary>只攔截 SDK 明確表示未提交的版本衝突，或首次設定列鍵的競爭。其他故障保留原始結果。</summary>
    internal static bool IsSettingsWriteConflict(OrganizationServiceFault? fault) =>
        fault?.ErrorCode == unchecked((int)0x80060882) ||
        fault is ExecuteTransactionFault
        {
            FaultedRequestIndex: 0,
            ErrorCode: unchecked((int)0x80060892) or unchecked((int)0x80040237)
        };

    /// <summary>只讀取當次 LIFF 主體獲准檢視的教會識別卡，禁止回應快取。</summary>
    /// <param name="context">目前 HTTP 請求及經 filter 驗證的 LIFF 主體。</param>
    /// <param name="service">當次解析的教會設定服務，未配置時為空值。</param>
    /// <returns>可編輯的教會名稱、主題色及列版本，或固定的拒絕狀態。</returns>
    internal static async Task<IResult> ReadChurchIdentityAsync(HttpContext context, TenantSettingsHostService? service)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        try
        {
            var value = await service.ReadChurchIdentityAsync(actor, context.RequestAborted).ConfigureAwait(false);
            context.Response.Headers.ETag = service.CreateEditTag(actor, value.Version);
            return Results.Ok(value);
        }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    }

    /// <summary>驗證輸入後交當次 LIFF 主體操作自己的教會，回傳已確認的版本或固定失敗狀態。</summary>
    internal static async Task<IResult> SaveChurchIdentityAsync(HttpContext context, TenantSettingsHostService? service,
        MenuJobChannelAuthority? channels = null, IMenuSetService? menus = null)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var (edit, rejection) = await ReadEditAsync<ChurchIdentityEdit>(context).ConfigureAwait(false);
        if (rejection is not null)
            return rejection;
        if (edit is null || edit.ExpectedVersion < 0 || string.IsNullOrWhiteSpace(edit.ChurchName)
            || string.IsNullOrWhiteSpace(edit.ThemeColor))
            return Results.BadRequest();

        var editTag = context.Request.Headers.IfMatch;
        if (editTag.Count != 1 || !string.Equals(editTag[0], service.CreateEditTag(actor, edit.ExpectedVersion), StringComparison.Ordinal))
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);

        try
        {
            var result = await service.SaveChurchIdentityAsync(actor, edit, context.RequestAborted).ConfigureAwait(false);
            if (channels is not null && menus is not null and not UnconfiguredMenuSetService)
                await service.QueueChurchThemeSwapAsync(actor, edit, result, channels, menus, context.RequestAborted)
                    .ConfigureAwait(false);
            context.Response.Headers.ETag = service.CreateEditTag(actor, result.Version);
            return Results.Ok(new { version = result.Version });
        }
        catch (ChurchIdentityInputException) { return Results.BadRequest(); }
        catch (TenantSettingVersionConflictException) { return Results.Conflict(); }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    }

    /// <summary>借用由 Host 擁有的請求串流，只解析該端點指定上限內的嚴格 JSON，確定清除緩衝再返回。</summary>
    internal static async Task<(T? Edit, IResult? Rejection)> ReadEditAsync<T>(HttpContext context, int maximumBodyBytes = MaximumBodyBytes) where T : class
    {
        if (!context.Request.HasJsonContentType())
            return (null, Results.StatusCode(StatusCodes.Status415UnsupportedMediaType));
        if (context.Request.ContentLength > maximumBodyBytes)
            return (null, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));

        var buffer = new byte[maximumBodyBytes + 1];
        try
        {
            var count = await context.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false,
                context.RequestAborted).ConfigureAwait(false);
            if (count > maximumBodyBytes)
                return (null, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));
            return (JsonSerializer.Deserialize<T>(buffer.AsSpan(0, count), RequestOptions), null);
        }
        catch (JsonException) { return (null, Results.BadRequest()); }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }
}

/// <summary>同次驗證的完整牧養節點與表單版本，離開租約後可安全序列化。</summary>
/// <param name="Version">已核對的牧養設定版本。缺少設定列時為零。</param>
/// <param name="Nodes">已驗證的不可變節點清單。</param>
internal sealed record PastoralTreeView(int Version, IReadOnlyList<PastoralNode> Nodes);

/// <summary>單次牧養異動的請求純值。教會及新增識別由伺服器提供。</summary>
/// <param name="ExpectedVersion">讀取當下的牧養設定版本。</param>
/// <param name="ParentId">目的父節點，空值表示建立或移至樹根。</param>
/// <param name="NodeId">只在搬移時提供的正式節點識別。</param>
/// <param name="Name">只在新增時提供的新節點名稱。</param>
internal sealed record PastoralTreeEdit(
    [property: JsonRequired] int ExpectedVersion,
    [property: JsonRequired] Guid? ParentId,
    Guid? NodeId,
    string? Name);

/// <summary>已確認操作的版本及伺服器採用的節點正式識別，不持有請求或資料庫資源。</summary>
/// <param name="Version">交易後的版本，無異動時為原版本。</param>
/// <param name="NodeId">新增或搬移的正式識別。</param>
internal sealed record PastoralEditResult(int Version, Guid NodeId);

/// <summary>新增或搬移企圖形成循環、跨教會路徑或超過層級，訊息不回顯來源資料。</summary>
internal sealed class PastoralTreeInputException() : ArgumentException("牧養節點異動無效。");

/// <summary>教會識別卡可編輯值的不可變投影，完成讀取後不持有請求或資料庫資源。</summary>
/// <param name="Version">來源列的編輯版號，確認缺少資料列時為零。</param>
/// <param name="ChurchName">權威設定的教會顯示名稱，缺少資料列時為空值。</param>
/// <param name="ThemeColor">服務已驗證的主題色，未設定時為空值。</param>
internal sealed record ChurchIdentityView(int Version, string? ChurchName, string? ThemeColor);

/// <summary>只承載本次可修改的兩個公開品牌欄位與編輯版本，沒有可信身分或持久化資源。</summary>
/// <param name="ExpectedVersion">編輯起點的設定版本。</param>
/// <param name="ChurchName">待驗證的教會顯示名稱。</param>
/// <param name="ThemeColor">待驗證的主題色。</param>
internal sealed record ChurchIdentityEdit(
    [property: JsonRequired] int ExpectedVersion,
    [property: JsonRequired] string ChurchName,
    [property: JsonRequired] string ThemeColor)
{
    /// <summary>使用本次已綁定版本的現況保留未涵蓋欄位。只修改公開名稱與主題色。</summary>
    /// <param name="current">同租約讀回的舊值，初次建立時為空值。</param>
    /// <param name="themeOperation">伺服器核定的原主題色作業。色值相同即沿用現有意圖。</param>
    /// <returns>供 Core 檢查的完整候選。</returns>
    internal string Merge(TenantSettingValue? current, Guid? themeOperation = null)
    {
        var payload = current is null ? new JsonObject()
            : JsonNode.Parse(current.Json, documentOptions: new JsonDocumentOptions
            { AllowDuplicateProperties = false, MaxDepth = 16 })?["value"] as JsonObject
                ?? throw new InvalidOperationException("缺少已存教會識別設定。");
        if (themeOperation is { } operation && (payload["themeColor"] is not JsonValue previous ||
            !previous.TryGetValue<string>(out var color) || !string.Equals(color, ThemeColor, StringComparison.OrdinalIgnoreCase)))
            payload[ChurchLogoRevision.ThemeOperationField] = operation.ToString("N");
        payload["churchName"] = ChurchName;
        payload["themeColor"] = ThemeColor;
        return payload.ToJsonString();
    }
}

/// <summary>只表示本次提交的教會識別欄位不合規，訊息不回顯輸入。</summary>
internal sealed class ChurchIdentityInputException() : ArgumentException("教會識別欄位無效。");

/// <summary>讀回的版本已不同，或版本已耗盡，尚未送出設定交易。</summary>
internal sealed class TenantSettingVersionConflictException() : InvalidOperationException("教會設定版本衝突。");

/// <summary>表示設定服務明確判定無管理權限，不用於 SDK 或其他基礎設施錯誤。</summary>
internal sealed class TenantSettingsPermissionDeniedException() : UnauthorizedAccessException("缺少當前教會設定權限。");
