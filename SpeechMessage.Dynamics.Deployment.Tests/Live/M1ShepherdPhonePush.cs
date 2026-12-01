/*
檔案整體說明
目的與定位：M1 手機第二步的好牧人雙租戶驗收。兩個正案與一個隔離反例均經正式 F5 Gateway，不另寫推播路徑。
主要流程：同輪邀請收據及 SDK 確認會員後，以 F7 驗證兩枚不同公開圖示，再保全三筆寫前批次鍵，逐筆發送及唯讀按鍵讀回。
使用邊界與維護：只接受已核定 T01、好牧人測試組織與固定 c001／c002。外層必須核對測試 bearer、持資源鎖及擁有 F5 的資料依賴；本檔不開放廣播。平台接受不等於手機收件。
資源與失敗：兩組獨立短命 HTTP 管線由本輪擁有，在實際發送或故障排空後釋放。每筆 SDK 核對使用獨占短命租約，先釋放再落證據。取消只阻止下一筆，不掩蓋已接受事實。不保留手機 ID、回應原文、憑據或背景工作；未知結果保留原意圖且不重送。
驗證：離線以合成資料核對操作次序、相異品牌、反例零傳輸、重複識別拒絕及失敗即停；實機仍須核對手機觀察與完整清理。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>同輪手機推播的順序及安全收據；只有受信任的測試組合入口可呼叫。</summary>
internal static partial class M1ShepherdPhonePush
{
    private const string Product = F5PushLiveRecordProof.Product;
    private const string Channel = F5PushLiveRecordProof.Channel;

    /// <summary>
    /// 透過同輪已兌換收據取得第二手機，不接受呼叫端指定第二人。組合根在入場前須核對 T01 bearer、三資源鎖
    /// 與已驗證的 D365 設定。只借用本輪資料依賴；本方法擁有並排空 Logo GET 及兩條互不共用狀態的 HTTP 管線。
    /// </summary>
    internal static async Task RunAsync(string evidenceRoot, string tenantRoot, Guid run, OrganizationDefinition target,
        Guid organization, DateTimeOffset now, string firstPhone, PublicAsset firstLogo, PublicAsset secondLogo,
        IOrganizationConnector connector, IChannelCredentialSource credentials, IRecipientMembership membership,
        ISendRecordStore records, string approvedTestBearer, Action<Exception, string> report, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(firstLogo);
        ArgumentNullException.ThrowIfNull(secondLogo);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(membership);
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(report);
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(approvedTestBearer)) throw Rejected();
        var scope = M1ShepherdPhoneEnrollment.ReadFromReceipt(evidenceRoot, tenantRoot, target, run, organization,
            now, firstPhone, connector, ct);
        _ = F7PublicLogoProbe.RequirePublishedPath(firstLogo, scope.FirstTenant);
        _ = F7PublicLogoProbe.RequirePublishedPath(secondLogo, scope.SecondTenant);
        using var publicImages = F7PublicLogoProbe.CreateClient();
        var firstWire = CreateWire(approvedTestBearer);
        using var firstHttp = new HttpClient(new F7LogoPushBodyProof(firstWire, firstLogo.Url)) { Timeout = Timeout.InfiniteTimeSpan };
        var secondWire = CreateWire(approvedTestBearer);
        using var secondHttp = new HttpClient(new F7LogoPushBodyProof(secondWire, secondLogo.Url)) { Timeout = Timeout.InfiniteTimeSpan };
        var firstGateway = new LinePushGateway(Product, credentials, new LinePushClient(firstHttp), membership, records, report);
        var secondGateway = new LinePushGateway(Product, credentials, new LinePushClient(secondHttp), membership, records, report);
        await RunVerifiedAsync(evidenceRoot, run, organization, scope, firstPhone, firstLogo, secondLogo,
            (logo, tenant, token) => F7PublicLogoProbe.VerifyAsync(publicImages, logo, tenant, token), SendAsync, ReadBack, ct)
            .ConfigureAwait(false);

        async Task<Delivery> SendAsync(Operation operation, string recipient, PublicAsset _, CancellationToken token)
        {
            var first = operation.Tenant == scope.FirstTenant;
            var (gateway, wire) = first ? (firstGateway, firstWire) : (secondGateway, secondWire);
            var before = wire.Snapshot.Attempts;
            var label = first ? "【測試甲教會】" : "【測試乙教會】";
            var sent = await gateway.SendAsync(new PushScope(Product, Channel, operation.Tenant, "", null),
                [recipient], [new TextMessage(label + "三大產品共通層 M1 測試")], MessageCategory.Transactional,
                operation.Correlation, token).ConfigureAwait(false);
            var after = wire.Snapshot;
            return new(sent.AcceptedRecipientCount, sent.RequiresReconciliation, sent.RejectedReason,
                sent.Batches, after.Attempts - before, after.Status, after.RequestIds);
        }

        string ReadBack(Operation operation, Guid record, CancellationToken token)
        {
            using var lease = M1ShepherdMachinePush.OpenVerified(connector, target, organization, token);
            var request = M1ShepherdMachinePush.ReadBatch(new ReadOnlyOrganizationService(lease.Service),
                ToBatchOperation(operation), record, token);
            return request.Target.RowVersion;
        }
    }

    /// <summary>
    /// 固定三筆先後關係；只供已驗證範圍的組合根與合成測試。單次只持三個操作及正式主鍵，
    /// 未知結果保留寫前證據並中止，不能回頭重送或將跨租戶反例當可接受。
    /// </summary>
    internal static async Task RunVerifiedAsync(string evidenceRoot, Guid run, Guid organization,
        M1ShepherdPhoneEnrollment.Scope scope, string firstPhone, PublicAsset firstLogo, PublicAsset secondLogo,
        Func<PublicAsset, Guid, CancellationToken, Task> verifyLogo,
        Func<Operation, string, PublicAsset, CancellationToken, Task<Delivery>> send,
        Func<Operation, Guid, CancellationToken, string> readRecord, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(firstLogo);
        ArgumentNullException.ThrowIfNull(secondLogo);
        ArgumentNullException.ThrowIfNull(verifyLogo);
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(readRecord);
        ct.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(evidenceRoot) || run == Guid.Empty || organization == Guid.Empty ||
            scope.FirstTenant == Guid.Empty || scope.SecondTenant == Guid.Empty || scope.FirstTenant == scope.SecondTenant ||
            !IsRecipient(firstPhone) || !IsRecipient(scope.SecondRecipient) || firstPhone == scope.SecondRecipient ||
            string.Equals(firstLogo.Sha256, secondLogo.Sha256, StringComparison.Ordinal))
            throw Rejected();
        _ = F7PublicLogoProbe.RequirePublishedPath(firstLogo, scope.FirstTenant);
        _ = F7PublicLogoProbe.RequirePublishedPath(secondLogo, scope.SecondTenant);

        var prefix = EvidencePrefix(run);
        var operations = MakeOperations(run, scope.FirstTenant, scope.SecondTenant);
        RequireUnused(prefix + "intent.json");
        foreach (var operation in operations) RequireUnused(prefix + operation.Case + ".json");
        await verifyLogo(firstLogo, scope.FirstTenant, ct).ConfigureAwait(false);
        await verifyLogo(secondLogo, scope.SecondTenant, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        _ = SchemaFiles.WriteNew(evidenceRoot, prefix + "intent.json", new Intent(run, organization, operations));

        var records = new HashSet<Guid>();
        await ExecuteAsync(operations[0], firstPhone, firstLogo).ConfigureAwait(false);
        await ExecuteAsync(operations[1], scope.SecondRecipient, secondLogo).ConfigureAwait(false);
        await ExecuteAsync(operations[2], scope.SecondRecipient, firstLogo).ConfigureAwait(false);

        void RequireUnused(string name)
        {
            var path = Path.Combine(evidenceRoot, name);
            SchemaDeploymentCli.EnsureNoLinks(path);
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException("M1 phone push evidence already exists.");
        }

        async Task ExecuteAsync(Operation operation, string recipient, PublicAsset logo)
        {
            ct.ThrowIfCancellationRequested();
            var result = await send(operation, recipient, logo, ct).ConfigureAwait(false);
            Guid record;
            string? requestHash = null;
            if (operation.Reason == PushRejectedReason.None)
            {
                var proof = F9ApprovalLiveEvidence.RequireDelivery(result.Accepted, result.Reconcile, result.Reason, result.Batches,
                    result.Attempts, result.Status, result.RequestIds);
                record = proof.RecordId;
                requestHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(proof.RequestId)));
            }
            else if (result.Reason != operation.Reason || !F7PublicLogoFailurePolicy.TryGetRejectedRecord(result.Accepted,
                result.Reconcile, result.Reason, result.Batches, result.Attempts, out record))
                throw Rejected();
            if (!records.Add(record)) throw Rejected();

            // 已確認的當次結果即使稍後取消，仍用獨立有界租約保全；取消只擋下一筆。
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var version = readRecord(operation, record, deadline.Token);
            if (version is not { Length: >= 1 and <= 20 } || version[0] == '0' ||
                !ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var serial) || serial == 0)
                throw Rejected();
            _ = SchemaFiles.WriteNew(evidenceRoot, prefix + operation.Case + ".json",
                new Receipt(run, organization, operation, record, version, result.Attempts, requestHash));
        }
    }

    /// <summary>推播與清理只使用同一套固定事件鍵，避免以檔案內容或來自手機的值設定刪除目標。</summary>
    private static Operation[] MakeOperations(Guid run, Guid first, Guid second) =>
    [
        MakeOperation(run, first, "c001", PushRejectedReason.None),
        MakeOperation(run, second, "c002", PushRejectedReason.None),
        MakeOperation(run, first, "cross-c002", PushRejectedReason.ForeignRecipient)
    ];

    /// <summary>將手機步驟的固定操作交給已建立的資料列驗證；不重算或改寫原批次鍵。</summary>
    private static M1ShepherdMachinePush.Operation ToBatchOperation(Operation operation) =>
        new(operation.Tenant, operation.Correlation, operation.BatchKey,
            operation.Reason == PushRejectedReason.None ? 0 : -1, operation.Reason);

    /// <summary>同輪證據的固定檔名前綴，與機器預演使用不同命名空間。</summary>
    private static string EvidencePrefix(Guid run) => run.ToString("N") + ".phone-push-";

    /// <summary>只借核定 T01 的單一路徑，不使用 Cookie、轉址或共用認證連線；由當輪 HttpClient 釋放。</summary>
    private static BLinePushLiveObservation CreateWire(string bearer) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, Credentials = null, MaxConnectionsPerServer = 1,
        ConnectTimeout = TimeSpan.FromSeconds(5), MaxResponseHeadersLength = 16
    }, bearer);

    /// <summary>使用本輪 GUID 與固定業務案例生成批次鍵；不使用會友 ID、品牌或可重送的 caller 值。</summary>
    private static Operation MakeOperation(Guid run, Guid tenant, string name, PushRejectedReason reason)
    {
        var correlation = "m1-phone-" + run.ToString("N") + "-" + name;
        return new(tenant, name, correlation, SendBatchKeys.Create(Product, Channel, tenant, correlation,
            reason == PushRejectedReason.None ? 0 : -1), reason);
    }

    /// <summary>同輪短暫驗證手機識別形狀，診斷與收據均不包含原值。</summary>
    private static bool IsRecipient(string? name) =>
        name is { Length: 33 } && name[0] == 'U' && name.Skip(1).All(char.IsAsciiHexDigitLower);

    /// <summary>固定分類，不輸出手機、原回應或資料列內容。</summary>
    private static InvalidDataException Rejected() => new("M1 Shepherd phone push evidence is incomplete.");

    /// <summary>發送前的範圍與批次鍵，不持有手機身分或 SDK 設定。</summary>
    internal sealed record Operation(Guid Tenant, string Case, string Correlation, string BatchKey, PushRejectedReason Reason);

    /// <summary>只供當筆判定的摘要；原始 HTTP 收據僅在記憶體，禁止序列化落檔。</summary>
    internal sealed record Delivery(int Accepted, bool Reconcile, PushRejectedReason Reason,
        IReadOnlyList<SendBatchSummary> Batches, int Attempts, int Status, IReadOnlyList<string> RequestIds);

    /// <summary>首寫前持久保存的三個事件資料，不含收件人或憑證。</summary>
    private sealed record Intent(Guid Run, Guid Organization, Operation[] Operations);

    /// <summary>獨立讀回的正式終態及條件清理所需版本，不表示使用者已看到訊息。</summary>
    private sealed record Receipt(Guid Run, Guid Organization, Operation Operation, Guid Record,
        string RowVersion, int HttpAttempts, string? RequestIdSha256);
}
