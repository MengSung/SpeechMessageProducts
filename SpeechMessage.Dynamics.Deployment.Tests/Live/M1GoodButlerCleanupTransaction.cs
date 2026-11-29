/*
檔案整體說明
目的與定位：M1 好管家機器預演與手機階段完成後，清理僅屬該兩輪的四筆發送紀錄，交由後續 F12 流程還原測試租戶。
主要功能與流程：重用兩輪證據驗證，在核定測試組織讀取精確批次及版本，再送出一次四筆 RowVersion 條件刪除交易。只有完整交易回應且另開租約逐筆驗回批次鍵與正式主鍵皆不存在，才回報此批完成。
使用邊界與維護：外層須持有計畫指定資源鎖，完成手機及兩階段驗收，核對目前 F12 清冊及所屬測試組織。入口只接受 construction 及該次已核定 GUID，不清理帳戶、宮格、其他組織或未核對的發送，所有證據留作後續 F12 對帳。
資源與隔離：寫入租約由本方法持有，交易應答後先關閉，驗回再使用獨立租約與 60 秒期限。寫前同步查詢由外層注入具期限的 SDK connector；有取消或讀回歧異時停止，不建立背景工作、不自動重送、不丟棄已確認的交易。僅暫存四組正式鍵，不保存 SDK 或使用者資料。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>核定測試組織的 M1 好管家發送紀錄清理交易。</summary>
internal static class M1GoodButlerCleanupTransaction
{
    /// <summary>
    /// 四案全部符合兩輪收據與即時版本後才提交單一交易。原操作於交易完成後被取消時，
    /// 仍盡量以獨立期限驗回本輪結果。任何不明結果留待持鎖者依原正式鍵對帳。
    /// </summary>
    internal static void Execute(string artifactRoot, Guid machineRun, Guid phoneRun, OrganizationDefinition target,
        Guid organization, string channel, Guid firstTenant, Guid secondTenant, IOrganizationConnector connector, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ct.ThrowIfCancellationRequested();
        if (target is not { Kind: "test", Name: "construction" } || organization == Guid.Empty ||
            string.IsNullOrWhiteSpace(target.Host))
            throw Rejected();

        var batchKeys = new Dictionary<Guid, string>(4);
        OrganizationLease? writeLease = null;
        DeleteRequest[] deletes;
        try
        {
            // 證據載入完整才由 Prepare 呼叫讀回委派，缺檔或跨輪混用時不開 SDK。
            deletes = M1GoodButlerCleanupPlan.Prepare(artifactRoot, machineRun, phoneRun, organization,
                channel, firstTenant, secondTenant, ReadBefore, ct);

            ct.ThrowIfCancellationRequested();
            var request = new ExecuteTransactionRequest
            {
                ReturnResponses = true,
                Requests = new OrganizationRequestCollection()
            };
            foreach (var delete in deletes) request.Requests.Add(delete);
            var response = (writeLease ?? throw Rejected()).Service.Execute(request);
            if (response is not ExecuteTransactionResponse transaction ||
                transaction.Responses is not { Count: 4 } responses || responses.Any(item => item is not DeleteResponse))
                throw Rejected();
        }
        finally
        {
            writeLease?.Dispose();
        }

        // 交易已回應，晚到取消不能讓這輪被誤判成未寫入。只在獨立且有界的驗回期間重新連線。
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var verification = OpenVerified(connector, target, organization, deadline.Token);
        foreach (var delete in deletes)
        {
            var id = delete.Target.Id;
            var query = new QueryExpression(F5PushLiveRecordProof.EntityName)
            {
                ColumnSet = new ColumnSet("new_sendrecordid"),
                Criteria = new FilterExpression(LogicalOperator.Or),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_sendrecordid", ConditionOperator.Equal, id);
            query.Criteria.AddCondition("new_batchkey", ConditionOperator.Equal, batchKeys[id]);
            deadline.Token.ThrowIfCancellationRequested();
            var remaining = verification.Service.RetrieveMultiple(query);
            deadline.Token.ThrowIfCancellationRequested();
            if (remaining is null || remaining.MoreRecords || remaining.Entities.Count != 0) throw Rejected();
        }

        Entity ReadBefore(M1GoodButlerPushOperation operation)
        {
            writeLease ??= OpenVerified(connector, target, organization, ct);
            var query = new QueryExpression(F5PushLiveRecordProof.EntityName)
            {
                ColumnSet = F5PushLiveRecordProof.Columns(),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_batchkey", ConditionOperator.Equal, operation.BatchKey);
            ct.ThrowIfCancellationRequested();
            var rows = writeLease.Service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (rows is null || rows.MoreRecords || rows.Entities.Count != 1 ||
                !batchKeys.TryAdd(rows.Entities[0].Id, operation.BatchKey))
                throw Rejected();
            return rows.Entities[0];
        }
    }

    /// <summary>每次連線都驗核定名稱與實際組織身分，身分未通過就釋放，不能讓呼叫端取得未驗租約。</summary>
    private static OrganizationLease OpenVerified(IOrganizationConnector connector, OrganizationDefinition target,
        Guid organization, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var lease = connector.Connect(target.Name);
        try
        {
            ProductionGuard.VerifyServer(lease.Service, target, ct);
            if (lease.Service.Execute(new WhoAmIRequest()) is not WhoAmIResponse identity || identity.OrganizationId != organization)
                throw Rejected();
            ct.ThrowIfCancellationRequested();
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>錯目標、交易或殘留證據皆回傳固定分類，不顯示範圍資料或原始收據。</summary>
    private static InvalidDataException Rejected() => new("M1 GoodButler cleanup cannot be confirmed.");
}
