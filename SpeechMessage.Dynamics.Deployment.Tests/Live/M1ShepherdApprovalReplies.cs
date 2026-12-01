/*
檔案整體說明
目的與定位：保全 M1 c001 在手機兩次按卡時由產品 Webhook 真正寫入的回覆紀錄。
主要功能與流程：核定本輪唯一測試租戶及唯一可操作的審核卡。送卡前確認沒有回覆，第一次人工回覆後要求一筆合格正式紀錄，第二次要求原記錄不變且新增另一筆；保存穩定批次與原版號供同一次清理交易。後續不讀文字、令牌、收件人或 LINE 事件本文。
使用邊界與維護：回覆不能以顯示名猜測租戶，查詢只限本輪新建 c001、固定 T01、好牧人和 webhook 前綴。人員確認與詳細審核決定讀回由外層負責，缺列或有其他來源造成歧義則拒絕。沒有資源池或背景工作；JSON 使用原回合有界讀者及不覆寫的 writer。
*/
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

internal sealed partial class M1ShepherdApprovalRun
{
    /// <summary>最多三列以分辨超額，依固定產品、原正式租戶與 T01 查 Webhook 的正式發送紀錄。</summary>
    internal QueryExpression QueryReplies(int topCount = 3)
    {
        var query = new QueryExpression(F5PushLiveRecordProof.EntityName) { TopCount = topCount, ColumnSet = F5PushLiveRecordProof.Columns() };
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

    /// <summary>第一次手機回覆後核對唯一正式發送列；只保存本輪原鍵與版本，不移交未重新核對的原始關聯。</summary>
    internal void RecordFirstReply(EntityCollection rows)
    {
        if (Read<Scope>(".approval-reply-before.json") != scope ||
            rows is null || rows.MoreRecords || rows.Entities.Count != 1) throw Rejected();
        var row = rows.Entities[0];
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(PathFor(".approval-reply-first.json")),
            new ReplyReceipt(scope, RequireReplyKey(row)));
    }

    /// <summary>第二次必須新增不同正式鍵且原列保持不變；只有此時才可移交原回覆供 F11 驗證。</summary>
    internal AcceptedReply RecordSecondReply(EntityCollection rows) => AcceptedReply.Confirm(this, rows);

    /// <summary>重開時只接受兩次原收據及當下正式版本全等的兩筆候選。</summary>
    internal ReplyKey[] RequireReplyCleanup(EntityCollection rows)
    {
        var (first, second) = ReadPair(rows);
        if (Read<ReplyReceipt>(".approval-reply-second.json") != new ReplyReceipt(scope, second)) throw Rejected();
        return [first, second];
    }

    /// <summary>續跑清理固定核定報告的事件集合，不保留關聯原文；正式回覆仍逐筆驗原批次、狀態、RowVersion。</summary>
    internal ReplyKey[] RequireRecoveredReplyCleanup(EntityCollection rows, string[] expected)
    {
        if (Read<Scope>(".approval-reply-before.json") != scope || rows is null || rows.MoreRecords ||
            rows.Entities.Count != expected.Length) throw Rejected();
        var correlations = rows.Entities.Select(row => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(
            row.GetAttributeValue<string>("new_correlationid") ?? throw Rejected())))).ToArray();
        RequireExactReplyEvents(expected, correlations);
        return rows.Entities.Select(RequireReplyKey).ToArray();
    }

    /// <summary>原決定另驗原版本；此處只准每一個相異已驗事件有且只有一筆回覆，不將總數固定為一。</summary>
    internal static void RequireExactReplyEvents(string[] expected, string[] current)
    {
        if (expected.Length is < 2 or > 3 || expected.Length != current.Length ||
            expected.Distinct(StringComparer.Ordinal).Count() != expected.Length ||
            current.Distinct(StringComparer.Ordinal).Count() != current.Length ||
            !new System.Collections.Generic.HashSet<string>(expected, StringComparer.Ordinal).SetEquals(current))
            throw Rejected();
    }

    /// <summary>保留初查主鍵、RowVersion 與批次；再次讀回必須相等才發 CAS，不可清除等待期間重建的同關聯資料。</summary>
    internal static void RequireUnchangedRecoveryReplies(ReplyKey[]? before, ReplyKey[] current)
    {
        if (before is null || current.Length != before.Length ||
            current.Select(key => key.Record).Distinct().Count() != current.Length ||
            before.Select(key => key.Record).Distinct().Count() != before.Length ||
            !new System.Collections.Generic.HashSet<ReplyKey>(before).SetEquals(current)) throw Rejected();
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

    /// <summary>
    /// 同輪原回覆的短命證明。T01 可由不同測試租戶共用；租戶身分由呼叫端已核身的 D365 及此原 c001 scope
    /// 驗證，不來自 SQL。只借給本輪 F11 查詢，原事件鍵不持久化、不發布至其他回合。
    /// </summary>
    internal sealed class AcceptedReply
    {
        private readonly Scope origin;
        private readonly string correlation;

        /// <summary>證明只有讀回原已接受列並記錄第二次回覆後才建立；不保留 SDK 或實體物件。</summary>
        private AcceptedReply(Scope origin, string correlation)
        {
            this.origin = origin;
            this.correlation = correlation;
        }

        /// <summary>以授權租戶範圍留下的原記錄驗明兩筆，再從仍是原版的第一筆借關聯給本輪 caller。</summary>
        internal static AcceptedReply Confirm(M1ShepherdApprovalRun operation, EntityCollection rows)
        {
            var (first, second) = operation.ReadPair(rows);
            var row = rows.Entities[0].Id == first.Record ? rows.Entities[0] : rows.Entities[1];
            _ = SchemaFiles.WriteNew(operation.root, Path.GetFileName(operation.PathFor(".approval-reply-second.json")),
                new ReplyReceipt(operation.scope, second));
            return new(operation.scope, row.GetAttributeValue<string>("new_correlationid"));
        }

        /// <summary>只有同一核身組織、正式租戶、回合及頻道可取關聯，不以共用頻道推定租戶。</summary>
        internal string RequireCorrelation(Guid run, Guid organization, Guid tenant, string channel) =>
            origin.Run == run && origin.Organization == organization && origin.Tenant == tenant && channel == Channel
                ? correlation : throw Rejected();
    }

    /// <summary>單筆接受後的原正式 ID、版本和批次，不保存原事件本文或收件人。</summary>
    internal sealed record ReplyKey(Guid Record, string Version, string Batch);

    /// <summary>純值歷程與同輪作用域綁定，供交易前重新核對。</summary>
    private sealed record ReplyReceipt(Scope Scope, ReplyKey Key);
}
