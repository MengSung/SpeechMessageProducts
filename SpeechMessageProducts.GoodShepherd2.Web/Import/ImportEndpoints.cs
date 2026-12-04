/*
檔案整體說明
目的與定位：好牧人 2.0 G1-8 的固定 API 入口，提供會友 CSV 範本、預覽及確認。
主要流程：先用共用 LIFF filter 取得當次 actor，再以 F8 核對租戶範圍的讀寫權。只有已授權才讀取 2 MiB
以內的 CSV，並借用固定 GoodShepherd2 的 SDK 執行核心。彩排 CLI 另經 F12 教會旗標及代碼讀回核對。確認要求使用以租戶、操作者與 SHA-256 簽封的短效預覽憑證。
使用邊界與維護：租戶、操作者與組織均由伺服器推導，不用瀏覽器提供的身分決定 SDK。回應禁止快取，
原檔只活於當次 HTTP 並在 finally 清除；租用緩衝歸還前全數清除。同步 SDK 完成後才歸還連線，
真正故障先淘汰租約並向主機傳遞原始例外。沒有表單上傳暫存、共享會友資料或背景工作。預覽憑證有效十分鐘，金鑰由 ASP.NET 主機的資料保護服務管理。原檔清除後才呼叫 F5，完成批次與通知結果各自回應。
*/
using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Net.Http.Headers;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Import;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Import;

