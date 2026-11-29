/*
檔案整體說明
目的與定位：F5 實機清理前，由本輪寫前範圍、已確認的 Gateway 摘要及獨立讀回的 Dataverse 列產生條件刪除。
主要功能與流程：用正式主鍵、產品、租戶、核定 T01、操作和批次鍵共同綁定；再核對接受或拒絕的終態和版本，才產生候選。
信任與失敗：外層必須持有三把資源鎖、確認組織、建立精確讀回並處理清理交易。有缺漏或不同範圍就拒絕，不回顯值。
資源與隔離：本檔只借用單次讀回的 SDK 值，不建立連線、快取或背景工作，也不送出候選；由外層排空及回讀刪除結果。
驗證方式：以離線合成列證明接受與拒絕對應各自的正式鍵與版本，錯資料不能成為刪除候選，不代表已清理任何遠端資料。
*/
using System;
using System.Globalization;
using System.IO;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>限定本輪 c121／c124 發送紀錄的純值驗證，不擁有遠端資源或租戶清理權。</summary>
internal static class F5PushLiveRecordProof
{
    internal const string Product = "GoodShepherd2";
    internal const string Channel = "2012804957";
    internal const string EntityName = "new_sendrecord";

    /// <summary>每次建立本案獨占的欄位集合；不讀推播內容、姓名、收件人或 credential。</summary>
    internal static ColumnSet Columns() => new("new_sendrecordid", "new_tenant", "new_product", "new_channelkey",
        "new_correlationid", "new_batchkey", "new_batchindex", "new_batchcount", "new_recipientcount",
        "new_messagecount", "new_category", "new_result", "new_attempts", "new_errorcode");

    /// <summary>精確驗回一人一則的終態，再以讀回當下的正版本保護候選與執行之間的競爭。</summary>
    internal static DeleteRequest CreateDelete(F5LiveJournalTenant scope, SendBatchSummary summary, Entity row)
    {
        var accepted = scope.Code == "c121";
        var index = accepted ? 0 : -1;
        var outcome = accepted ? SendRecordOutcome.Accepted : SendRecordOutcome.Rejected;
        if (scope.Code is not ("c121" or "c124") || scope.TenantId == Guid.Empty || scope.ChannelKey != Channel ||
            scope.CorrelationId is not { Length: 40 } correlation || !correlation.StartsWith("f5-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(correlation.AsSpan(3, 32), "N", out var run) || run == Guid.Empty ||
            correlation != "f5-" + run.ToString("N") + "-" + scope.Code ||
            scope.BatchKey != SendBatchKeys.Create(Product, Channel, scope.TenantId, correlation, index) ||
            summary is not { RecipientCount: 1 } || summary.RecordId == Guid.Empty || summary.Outcome != outcome)
            throw Rejected();

        if (row is null || row.LogicalName != EntityName || row.Id != summary.RecordId ||
            Read(row, "new_sendrecordid") is not Guid id || id != summary.RecordId ||
            Read(row, "new_tenant") is not EntityReference { LogicalName: "account" } tenant || tenant.Id != scope.TenantId ||
            !Equals(Read(row, "new_product"), Product) || !Equals(Read(row, "new_channelkey"), Channel) ||
            !Equals(Read(row, "new_correlationid"), correlation) || !Equals(Read(row, "new_batchkey"), scope.BatchKey) ||
            !Equals(Read(row, "new_batchindex"), index) || !Equals(Read(row, "new_batchcount"), 1) ||
            !Equals(Read(row, "new_recipientcount"), 1) || !Equals(Read(row, "new_messagecount"), 1) ||
            Read(row, "new_category") is not OptionSetValue category || category.Value != (int)MessageCategory.Transactional ||
            Read(row, "new_result") is not OptionSetValue result || result.Value != (int)outcome ||
            !Equals(Read(row, "new_attempts"), accepted ? 1 : 0) ||
            !Equals(Read(row, "new_errorcode"), accepted ? null : "NonTestTenant") ||
            row.RowVersion is not { Length: >= 1 and <= 20 } version ||
            !long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var serial) || serial <= 0)
            throw Rejected();

        return new DeleteRequest
        {
            Target = new EntityReference(EntityName, id) { RowVersion = version },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>讀取實際 SDK 欄位，缺值保持 null，不能還原成合法零或預設列舉。</summary>
    private static object? Read(Entity row, string name) => row.Attributes.TryGetValue(name, out var value) ? value : null;

    /// <summary>固定失敗分類不含列值、個資或外部回應。</summary>
    private static InvalidDataException Rejected() => new("F5 live send record ownership or terminal state is unconfirmed.");
}
