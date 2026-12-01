/*
檔案整體說明
目的與定位：保全 M1 c001 在手機兩次按卡時由產品 Webhook 真正寫入的回覆紀錄。
主要功能與流程：核定本輪唯一測試租戶及唯一可操作的審核卡。送卡前確認沒有回覆，第一次人工回覆後要求一筆合格正式紀錄，第二次要求原記錄不變且新增另一筆；保存穩定批次與原版號供同一次清理交易。後續不讀文字、令牌、收件人或 LINE 事件本文。
使用邊界與維護：回覆不能以顯示名猜測租戶，查詢只限本輪新建 c001、固定 T01、好牧人和 webhook 前綴。人員確認與詳細審核決定讀回由外層負責，缺列或有其他來源造成歧義則拒絕。沒有資源池或背景工作；JSON 使用原回合有界讀者及不覆寫的 writer。
*/
using System;
using System.IO;
using System.Linq;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

internal sealed partial class M1ShepherdApprovalRun
{
    /// <summary>最多三列以分辨超額，依固定產品、原正式租戶與 T01 查 Webhook 的正式發送紀錄。</summary>
    internal QueryExpression QueryReplies()
    {
        var query = new QueryExpression(F5PushLiveRecordProof.EntityName) { TopCount = 3, ColumnSet = F5PushLiveRecordProof.Columns() };
        query.Criteria.AddCondition("new_tenant", ConditionOperator.Equal, scope.Tenant);
        query.Criteria.AddCondition("new_product", ConditionOperator.Equal, Product);
        query.Criteria.AddCondition("new_channelkey", ConditionOperator.Equal, Channel);
        query.Criteria.AddCondition("new_correlationid", ConditionOperator.BeginsWith, "wh-");
        return query;
    }

    /// <summary>公開卡片前，為剛建立且唯一的測試租戶核對零 webhook 回覆並持久化。</summary>
    internal void RecordReplyBaseline(EntityCollection rows)
    {
        if (rows is null || rows.MoreRecords || rows.Entities.Count != 0) throw Rejected();
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(PathFor(".approval-reply-before.json")), scope);
    }

    /// <summary>第一次手機回覆後核對唯一正式發送列；只把該列的關聯暫借給同輪 F11 讀者。</summary>
    internal string RecordFirstReply(EntityCollection rows)
    {
        if (Read<Scope>(".approval-reply-before.json") != scope ||
            rows is null || rows.MoreRecords || rows.Entities.Count != 1) throw Rejected();
        var row = rows.Entities[0];
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(PathFor(".approval-reply-first.json")),
            new ReplyReceipt(scope, RequireReplyKey(row)));
        return row.GetAttributeValue<string>("new_correlationid");
    }

    /// <summary>第二次必須新增加一個不同正式鍵、原列保持不變，才保存第二筆。</summary>
    internal void RecordSecondReply(EntityCollection rows)
    {
        var (_, second) = ReadPair(rows);
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(PathFor(".approval-reply-second.json")), new ReplyReceipt(scope, second));
    }

    /// <summary>重開時只接受兩次原收據及當下正式版本全等的兩筆候選。</summary>
    internal ReplyKey[] RequireReplyCleanup(EntityCollection rows)
    {
        var (first, second) = ReadPair(rows);
        if (Read<ReplyReceipt>(".approval-reply-second.json") != new ReplyReceipt(scope, second)) throw Rejected();
        return [first, second];
    }

    /// <summary>第一個鍵和版本皆須留在原集合。第二個須有不同主鍵、關聯與批次，重複時不擇一。</summary>
    private (ReplyKey First, ReplyKey Second) ReadPair(EntityCollection rows)
    {
        var saved = Read<ReplyReceipt>(".approval-reply-first.json");
        if (saved.Scope != scope || Read<Scope>(".approval-reply-before.json") != scope ||
            rows is null || rows.MoreRecords || rows.Entities.Count != 2) throw Rejected();
        var a = RequireReplyKey(rows.Entities[0]);
        var b = RequireReplyKey(rows.Entities[1]);
        if (a.Record == b.Record || a.Batch == b.Batch) throw Rejected();
        if (a == saved.Key) return (a, b);
        if (b == saved.Key) return (b, a);
        throw Rejected();
    }

    /// <summary>核對所有接受終態欄位與重算批次，不接受其他紀錄或不完整型別。</summary>
    private ReplyKey RequireReplyKey(Entity row)
    {
        if (row is not { LogicalName: F5PushLiveRecordProof.EntityName } || row.Id == Guid.Empty ||
            !Matches(row, "new_sendrecordid", row.Id) || !Reference(row, "new_tenant", "account", scope.Tenant) ||
            !Matches(row, "new_product", Product) || !Matches(row, "new_channelkey", Channel) ||
            row.GetAttributeValue<string>("new_correlationid") is not { Length: >= 4 and <= 67 } correlation ||
            !correlation.StartsWith("wh-", StringComparison.Ordinal) ||
            !correlation.Skip(3).All(static character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.') ||
            !Matches(row, "new_batchindex", 0) || !Matches(row, "new_batchcount", 1) ||
            !Matches(row, "new_recipientcount", 1) || !Matches(row, "new_messagecount", 1) ||
            !Choice(row, "new_category", (int)MessageCategory.Transactional) ||
            !Choice(row, "new_result", (int)SendRecordOutcome.Accepted) || !Matches(row, "new_attempts", 1) ||
            (row.Attributes.TryGetValue("new_errorcode", out var error) && error is not null)) throw Rejected();
        var batch = SendBatchKeys.Create(Product, Channel, scope.Tenant, correlation, 0);
        if (!Matches(row, "new_batchkey", batch)) throw Rejected();
        _ = RequireVersion(row.RowVersion);
        return new(row.Id, row.RowVersion, batch);
    }

    /// <summary>單筆接受後的原正式 ID、版本和批次，不保存原事件本文或收件人。</summary>
    internal sealed record ReplyKey(Guid Record, string Version, string Batch);

    /// <summary>純值歷程與同輪作用域綁定，供交易前重新核對。</summary>
    private sealed record ReplyReceipt(Scope Scope, ReplyKey Key);
}