/// <summary>固定 LIFF 匯入路由、授權與請求資源的唯一組合入口。</summary>
internal sealed class ImportEndpoints(IImportEngine engine, IDataverseConnectionManager manager,
    IConfiguration configuration, ExceptionDiagnostics diagnostics, IDataProtectionProvider protection, ImportNotifier? notifier = null)
{
    /// <summary>F8 權限清單使用的固定功能代碼，環境維護者以該代碼核對教會角色授權。</summary>
    internal const string Feature = MemberImportTemplate.AccessFeature;
    private const string PreviewHeader = "X-Import-Preview";
    private const string RehearsalHeader = "X-Import-Rehearsal-Church";
    private readonly ITimeLimitedDataProtector previewProtector = protection
        .CreateProtector("GoodShepherd2.G1-8.MemberImportPreview.v1").ToTimeLimitedDataProtector();

    /// <summary>從主機組態讀取正整數上限。引擎與 API 無使用者資料，資料生命週期由每個呼叫管理。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        var rowLimit = builder.Configuration.GetValue("Import:MemberRowLimit", MemberImportTemplate.DefaultRowLimit);
        var engine = new TransactionalImportWriter(rowLimit);
        builder.Services.AddDataProtection();
        builder.Services.TryAddSingleton<IImportEngine>(engine);
        if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(ILinePushGateway)))
            builder.Services.TryAddSingleton<ImportNotifier>();
        builder.Services.TryAddSingleton<ImportEndpoints>();
    }

    /// <summary>使用 lane 固定 API 前綴，避免經由共用 LIFF API 分支重新導向。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/gs2/import").AddEndpointFilter<LiffAuthenticationFilter>();
        group.MapGet("/template", (Delegate)Template);
        group.MapPost("/preview", (HttpContext http, ImportEndpoints api) => api.Upload(http, confirm: false));
        group.MapPost("/confirm", (HttpContext http, ImportEndpoints api) => api.Upload(http, confirm: true));
    }

    /// <summary>在下載範本前檢查完全租戶讀取權，固定檔名與內容排除回顯任意參數。</summary>
    private static async Task<IResult> Template(HttpContext http)
    {
        ProtectResponse(http);
        return await Authorize(http, confirm: false).ConfigureAwait(false) is null
            ? Results.StatusCode(StatusCodes.Status403Forbidden)
            : Results.File(Encoding.UTF8.GetBytes("\uFEFF" + MemberImportTemplate.Header + "\r\n"),
                "text/csv; charset=utf-8", "members-template.csv");
    }

    /// <summary>授權後才讀 CSV。用裸請求本文避免 ASP.NET 表單管線把上傳緩衝到磁碟。</summary>
    private async Task<IResult> Upload(HttpContext http, bool confirm)
    {
        ProtectResponse(http);
        var actor = await Authorize(http, confirm).ConfigureAwait(false);
        if (actor is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var type) ||
            !type.MediaType.Equals("text/csv", StringComparison.OrdinalIgnoreCase))
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        var rehearsal = http.Request.Headers[RehearsalHeader];
        if (rehearsal.Count != 0 && (rehearsal.Count != 1 || !MemberImportTemplate.IsRehearsalChurchCode(rehearsal[0])))
            return Results.BadRequest(new { code = "invalid-rehearsal-church" });
        var churchCode = rehearsal.Count == 0 ? null : rehearsal[0];
        var expectedHash = confirm ? ReadPreviewReceipt(http, actor, churchCode) : null;
        if (confirm && expectedHash is null)
            return Results.BadRequest(new { code = "preview-required" });

        var file = await ReadBody(http.Request, http.RequestAborted).ConfigureAwait(false);
        if (file is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var ct = http.RequestAborted;
        ImportSummary? outcome;
        try
        {
            if (!confirm)
            {
                var preview = Execute(service => ValidRehearsalScope(service, actor.TenantId, churchCode, ct)
                    ? engine.Preview(service, actor.TenantId, actor.ContactId, file, ct)
                    : null, ct);
                if (preview is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!preview.IsValid) return Results.UnprocessableEntity(preview);
                var receipt = previewProtector.Protect(PreviewScope(actor, churchCode) + preview.FileSha256, TimeSpan.FromMinutes(10));
                return Results.Ok(new { preview.FileSha256, preview.AcceptedCount, preview.Issues, previewReceipt = receipt });
            }

            outcome = Execute(service => ValidRehearsalScope(service, actor.TenantId, churchCode, ct)
                ? engine.Confirm(service, actor.TenantId, actor.ContactId, file, expectedHash!, ct)
                : null, ct);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(file);
        }

        if (outcome is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (outcome.Issues.Count > 0) return Results.UnprocessableEntity(outcome);
        var notification = await NotifyAsync(actor.TenantId, outcome, ct).ConfigureAwait(false);
        return Results.Ok(new
        {
            outcome.JobId, outcome.FileSha256, outcome.CreatedCount, outcome.UpdatedCount, outcome.SkippedCount,
            outcome.IsReplay, outcome.Issues, notification
        });
    }

    /// <summary>完整等待角色查詢及 F5。真正通知故障交共用入口，既有已提交結果仍可回傳。</summary>
    private async Task<string> NotifyAsync(Guid tenant, ImportSummary outcome, CancellationToken ct)
    {
        if (notifier is null || ct.IsCancellationRequested) return "unavailable";
        try
        {
            var recipients = Execute(service => ImportNotifier.ReadRecipients(service, tenant, ct), ct);
            return await notifier.SendAsync(tenant, outcome, recipients, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return "unavailable"; }
        catch (Exception failure)
        {
            diagnostics.Report(failure, "GoodShepherd2.Import.SendNotification", ct);
            return "unavailable";
        }
    }

    /// <summary>以 Host 短效簽封核對預覽的操作者、教會與檔案，切換帳號或教會後須重新預覽。</summary>
    private string? ReadPreviewReceipt(HttpContext http, LiffActor actor, string? churchCode)
    {
        var headers = http.Request.Headers[PreviewHeader];
        if (headers.Count != 1 || headers[0] is not { Length: > 0 and <= 1024 } receipt)
            return null;
        try
        {
            var opened = previewProtector.Unprotect(receipt);
            var scope = PreviewScope(actor, churchCode);
            if (opened.Length != scope.Length + 64 || !opened.StartsWith(scope, StringComparison.Ordinal))
                return null;
            var hash = opened[scope.Length..];
            return hash.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F') ? hash : null;
        }
        catch (CryptographicException) { return null; }
    }

    /// <summary>建立無狀態的本次簽封範圍。票據以加密驗證格式交付，識別值不直接傳送。</summary>
    private static string PreviewScope(LiffActor actor, string? churchCode) => $"{actor.TenantId:N}:{actor.ContactId:N}:{churchCode}:";

    /// <summary>在同一筆業務租約讀回目前選定教會的正式 ID、代碼及 F12 旗標。</summary>
    private static bool ValidRehearsalScope(IOrganizationService service, Guid tenant, string? churchCode, CancellationToken ct)
    {
        if (churchCode is null) return true;
        ct.ThrowIfCancellationRequested();
        var account = service.Retrieve("account", tenant, new ColumnSet("new_tenantcode", "new_istesttenant"));
        ct.ThrowIfCancellationRequested();
        return account is { LogicalName: "account" } && account.Id == tenant &&
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
            string.Equals(account.GetAttributeValue<string>("new_tenantcode"), churchCode, StringComparison.Ordinal);
    }

    /// <summary>只從已驗 LIFF actor 建立 F8 主體。整批可能碰不同成員，須檢查全租戶權限。</summary>
    private static async Task<LiffActor?> Authorize(HttpContext http, bool confirm)
    {
        if (http.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor ||
            http.RequestServices.GetService<IAccessPolicy>() is not { } policy) return null;

        var subject = new Actor(actor.ContactId, actor.TenantId, GoodShepherd2Product.Name);
        var target = new DataScope(actor.TenantId, null, null);
        var ct = http.RequestAborted;
        if (!await HasTenantPermission(policy, subject, target, AccessOperation.Read, ct).ConfigureAwait(false)) return null;
        if (confirm && (!await HasTenantPermission(policy, subject, target, AccessOperation.Create, ct).ConfigureAwait(false) ||
            !await HasTenantPermission(policy, subject, target, AccessOperation.Update, ct).ConfigureAwait(false))) return null;
        return actor;
    }

    /// <summary>即使政策允許，僅本人／小組範圍仍不足以執行整教會匯入。</summary>
    private static async Task<bool> HasTenantPermission(IAccessPolicy policy, Actor subject, DataScope target,
        AccessOperation operation, CancellationToken ct)
    {
        var decision = await policy.AuthorizeAsync(subject, Feature, operation, target, ct).ConfigureAwait(false);
        return decision is { Allowed: true, Scope: ScopeLevel.Tenant };
    }

    /// <summary>對含 Content-Length 或串流傳輸一律計算實讀大小，租用陣列在任何返回路徑清除。</summary>
    private static async Task<byte[]?> ReadBody(HttpRequest request, CancellationToken ct)
    {
        const int limit = MemberImportTemplate.MaximumBytes;
        if (request.ContentLength > limit) return null;
        var capacity = request.ContentLength is { } length ? checked((int)length + 1) : limit + 1;
        var buffer = ArrayPool<byte>.Shared.Rent(capacity);
        try
        {
            var used = 0;
            while (used < capacity)
            {
                var read = await request.Body.ReadAsync(buffer.AsMemory(used, capacity - used), ct).ConfigureAwait(false);
                if (read == 0) return buffer.AsSpan(0, used).ToArray();
                used += read;
            }
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>在固定產品租約內核對實際組織，完整等待同步提交及釋放，再發布不含資源的結果。</summary>
    private T Execute<T>(Func<IOrganizationService, T> operation, CancellationToken ct)
    {
        if (!Guid.TryParseExact(configuration["Channels:OrganizationId"], "D", out var expected) || expected == Guid.Empty)
            throw new InvalidOperationException("Member import organization is unavailable.");

        ct.ThrowIfCancellationRequested();
        var lease = manager.Acquire(ct);
        Exception? primary = null;
        try
        {
            var service = lease.Service;
            ct.ThrowIfCancellationRequested();
            if (service.Execute(new WhoAmIRequest()) is not WhoAmIResponse identity ||
                identity.OrganizationId != expected || identity.UserId == Guid.Empty || identity.BusinessUnitId == Guid.Empty)
                throw new InvalidOperationException("Member import organization does not match the deployment.");

            ct.ThrowIfCancellationRequested();
            return operation(service);
        }
        catch (Exception failure)
        {
            primary = failure;
            try { lease.MarkFaulted(); }
            catch (Exception cleanup) { diagnostics.Report(cleanup, "GoodShepherd2.Import.FaultLease", CancellationToken.None); }
            throw;
        }
        finally
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) when (primary is not null)
            {
                diagnostics.Report(cleanup, "GoodShepherd2.Import.ReleaseLease", CancellationToken.None);
            }
        }
    }

    /// <summary>禁止代理與瀏覽器保留輸入或匯入摘要。</summary>
    private static void ProtectResponse(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
    }
}
