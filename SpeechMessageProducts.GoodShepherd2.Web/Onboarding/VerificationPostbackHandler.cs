/*
 * 檔案整體說明
 * 目的與定位：處理好牧人 T00 已驗證 Webhook 的資格核驗按鈕，將一次事件交給權威案件服務。
 * 主要功能與流程：驗證固定來源、伺服器簽章及資料形狀。重驗平台測試帳戶後解析唯一 Contact，傳遞 webhookEventId、建卡版本、項目版次及明確目標給案件服務重驗 F8。接著重讀仍供審核的同版案件，使用該事件的單次回覆 token 送出目前核驗卡，讓後續按鈕對應最新清單。
 * 使用邊界與維護：不接受呼叫端平台帳戶或未簽內容。事件、來源、回覆 token、卡片與租約限當次處理，不進日誌或共用快取。解析 Contact 的 SDK 租約先釋放，才進行 F8、案件寫入及回覆。
 * 資源與驗證：佇列完整等待最多八秒的單次 LINE HTTP 呼叫，並在取消時取消該 client 的請求；SDK、client 與取消註冊按依賴順序處置，不重試或另起背景工作。原失敗交既有佇列診斷，次要清理失敗個別交同一 Host 診斷。測試覆蓋來源、竄改、撤權、重送、反向按鈕，以及租約淘汰與歸還的雙重故障。
 */
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>單次平台核驗操作的 Webhook 接線。</summary>
internal sealed class VerificationPostbackHandler(VerificationPostbackSigner signer, VerificationService verification,
    IReviewStore store, IDataverseConnectionManager manager, IHttpClientFactory clients,
    SpeechMessageOaWebhookConfiguration t00, ExceptionDiagnostics diagnostics, Guid platformAccountId, string channelId) : IChurchMessageHandler
{
    /// <summary>固定處理器名稱，供路由組裝檢查。</summary>
    public string Name => "gs2-onboarding-verification";

    /// <summary>此處理器映射核定的專屬按鈕前綴。</summary>
    public int Priority => 100;

    /// <summary>只處理核驗前綴，保留 F9 最終決定的原生前綴。</summary>
    public IReadOnlyCollection<string> PostbackPrefixes { get; } = Array.AsReadOnly([VerificationPostbackSigner.Prefix]);

    /// <summary>在 T00 查找核驗 postback，簽章和角色在處理時確實驗證。</summary>
    public bool CanHandle(WebhookEnvelope envelope) =>
        envelope.ChannelId == channelId && ReadString(envelope.Event, "type") == "postback" &&
        envelope.Event.TryGetProperty("postback", out var postback) &&
        ReadString(postback, "data")?.StartsWith(VerificationPostbackSigner.Prefix, StringComparison.Ordinal) == true;

    /// <summary>驗證簽章及唯一來源，等候核驗與授權後的單次事件回覆完成才返回。</summary>
    public async ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanHandle(envelope) ||
            !signer.TryVerify(ReadString(envelope.Event.GetProperty("postback"), "data"), out var action) ||
            !envelope.Event.TryGetProperty("source", out var source) || ReadString(source, "type") != "user" ||
            ReadString(source, "userId") is not { Length: 33 } userId || userId[0] != 'U' ||
            !IsLowerHex(userId.AsSpan(1)))
            return;

        Guid contact = ResolveContact(userId, cancellationToken);
        if (contact == Guid.Empty) return;
        var command = new VerificationCommand(action.ApplicationId, action.ReviewVersion, action.Item, action.Verified,
            envelope.WebhookEventId, action.ItemRevision);
        VerificationResult result = await verification.SetVerificationAsync(command, contact, userId, cancellationToken)
            .ConfigureAwait(false);
        if (result.Kind is not (VerificationResultKind.Applied or VerificationResultKind.AlreadyProcessed) ||
            envelope.ReplyToken is not { } replyToken)
            return;

        TenantApplication? current = await store.FindByIdAsync(GoodShepherd2Product.Name, action.ApplicationId, cancellationToken)
            .ConfigureAwait(false);
        // 內容版本或審核狀態已變更時，舊事件不能取得新版本的控制項。
        if (current is null || current.Id != action.ApplicationId || current.Product != GoodShepherd2Product.Name ||
            current.ReviewVersion != action.ReviewVersion ||
            current.Status is not (ApplicationStatus.Submitted or ApplicationStatus.UnderReview))
            return;

        await ReplyWithChecklistAsync(current, replyToken, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>借用同一 Host 固定 T00 憑證，以獨立的短期 client 回覆原事件，網路結果不確定時也不再次發送。</summary>
    private async Task ReplyWithChecklistAsync(TenantApplication current, string replyToken, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string accessToken = t00.ChannelAccessToken
            ?? throw new InvalidOperationException("Platform verification reply requires the configured T00 channel.");
        var card = ReviewFlexBuilder.BuildChecklist(current, signer);
        using HttpClient http = clients.CreateClient(VerificationHosting.ReplyClientName);
        using var line = new LineMessagingClient(http, accessToken);
        Task reply = line.ReplyMessageAsync(replyToken, [card]);
        // SDK 的 Reply 介面沒有 CancellationToken。這個 HttpClient wrapper 只有本次呼叫在使用。
        using var registration = ct.UnsafeRegister(static value => ((HttpClient)value!).CancelPendingRequests(), http);
        await reply.ConfigureAwait(false);
    }

    /// <summary>同一短期租約驗證平台及 Contact。次要清理錯誤不覆蓋原失敗，歸還單獨失敗則停止交付身分。</summary>
    private Guid ResolveContact(string userId, CancellationToken ct)
    {
        var lease = manager.Acquire(ct);
        Exception? primary = null;
        try
        {
            if (!PlatformApprovalScopePolicy.IsActiveTestPlatform(lease.Service, platformAccountId, ct))
                return Guid.Empty;

            var query = new QueryExpression("contact")
            {
                TopCount = 2,
                ColumnSet = new ColumnSet("parentcustomerid", "new_lineid", "statecode")
            };
            query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, platformAccountId);
            query.Criteria.AddCondition("new_lineid", ConditionOperator.Equal, userId);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            EntityCollection rows = lease.Service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
                throw new InvalidOperationException("Ambiguous platform verification contact.");
            Entity? row = rows.Entities.SingleOrDefault();
            return row?.LogicalName == "contact" && row.GetAttributeValue<string>("new_lineid") == userId &&
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
                row.GetAttributeValue<EntityReference>("parentcustomerid") is { LogicalName: "account" } parent &&
                parent.Id == platformAccountId ? row.Id : Guid.Empty;
        }
        catch (Exception exception)
        {
            primary = exception;
            if (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                try { lease.MarkFaulted(); }
                catch (Exception cleanup) { diagnostics.Report(cleanup, "GoodShepherd2.VerificationContact.Fault"); }
            }
            throw;
        }
        finally
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) when (primary is not null)
            {
                diagnostics.Report(cleanup, "GoodShepherd2.VerificationContact.Release");
            }
        }
    }

    /// <summary>LINE 來源只接受固定格式，永遠不從回傳按鈕讀使用者識別。</summary>
    private static bool IsLowerHex(ReadOnlySpan<char> value)
    {
        foreach (char c in value)
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        return true;
    }

    /// <summary>要求具名屬性恰好一個且為字串，拒絕巢狀 JSON 的重複欄位。</summary>
    private static string? ReadString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        string? value = null;
        bool found = false;
        foreach (var property in element.EnumerateObject())
        {
            if (!property.NameEquals(name)) continue;
            if (found || property.Value.ValueKind != JsonValueKind.String) return null;
            found = true;
            value = property.Value.GetString();
        }
        return value;
    }
}
