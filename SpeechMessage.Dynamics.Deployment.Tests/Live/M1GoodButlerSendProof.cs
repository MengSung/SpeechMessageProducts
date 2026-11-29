/*
檔案整體說明
目的與定位：M1 好管家機器預演的唯讀證據驗證。兩個測試租戶共用核定 Channel，仍須各有不同正式租戶、發送列及 LINE 收據。
主要功能與流程：依本輪識別與 b001／b002 各自重算批次鍵，核對獨立讀回的正式主鍵、產品、租戶、Channel、已接受狀態、計數及版本。依讀回版本產生條件刪除候選，供編排檢核兩案後一併發布。
使用邊界與維護：呼叫端須先驗證核定 construction 的伺服器身分、配發清冊、Channel 歸屬、每次 HTTP 觀察及批次唯一讀回。只有呼叫端可持鎖執行及獨立讀回清理；未知結果應保留清冊。
資源與隔離：純同步檢查借用當次 SDK 列及已去識別的收據雜湊；不改輸入、不持有 SDK、不發送或刪除、不跨回合保存。離線案例覆蓋同 Channel、交錯租戶、未知結果及版本缺失，未代表實機驗收。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>單一測試租戶已確認的 Gateway 終態、HTTP 摘要及獨立資料列，只由該回合 caller 持有。</summary>
/// <param name="TenantId">F12 已驗證本輪租戶的正式主鍵。</param>
/// <param name="Summary">該租戶 Gateway 的單一已接受批次。</param>
/// <param name="HttpStatus">觀察器對該批次的最終 status。</param>
/// <param name="HttpAttempts">該批次呼叫 HTTP 的次數增量。</param>
/// <param name="RequestIdHash">單一 LINE request ID 的 SHA-256，不傳送原收據。</param>
/// <param name="Row">獨立租約依精確批次鍵讀出的唯一列，caller 不得在本次驗證中修改。</param>
internal sealed record M1GoodButlerSendEvidence(Guid TenantId, SendBatchSummary Summary,
    int HttpStatus, int HttpAttempts, string RequestIdHash, Entity Row);

/// <summary>本機 M1 測試工具，驗證兩案都完成才發布清理候選，不執行任何遠端操作。</summary>
internal static class M1GoodButlerSendProof
{
    /// <summary>此驗收只針對核定好管家測試組織，不做產品回落。</summary>
    internal const string Product = "GoodButler";

    /// <summary>b001 與 b002 從同一個已驗證的 Channel 接線取得；不同正式租戶與收據不可混用。</summary>
    internal static DeleteRequest[] CreateDeletes(Guid run, string channel, M1GoodButlerSendEvidence first,
        M1GoodButlerSendEvidence second)
    {
        if (run == Guid.Empty || channel is not { Length: 10 } || !channel.All(char.IsAsciiDigit)) throw Rejected();
        RequireDistinct(first, second);

        var firstDelete = CreateDelete(run, channel, "b001", first.TenantId, first);
        var secondDelete = CreateDelete(run, channel, "b002", second.TenantId, second);
        return [firstDelete, secondDelete];
    }

    /// <summary>確保雙租戶及各自正式發送列、LINE 收據都獨立，避免同一證據被當作兩次成功。</summary>
    internal static void RequireDistinct(M1GoodButlerSendEvidence first, M1GoodButlerSendEvidence second)
    {
        if (first.TenantId == second.TenantId || first.Summary.RecordId == second.Summary.RecordId ||
            string.Equals(first.RequestIdHash, second.RequestIdHash, StringComparison.OrdinalIgnoreCase))
            throw Rejected();
    }

    /// <summary>機器預演每個測試租戶各自的正規事件鍵，供寫前清冊、Gateway 及讀回使用。</summary>
    internal static string CorrelationId(Guid run, string code) => "m1-" + run.ToString("N") + "-" + code;

    /// <summary>以寫前租戶、正式主鍵、事件鍵、產品範圍及收據核對讀回，生成以當下版本保護的清理候選。</summary>
    internal static DeleteRequest CreateDelete(Guid run, string channel, string code, Guid expectedTenant, M1GoodButlerSendEvidence evidence)
    {
        var summary = evidence.Summary;
        var row = evidence.Row;
        if (expectedTenant == Guid.Empty || evidence.TenantId != expectedTenant || evidence.HttpStatus != (int)HttpStatusCode.OK ||
            evidence.HttpAttempts is < 1 or > 4 ||
            evidence.RequestIdHash is not { Length: 64 } || !evidence.RequestIdHash.All(char.IsAsciiHexDigit) ||
            summary.RecordId == Guid.Empty || summary.RecipientCount != 1 || summary.Outcome != SendRecordOutcome.Accepted)
            throw Rejected();

        var correlation = CorrelationId(run, code);
        var batch = SendBatchKeys.Create(Product, channel, evidence.TenantId, correlation, 0);
        if (row.LogicalName != F5PushLiveRecordProof.EntityName || row.Id != summary.RecordId ||
            !Equals(Read(row, "new_sendrecordid"), summary.RecordId) ||
            Read(row, "new_tenant") is not EntityReference { LogicalName: "account" } tenant || tenant.Id != evidence.TenantId ||
            !Equals(Read(row, "new_product"), Product) || !Equals(Read(row, "new_channelkey"), channel) ||
            !Equals(Read(row, "new_correlationid"), correlation) || !Equals(Read(row, "new_batchkey"), batch) ||
            !Equals(Read(row, "new_batchindex"), 0) || !Equals(Read(row, "new_batchcount"), 1) ||
            !Equals(Read(row, "new_recipientcount"), 1) || !Equals(Read(row, "new_messagecount"), 1) ||
            Read(row, "new_category") is not OptionSetValue { Value: (int)MessageCategory.Transactional } ||
            Read(row, "new_result") is not OptionSetValue { Value: (int)SendRecordOutcome.Accepted } ||
            !Equals(Read(row, "new_attempts"), evidence.HttpAttempts) || Read(row, "new_errorcode") is not null ||
            row.RowVersion is not { Length: >= 1 and <= 20 } version ||
            !long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var serial) || serial <= 0)
            throw Rejected();

        return new DeleteRequest
        {
            Target = new EntityReference(F5PushLiveRecordProof.EntityName, summary.RecordId) { RowVersion = version },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>缺失欄位保持 null，避免把未讀到的欄位誤當合法整數或空選項。</summary>
    private static object? Read(Entity row, string name) => row.Attributes.TryGetValue(name, out var value) ? value : null;

    /// <summary>固定分類不帶租戶、收據原值、版本、品牌或其他外部內容。</summary>
    private static InvalidDataException Rejected() => new("M1 GoodButler send or cleanup ownership is unconfirmed.");
}
