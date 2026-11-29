/*
檔案整體說明
目的與定位：M1 好管家兩個已配置租戶共用正式推播 Gateway 的機器驗收。組合 F12 預檢、寫前清冊與每筆發送的獨立資料讀回。
主要功能與流程：使用核定 Channel 及已核對的單一手機，請共用 Gateway 對 b001、b002 分別送出一則。確認本輪每筆皆新增 HTTP 200 和唯一收據，再以新的 SDK 租約按正式批次鍵讀回。只在雙案皆通過時返回條件清理候選。
使用邊界與維護：外層必須先依計畫持資源鎖，驗證測試組織、手機與 Channel，設定禁止轉址及共享 Cookie 的有界傳輸，並配置只接受同一已核身 bearer 的觀察器。憑據、清冊範圍及核定屬性由可信組合入口提供，不作其他產品回落。
資源與隔離：本檔擁有單回合 HttpClient，借用 caller 的當輪觀察器及產品依賴。每個 SDK 讀回租約由本檔獨立持有並立即釋放，與推播 SDK 分開。沒有背景作業，傳輸或讀回故障保留清冊，取消時停止下一筆，原始收據只在操作記憶體使用，結果僅供 caller 確認及對帳。
*/
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>從預檢、寫前、共用推播到每一筆獨立資料列的 M1 好管家流程。</summary>
internal static class M1GoodButlerGatewayRun
{
    /// <summary>
    /// 以核定測試組織與唯一 Channel 組合共用 Gateway，依序執行雙租戶驗收。
    /// 呼叫端需在方法完成後才關閉觀察器及借用依賴。回傳的候選只代表當次讀回，不執行清理。
    /// </summary>
    internal static async Task<DeleteRequest[]> RunAsync(string evidenceRoot, string tenantArtifactRoot, Guid run,
        OrganizationDefinition target, Guid organization, string channel, string member, IOrganizationConnector connector,
        IChannelCredentialSource credentials, IRecipientMembership membership, ISendRecordStore records,
        BLinePushLiveObservation observation, Action<Exception, string> report, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ct.ThrowIfCancellationRequested();
        if (observation.Snapshot.Attempts != 0) throw Rejected();
        using var http = new HttpClient(observation, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        var gateway = new LinePushGateway(M1GoodButlerSendProof.Product, credentials, new LinePushClient(http),
            membership, records, report);
        return await M1GoodButlerAllocatedRun.RunAsync(evidenceRoot, tenantArtifactRoot, run, target, organization, channel,
            member, connector, SendAsync, ct).ConfigureAwait(false);

        async Task<M1GoodButlerSendEvidence> SendAsync(M1GoodButlerPushOperation operation, CancellationToken cancellationToken)
        {
            var scope = new PushScope(M1GoodButlerSendProof.Product, channel, operation.TenantId, "", null);
            var before = observation.Snapshot.Attempts;
            var result = await gateway.SendAsync(scope, [member], [new TextMessage("三大產品共通層 M1 測試")],
                MessageCategory.Transactional, operation.CorrelationId, cancellationToken).ConfigureAwait(false);
            var after = observation.Snapshot;
            var attempts = after.Attempts - before;
            if (result.RequiresReconciliation || result.RejectedReason != PushRejectedReason.None ||
                result.AcceptedRecipientCount != 1 || result.Batches.Count != 1 ||
                result.Batches[0] is not { Outcome: SendRecordOutcome.Accepted, RecipientCount: 1 } batch ||
                batch.RecordId == Guid.Empty || attempts is < 1 or > 4 || after.Status != (int)HttpStatusCode.OK ||
                after.RequestIds.Count != 1 || !F9ApprovalLiveEvidence.SafeRequestId(after.RequestIds[0]))
                throw Rejected();

            var row = ReadBatch(connector, target, organization, operation.BatchKey, cancellationToken);
            var requestHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(after.RequestIds[0])));
            return new(operation.TenantId, batch, after.Status, attempts, requestHash, row);
        }
    }

    /// <summary>每筆用新租約再次核對實際組織。精確鍵只取至兩筆，以偵測重複或不完整資料，不任選第一列。</summary>
    private static Entity ReadBatch(IOrganizationConnector connector, OrganizationDefinition target,
        Guid organization, string batchKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var lease = connector.Connect(target.Name);
        var service = lease.Service;
        ProductionGuard.VerifyServer(service, target, ct);
        if (service.Execute(new WhoAmIRequest()) is not WhoAmIResponse identity || identity.OrganizationId != organization)
            throw Rejected();

        var query = new QueryExpression(F5PushLiveRecordProof.EntityName)
        {
            ColumnSet = F5PushLiveRecordProof.Columns(),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_batchkey", ConditionOperator.Equal, batchKey);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count != 1) throw Rejected();
        return result.Entities[0];
    }

    /// <summary>固定失敗訊息不回顯手機、收據或組織資料，外層利用原例外及清冊對帳。</summary>
    private static InvalidDataException Rejected() => new("M1 GoodButler delivery or readback evidence is incomplete.");
}
