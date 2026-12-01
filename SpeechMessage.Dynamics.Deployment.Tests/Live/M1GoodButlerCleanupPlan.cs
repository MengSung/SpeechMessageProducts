/*
檔案整體說明
目的與定位：M1 好管家機器預演和手機階段的發送清理候選；若未啟動手機階段，另有只接受機器回合的回復入口。
主要功能與流程：使用核定組織、同一 Channel、兩個正式租戶及呼叫端明確選定的回合，驗證完整寫前清冊及個別收據。重算事件鍵及批次鍵，核對各不相同的正式記錄與 LINE 收據後，依原證據與新讀回版本建立條件候選；不從缺檔推定階段未開始。
使用邊界與維護：呼叫端提供受保護的證據目錄與已驗證的測試組織，必須持有 M1 的資源鎖，且讀回只能查核該組織的精確批次。缺檔、未知欄位、重複鍵或讀回不同，均不發布任何候選。此檔不執行刪除。
資源與隔離：每次讀取只開一個受限檔案及 JSON 文件，離開即釋放，不保留串流、SDK、憑證或會員。資料候選僅存於本次呼叫，在完整驗證前不交出，取消會停止後續讀取，外層擁有傳輸逾時及清理交易。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只從明確選定的階段及其原收據產生條件刪除候選；不執行資料修改。</summary>
internal static class M1GoodButlerCleanupPlan
{
    /// <summary>
    /// 先確認兩階段四張收據均屬於受控租戶及實際組織，再獨立讀回。全部一致後才回傳候選。
    /// 委派必須由已驗證身分的獨占租約查精確批次，且每批回傳恰一個正式資料列。
    /// </summary>
    internal static DeleteRequest[] Prepare(string artifactRoot, Guid machineRun, Guid phoneRun, Guid organization, string channel,
        Guid firstTenant, Guid secondTenant, Func<M1GoodButlerPushOperation, Entity> readBatch, CancellationToken ct) =>
        PrepareCore(artifactRoot, machineRun, phoneRun, organization, channel, firstTenant, secondTenant, readBatch, ct);

    /// <summary>未開始手機階段時的精確回復，僅讀兩筆機器收據；不能以此宣稱手機發送已清。</summary>
    internal static DeleteRequest[] PrepareMachineOnly(string artifactRoot, Guid machineRun, Guid organization, string channel,
        Guid firstTenant, Guid secondTenant, Func<M1GoodButlerPushOperation, Entity> readBatch, CancellationToken ct) =>
        PrepareCore(artifactRoot, machineRun, null, organization, channel, firstTenant, secondTenant, readBatch, ct);

    /// <summary>驗證所選階段的全部範圍與版本後才交付候選，不允許部分成功。</summary>
    private static DeleteRequest[] PrepareCore(string artifactRoot, Guid machineRun, Guid? phoneRun, Guid organization, string channel,
        Guid firstTenant, Guid secondTenant, Func<M1GoodButlerPushOperation, Entity> readBatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(readBatch);
        ct.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(artifactRoot) || machineRun == Guid.Empty || phoneRun == Guid.Empty ||
            machineRun == phoneRun || organization == Guid.Empty || firstTenant == Guid.Empty || secondTenant == Guid.Empty ||
            firstTenant == secondTenant || channel is not { Length: 10 } || !channel.All(char.IsAsciiDigit))
            throw Rejected();

        var receipts = new List<Receipt>(phoneRun.HasValue ? 4 : 2);
        var ids = new HashSet<Guid>();
        var requestHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var run in phoneRun is Guid phone ? new[] { machineRun, phone } : [machineRun])
        {
            ct.ThrowIfCancellationRequested();
            var runKey = run.ToString("N");
            // 同一核定租戶每階段各有事件鍵，跨階段挪用成功證據必須拒絕。
            var first = ExpectedOperation(run, "b001", firstTenant);
            var second = ExpectedOperation(run, "b002", secondTenant);
            var intent = Read<Intent>(artifactRoot, runKey + ".json");
            if (!MatchesScope(intent.Run, intent.Organization, intent.Product, intent.Channel, run) ||
                intent.Operations is not { Length: 2 } operations || operations[0] != first || operations[1] != second)
                throw Rejected();

            foreach (var expected in operations)
            {
                ct.ThrowIfCancellationRequested();
                var receipt = Read<Receipt>(artifactRoot, runKey + "." + expected.Code + ".accepted.json");
                if (!MatchesScope(receipt.Run, receipt.Organization, receipt.Product, receipt.Channel, run) ||
                    receipt.Operation != expected || receipt.RecordId == Guid.Empty || receipt.HttpStatus != 200 ||
                    receipt.HttpAttempts is < 1 or > 4 ||
                    receipt.RowVersion is not { Length: >= 1 and <= 20 } version ||
                    !long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var serial) || serial <= 0 ||
                    receipt.RequestIdSha256 is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigit) ||
                    !ids.Add(receipt.RecordId) || !requestHashes.Add(hash))
                    throw Rejected();
                receipts.Add(receipt);
            }
        }

        var requests = new DeleteRequest[receipts.Count];
        for (var index = 0; index < receipts.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var receipt = receipts[index];
            var row = readBatch(receipt.Operation);
            ct.ThrowIfCancellationRequested();
            if (row is null || row.RowVersion != receipt.RowVersion) throw Rejected();
            var evidence = new M1GoodButlerSendEvidence(receipt.Operation.TenantId,
                new SendBatchSummary(receipt.RecordId, 1, SendRecordOutcome.Accepted),
                receipt.HttpStatus, receipt.HttpAttempts, receipt.RequestIdSha256, row);
            requests[index] = M1GoodButlerSendProof.CreateDelete(receipt.Run, channel,
                receipt.Operation.Code, receipt.Operation.TenantId, evidence);
        }
        return requests;
        bool MatchesScope(Guid actualRun, Guid actualOrg, string actualProduct, string actualChannel, Guid expectedRun) =>
            actualRun == expectedRun && actualOrg == organization && actualProduct == M1GoodButlerSendProof.Product &&
            actualChannel == channel;

        M1GoodButlerPushOperation ExpectedOperation(Guid run, string code, Guid tenant)
        {
            var correlation = M1GoodButlerSendProof.CorrelationId(run, code);
            return new(code, tenant, correlation, SendBatchKeys.Create(M1GoodButlerSendProof.Product, channel, tenant, correlation, 0));
        }
    }

    /// <summary>開啟單個有界、受控 JSON 證據。缺少、格式錯誤或重複欄位不准被當成部分成功。</summary>
    private static T Read<T>(string directory, string name) where T : class
    {
        var path = Path.Combine(directory, name);
        SchemaDeploymentCli.EnsureNoLinks(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 4096) throw Rejected();
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            return json.RootElement.Deserialize<T>(SchemaFiles.Json) ?? throw Rejected();
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            throw new InvalidDataException("M1 GoodButler cleanup evidence could not be read.", failure);
        }
    }

    /// <summary>固定範圍或版本衝突只發布分類，不回顯原始收據或識別值。</summary>
    private static InvalidDataException Rejected() => new("M1 GoodButler cleanup ownership is unconfirmed.");

    /// <summary>單一寫前清冊，包含經核對的固定組織、產品及該回合的雙租戶鍵。</summary>
    private sealed record Intent(Guid Run, Guid Organization, string Product, string Channel, M1GoodButlerPushOperation[] Operations);

    /// <summary>單一批次已落檔的接受證據，不持有 HTTP、會員或 SDK 資源。</summary>
    private sealed record Receipt(Guid Run, Guid Organization, string Product, string Channel, M1GoodButlerPushOperation Operation,
        Guid RecordId, string RowVersion, int HttpStatus, int HttpAttempts, string RequestIdSha256);
}
