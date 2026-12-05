/*
 * 檔案整體說明
 * 目的與定位：供 G1-5 原配發事件重送時查證 F5 是否已接受首次邀請。讀回不需要邀請明碼或目前的通知本文。
 * 主要流程：以既有 F5 批次鍵規則單次查詢，核對組織、產品、平台、頻道、正式案件綁定的事件鍵及當案申請人摘要。
 * 確認批次主名稱、整案及內容摘要符合 F5 持久契約；兩個內容摘要只驗形狀，讀回時無須重建原邀請內容。
 * 只有合法的已接受終態回成功。查無才允許呼叫端進入原發碼流程。其他終態、未知、重複或讀回不符一律停止。
 * 使用邊界與維護：檢查只接收伺服器的已驗識別，並遵守既有 F5 單批兩則訊息與收件人陣列摘要格式。沒有發送或寫入。
 * 每次查詢獨占短期 SDK 租約，於回應前歸還，不保留資料列、收件人、連線或背景工作。次要清理錯誤交共用告警，
 * 不覆蓋原始錯誤。合成測試核對批次鍵、資料隔離與租約釋放，實機須與既有發送紀錄讀回比對。
 */
using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>以既有 F5 正式發送紀錄判定原開通通知是否已接受。無持久資源、重試或快取。</summary>
internal sealed class AdminInviteDeliveryReceipt(IDataverseConnectionManager manager, ExceptionDiagnostics diagnostics,
    Guid organizationId)
{
    private const string EntityName = "new_sendrecord";
    private const string KeyName = "new_batchkey";
    private static readonly SearchValues<char> LowerHex = SearchValues.Create("0123456789abcdef");

    /// <summary>只對同一配發、案件及申請人的已接受結果回 true。只有查無紀錄回 false。</summary>
    internal bool WasAccepted(Guid platformId, string channelId, Guid applicationId, string recipient,
        string operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (organizationId == Guid.Empty || applicationId == Guid.Empty || !PlatformReviewRecipients.ValidUserId(recipient) ||
            !operation.StartsWith(AdminActivationInviteNotification.OperationPrefix, StringComparison.Ordinal))
            throw new InvalidOperationException("The initial invitation receipt scope is invalid.");

        string correlation = FormattableString.Invariant($"platform:{applicationId:N}:{operation}");
        string key = SendBatchKeys.Create(GoodShepherd2Product.Name, channelId, platformId, correlation, 0);
        var lease = manager.Acquire(ct);
        Exception? primary = null;
        try
        {
            var service = lease.Service;
            var identity = service.Execute(new WhoAmIRequest()) as WhoAmIResponse;
            ct.ThrowIfCancellationRequested();
            if (identity?.OrganizationId != organizationId)
                throw new InvalidOperationException("The initial invitation receipt organization is invalid.");

            var query = new QueryExpression(EntityName)
            {
                TopCount = 2,
                ColumnSet = new ColumnSet("new_sendrecordid", "new_name", "new_product", "new_tenant", "new_channelkey",
                    "new_correlationid", KeyName, "new_batchindex", "new_batchcount", "new_category", "new_recipientcount",
                    "new_messagecount", "new_retrykey", "new_recipienthash", "new_operationhash", "new_payloadhash",
                    "new_sendernote", "new_result", "new_attempts", "new_errorcode")
            };
            query.Criteria.AddCondition(KeyName, ConditionOperator.Equal, key);
            EntityCollection rows = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
                throw new InvalidOperationException("The initial invitation receipt is ambiguous.");
            if (rows.Entities.Count == 0) return false;

            // F5 的單人名單是緊湊 JSON 字串陣列。已驗 LINE 識別僅包含 ASCII 十六進位字元，序列化結果與 F5 相同。
            string recipientHash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { recipient })));
            Entity row = rows.Entities[0];
            if (!MatchesAcceptedReceipt(row, platformId, channelId, correlation, key, recipientHash))
                throw new InvalidOperationException("The initial invitation receipt did not confirm delivery to the saved applicant.");
            return true;
        }
        catch (Exception exception)
        {
            primary = exception;
            if (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                try { lease.MarkFaulted(); }
                catch (Exception cleanup) { diagnostics.Report(cleanup, "GoodShepherd2.AdminInviteReceipt.Fault"); }
            }
            throw;
        }
        finally
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) when (primary is not null)
            {
                diagnostics.Report(cleanup, "GoodShepherd2.AdminInviteReceipt.Release");
            }
        }
    }

    /// <summary>確認正式、已完成的單人邀請批次，只接受與 F5 寫入契約一致的不可變欄位和終態。</summary>
    private static bool MatchesAcceptedReceipt(Entity row, Guid platformId, string channelId, string correlation,
        string key, string recipientHash) =>
        row.LogicalName == EntityName && row.Id != Guid.Empty && row.GetAttributeValue<Guid>("new_sendrecordid") == row.Id &&
        long.TryParse(row.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out long version) && version > 0 &&
        row.GetAttributeValue<string>("new_product") == GoodShepherd2Product.Name &&
        row.GetAttributeValue<EntityReference>("new_tenant") is { LogicalName: "account" } account &&
        account.Id == platformId && account.KeyAttributes.Count == 0 &&
        row.GetAttributeValue<string>("new_channelkey") == channelId &&
        row.GetAttributeValue<string>("new_correlationid") == correlation && row.GetAttributeValue<string>(KeyName) == key &&
        row.GetAttributeValue<string>("new_name") == key &&
        IsF5Digest(row.GetAttributeValue<string>("new_operationhash")) &&
        IsF5Digest(row.GetAttributeValue<string>("new_payloadhash")) &&
        row.GetAttributeValue<string>("new_sendernote") is null or "sender-name-contains-line" &&
        row.GetAttributeValue<int?>("new_batchindex") == 0 && row.GetAttributeValue<int?>("new_batchcount") == 1 &&
        row.GetAttributeValue<OptionSetValue>("new_category")?.Value == (int)MessageCategory.Transactional &&
        row.GetAttributeValue<int?>("new_recipientcount") == 1 && row.GetAttributeValue<int?>("new_messagecount") == 2 &&
        Guid.TryParseExact(row.GetAttributeValue<string>("new_retrykey"), "D", out Guid retry) && retry == SendBatchKeys.RetryKey(key) &&
        row.GetAttributeValue<string>("new_recipienthash") == recipientHash &&
        row.GetAttributeValue<OptionSetValue>("new_result")?.Value == (int)SendRecordOutcome.Accepted &&
        row.GetAttributeValue<int?>("new_attempts") is >= 1 and <= 4 && row.GetAttributeValue<string>("new_errorcode") is null;

    /// <summary>核對 F5 保存的小寫 SHA-256 形狀。拒絕缺值及轉碼，無須讀取或保存原始訊息。</summary>
    private static bool IsF5Digest(string? value) =>
        value is { Length: 64 } && value.AsSpan().IndexOfAnyExcept(LowerHex) < 0;
}
