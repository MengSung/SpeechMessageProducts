/*
檔案整體說明
目的與定位：處理已由共用 WebhookReceiver 驗簽、去重並交付的音訊科技 T00 follow 事件，依 01A G1-1 將該 LINE 使用者的宮格指向產品 A0。
主要功能與流程：CanHandle 僅接受 Host 固定 T00 Channel 上唯一且格式正確的 follow/userId 欄位；HandleAsync 再驗一次事件形狀並 await ILineRichMenuAssignmentWorkflow.AssignOrThrowAsync("A0")，成功前不回報處理完成。重複事件由入隊前的 SQL 去重擋下。
信任與隔離：Channel ID 來源是已驗簽 envelope，但不代表申請人業務授權；不讀表單、網址、租戶、Contact 或 D365。userId 只在單次 queue scope 使用，不輸出、不存入 handler 欄位、不跨事件快取。
資源與失敗：本類別是 scoped 無狀態 handler，借用當次 RichMenu workflow；所有工作完整 await，遵守 queue 的 event deadline／Host drain cancellation。取消與真正 provider 故障原樣傳回 queue，由既有 owner 釋放 scope 與容量；不建立 HttpClient、Task、timer 或 subscription。
維護與驗證：SpeechMessageOaWebhookEndpointTests 用合成 follow envelope、真實 Program pipeline 與受控 RichMenu workflow，斷言正確 T00 user 只指派一次 A0、非 follow／錯 Channel／重複欄位為 no-op、故障原樣傳播、取消不進外部 workflow。離線測試不等同 LINE OA 實機。
*/
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.RichMenus;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;

namespace SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;

/// <summary>將固定 T00 user follow 事件指派至音訊科技 OA 的 A0 申請者宮格。</summary>
internal sealed class SpeechMessageOaEventHandler(
    SpeechMessageOaWebhookConfiguration configuration,
    ILineRichMenuAssignmentWorkflow assignmentWorkflow) : IChurchMessageHandler
{
    /// <summary>同一產品中不含 tenant 或 user 資料的固定 handler 名稱。</summary>
    public string Name => "speechmessage-follow";

    /// <summary>T00 follow 是較具體的產品事件，優先於無前綴訊息型 fallback。</summary>
    public int Priority => 100;

    /// <summary>follow 不是 postback，不接管任何文字前綴或 F9 `ap=` 資料。</summary>
    public IReadOnlyCollection<string> PostbackPrefixes { get; } = Array.Empty<string>();

    /// <summary>只對固定 T00 的有效 follow/userId 事件回 true，避免 actor 或 caller 輸入作為路由依據。</summary>
    /// <param name="envelope">共用 receiver 已驗簽並 clone 的單一事件。</param>
    /// <returns>Channel、事件與 user source 欄位均唯一且合法時為 true。</returns>
    public bool CanHandle(WebhookEnvelope envelope) => envelope is not null &&
        TryGetFollowUserId(envelope, configuration.ChannelId, out _);

    /// <summary>指派 A0 並等待完整 provider 操作結束後才返回 queue。</summary>
    /// <param name="envelope">本 queue scope 借用的 detached envelope。</param>
    /// <param name="cancellationToken">既有 queue 的事件期限與 Host drain token。</param>
    /// <returns>完整觀察並等待 RichMenu workflow 的操作。</returns>
    public async ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetFollowUserId(envelope, configuration.ChannelId, out var userId)) return;
        await assignmentWorkflow.AssignOrThrowAsync(userId, "A0", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>拒絕缺少或重複的 JSON 欄位，避免 JSON parser last-value 行為造成事件來源歧義。</summary>
    private static bool TryGetFollowUserId(WebhookEnvelope envelope, string? expectedChannelId, out string userId)
    {
        userId = string.Empty;
        if (expectedChannelId is null || !string.Equals(envelope.ChannelId, expectedChannelId, StringComparison.Ordinal) ||
            envelope.Event.ValueKind != JsonValueKind.Object ||
            !TryGetUnique(envelope.Event, "type", out var eventType) || eventType.ValueKind != JsonValueKind.String ||
            !string.Equals(eventType.GetString(), "follow", StringComparison.Ordinal) ||
            !TryGetUnique(envelope.Event, "source", out var source) || source.ValueKind != JsonValueKind.Object ||
            !TryGetUnique(source, "type", out var sourceType) || sourceType.ValueKind != JsonValueKind.String ||
            !string.Equals(sourceType.GetString(), "user", StringComparison.Ordinal) ||
            !TryGetUnique(source, "userId", out var id) || id.ValueKind != JsonValueKind.String ||
            id.GetString() is not { Length: 33 } candidate || candidate[0] != 'U' ||
            !IsHexUserId(candidate.AsSpan(1)))
            return false;
        userId = candidate;
        return true;
    }

    /// <summary>固定長 ASCII 十六進位 LINE user ID，避免 Unicode look-alike 字元進入 provider API。</summary>
    private static bool IsHexUserId(ReadOnlySpan<char> value)
    {
        foreach (var character in value)
            if (!(character is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f')) return false;
        return true;
    }

    /// <summary>只接受 JSON object 內恰好一個 ordinal 欄位。</summary>
    private static bool TryGetUnique(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        var found = false;
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.Ordinal)) continue;
            if (found) return false;
            found = true;
            value = property.Value;
        }
        return found;
    }
}
