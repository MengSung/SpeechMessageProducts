/*
檔案整體說明
目的與定位：M1 手機步驟三筆正式發送紀錄的精確回復，不包含租戶、會友、Logo 或其他階段資料。
主要功能與流程：由同輪 F12 清冊重算三個固定事件，檢查寫前意圖、三份終態及唯一正式鍵。讀回當前資料版本吻合後，落不可覆寫的清理意圖，送一次三筆條件刪除。釋放寫入租約，換新唯讀租約逐筆用原主鍵或批次鍵確認不存在。
使用邊界與維護：只允許核定好牧人測試組織。呼叫端持本輪資源鎖並完成手機驗收才可清理；拒絕缺漏、範圍漂移與重入。收據不讀或保存手機識別、本文、HTTP 回應或秘密。
資源與隔離：只有本次擁有的證據檔串流與短命 SDK 租約；讀、交易及確認不重疊。既送交易在獨立期限內確認，後到取消不冒充未送；未知結果保留證據，不重新送出或發出部分成功確認。
驗證：離線案例重播真正產生的合成收據，注入遺失、版本漂移、交易回應不全及同批次替換列，驗三筆 CAS 與零殘留；不代表實機已刪除。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>同輪限定三筆手機推播的清理；所有檔案和服務僅在驗收操作期間使用。</summary>
internal static partial class M1ShepherdPhonePush
{
    /// <summary>拒絕缺字段、未知字段及未核定的收據格式；使用既有 camelCase 證據契約。</summary>
    private static readonly JsonSerializerOptions CleanupJson = new(SchemaFiles.Json)
    {
        RespectRequiredConstructorParameters = true
    };

    /// <summary>
    /// 逐一驗同輪原始收據與正式資料列，使用新獨占服務送一次 CAS 交易；再以另一唯讀服務確認沒有殘留。
    /// 清理意圖一經發布即拒絕再提交，包含逾時、程序中止與回應未知。所有 SDK 租約在返回前確定釋放。
    /// </summary>
    internal static void DeleteRecords(string evidenceRoot, string tenantRoot, Guid run, OrganizationDefinition target,
        Guid organization, IOrganizationConnector connector, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ct.ThrowIfCancellationRequested();
        if (target is not { Name: "goodshepherd20", Kind: "test", Host: "https://goodshepherd20.speechmessage.com.tw" } ||
            run == Guid.Empty || organization == Guid.Empty || !Path.IsPathFullyQualified(evidenceRoot) ||
            !Path.IsPathFullyQualified(tenantRoot))
            throw Rejected();
        string prefix = EvidencePrefix(run);
        string attempt = prefix + "cleanup-intent.json";
        string confirmation = prefix + "cleanup-confirmed.json";
        foreach (var name in new[] { attempt, confirmation })
        {
            string path = Path.Combine(evidenceRoot, name);
            SchemaDeploymentCli.EnsureNoLinks(path);
            if (File.Exists(path) || Directory.Exists(path)) throw Rejected();
        }

        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(tenantRoot, "test-tenants"));
        var first = ReadConfirmed("c001");
        var second = ReadConfirmed("c002");
        if (first == Guid.Empty || second == Guid.Empty || first == second) throw Rejected();
        var operations = MakeOperations(run, first, second);
        var intent = ReadPhoneEvidence<Intent>(evidenceRoot, prefix + "intent.json");
        if (intent.Run != run || intent.Organization != organization || intent.Operations is not { Length: 3 } ||
            !intent.Operations.SequenceEqual(operations))
            throw Rejected();

        var receipts = new Receipt[operations.Length];
        var recordIds = new HashSet<Guid>();
        for (int index = 0; index < operations.Length; index++)
        {
            var operation = operations[index];
            var receipt = ReadPhoneEvidence<Receipt>(evidenceRoot, prefix + operation.Case + ".json");
            bool accepted = operation.Reason == PushRejectedReason.None;
            if (receipt.Run != run || receipt.Organization != organization || receipt.Operation != operation ||
                receipt.Record == Guid.Empty || !recordIds.Add(receipt.Record) ||
                receipt.HttpAttempts != (accepted ? 1 : 0) ||
                (accepted
                    ? receipt.RequestIdSha256 is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigitUpper)
                    : receipt.RequestIdSha256 is not null))
                throw Rejected();
            receipts[index] = receipt;
        }

        var deletes = new OrganizationRequestCollection();
        using (var read = M1ShepherdMachinePush.OpenVerified(connector, target, organization, ct))
        {
            var service = new ReadOnlyOrganizationService(read.Service);
            foreach (var receipt in receipts)
            {
                var candidate = M1ShepherdMachinePush.ReadBatch(service, ToBatchOperation(receipt.Operation), receipt.Record, ct);
                if (candidate.Target.RowVersion != receipt.RowVersion) throw Rejected();
                deletes.Add(candidate);
            }
        }
        var evidence = new
        {
            Run = run,
            Organization = organization,
            Product,
            Channel,
            Records = receipts.Select(receipt => new { receipt.Record, receipt.RowVersion, receipt.Operation.BatchKey }).ToArray()
        };
        var request = new ExecuteTransactionRequest { Requests = deletes, ReturnResponses = true };
        using (var write = M1ShepherdMachinePush.OpenVerified(connector, target, organization, ct))
        {
            ct.ThrowIfCancellationRequested();
            _ = SchemaFiles.WriteNew(evidenceRoot, attempt, evidence);
            ct.ThrowIfCancellationRequested();
            if (write.Service.Execute(request) is not ExecuteTransactionResponse transaction ||
                transaction.Responses is not { Count: 3 } responses || responses.Any(static response => response is not DeleteResponse))
                throw Rejected();
        }

        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
        using (var verify = M1ShepherdMachinePush.OpenVerified(connector, target, organization, deadline.Token))
        {
            var service = new ReadOnlyOrganizationService(verify.Service);
            foreach (var receipt in receipts)
                M1ShepherdMachinePush.RequireAbsent(service, receipt.Record, receipt.Operation.BatchKey, deadline.Token);
        }
        _ = SchemaFiles.WriteNew(evidenceRoot, confirmation, evidence);

        Guid ReadConfirmed(string code)
        {
            var manifest = TestTenantManifest.Load(tenantRoot, target.Name, code);
            if (manifest.Product != Product || manifest.CreationOutcome != TestTenantCreationOutcome.Confirmed)
                throw Rejected();
            return manifest.TenantId;
        }
    }

    /// <summary>單次有界讀取已發布檔案，不跟隨連結，也不回顯格式錯誤中夾帶的證據內容。</summary>
    private static T ReadPhoneEvidence<T>(string root, string name) where T : class
    {
        string path = Path.Combine(root, name);
        SchemaDeploymentCli.EnsureNoLinks(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 4096) throw Rejected();
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            return document.RootElement.Deserialize<T>(CleanupJson) ?? throw Rejected();
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            throw Rejected();
        }
    }
}
