/*
檔案整體說明
目的與定位：M1 好管家機器預演的雙租戶發送編排。從已完成身分及前置檢查的呼叫端取得兩個正式租戶，先保存可獨立讀回的批次鍵。
主要功能與流程：固定 b001 和 b002 各產生一個事件鍵，以共用證據 writer 原子發布寫前清冊。逐筆委派正式 Gateway 與獨立讀回後，先以不覆寫方式發布個別收據，再進行下一筆。雙案成功才回傳條件清理候選。
使用邊界與維護：呼叫端須先驗證 construction、指定 Channel、F12 配發和獨立會友、測試站前置、路徑存取權及鎖，並提供限制於該輪的送出和讀回委派。本檔不建立 SDK 或 HTTP 連線，不執行刪除，也不為原回合提供盲目重送入口。
資源與隔離：檔案由運行中的方法獨佔寫入，每輪至多一份雙租戶清冊及兩份固定形狀收據，只保留正式 ID、批次鍵、讀回版本與去識別收據。檔案在委派前釋放，留給這輪維護者保全及追蹤。資料列及收據摘要只借用至本次回合，委派順序執行，取消或例外保留原清冊，呼叫端負責底層連線排空。
*/
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>供 M1 外部送出與獨立資料列讀回共用的當輪純值。</summary>
/// <param name="Code">固定 b001 或 b002。</param>
/// <param name="TenantId">已確認的正式租戶主鍵。</param>
/// <param name="CorrelationId">本輪固定事件鍵。</param>
/// <param name="BatchKey">對應唯一發送資料列的鍵。</param>
internal sealed record M1GoodButlerPushOperation(string Code, Guid TenantId, string CorrelationId, string BatchKey);

/// <summary>好管家雙租戶機器預演的寫前與讀回驗收。</summary>
internal static class M1GoodButlerPushRun
{
    /// <summary>
    /// 只使用呼叫端已驗定的固定證據根和伺服器身分。首案通過完整讀回並保存收據才開始第二案。
    /// 返回的刪除候選綁定當次版本，較後操作或未知結果必須按清冊重新獨立讀回。
    /// </summary>
    internal static async Task<DeleteRequest[]> RunAsync(string artifactRoot, Guid run, Guid organization, string channel,
        Guid firstTenant, Guid secondTenant,
        Func<M1GoodButlerPushOperation, CancellationToken, Task<M1GoodButlerSendEvidence>> sendAndReadback,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sendAndReadback);
        ct.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(artifactRoot) || organization == Guid.Empty || run == Guid.Empty ||
            firstTenant == Guid.Empty || secondTenant == Guid.Empty || firstTenant == secondTenant ||
            channel is not { Length: 10 } || !channel.All(char.IsAsciiDigit))
            throw new InvalidDataException("M1 GoodButler run scope is unconfirmed.");

        var firstOperation = CreateOperation(run, channel, "b001", firstTenant);
        var secondOperation = CreateOperation(run, channel, "b002", secondTenant);
        var runKey = run.ToString("N");
        var intentName = runKey + ".json";
        var firstReceipt = runKey + ".b001.accepted.json";
        var secondReceipt = runKey + ".b002.accepted.json";
        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(artifactRoot, intentName));
        RequireUnusedReceipt(artifactRoot, firstReceipt);
        RequireUnusedReceipt(artifactRoot, secondReceipt);
        ct.ThrowIfCancellationRequested();
        _ = SchemaFiles.WriteNew(artifactRoot, intentName, new
        {
            Run = run,
            Organization = organization,
            M1GoodButlerSendProof.Product,
            Channel = channel,
            Operations = new[] { firstOperation, secondOperation }
        });

        ct.ThrowIfCancellationRequested();
        var first = await sendAndReadback(firstOperation, ct).ConfigureAwait(false);
        var firstDelete = M1GoodButlerSendProof.CreateDelete(run, channel, firstOperation.Code, firstOperation.TenantId, first);
        SaveReceipt(firstReceipt, firstOperation, first, firstDelete);
        ct.ThrowIfCancellationRequested();
        var second = await sendAndReadback(secondOperation, ct).ConfigureAwait(false);
        var secondDelete = M1GoodButlerSendProof.CreateDelete(run, channel, secondOperation.Code, secondOperation.TenantId, second);
        M1GoodButlerSendProof.RequireDistinct(first, second);
        SaveReceipt(secondReceipt, secondOperation, second, secondDelete);
        return [firstDelete, secondDelete];

        void SaveReceipt(string name, M1GoodButlerPushOperation operation, M1GoodButlerSendEvidence evidence, DeleteRequest record)
        {
            // 已驗證的發送不能因稍晚取消而失去證據。此處只保存當次純值，成功後才檢查能否做下一筆。
            SchemaDeploymentCli.EnsureNoLinks(Path.Combine(artifactRoot, name));
            _ = SchemaFiles.WriteNew(artifactRoot, name, new
            {
                Run = run,
                Organization = organization,
                M1GoodButlerSendProof.Product,
                Channel = channel,
                Operation = operation,
                RecordId = record.Target.Id,
                RowVersion = record.Target.RowVersion,
                evidence.HttpStatus,
                evidence.HttpAttempts,
                RequestIdSha256 = evidence.RequestIdHash
            });
        }
    }

    /// <summary>既有確認證據代表該回合可能已送出，任何同名項目都須先對帳。讀取權限失敗不得判成查無。</summary>
    private static void RequireUnusedReceipt(string artifactRoot, string name)
    {
        var path = Path.Combine(artifactRoot, name);
        SchemaDeploymentCli.EnsureNoLinks(path);
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw new IOException("M1 GoodButler confirmation already exists.");
    }
    /// <summary>綁定已確認的租戶與固定事件，與真 Gateway 的批次鍵演算法一致。</summary>
    private static M1GoodButlerPushOperation CreateOperation(Guid run, string channel, string code, Guid tenant)
    {
        var correlation = M1GoodButlerSendProof.CorrelationId(run, code);
        var batch = SendBatchKeys.Create(M1GoodButlerSendProof.Product, channel, tenant, correlation, 0);
        return new(code, tenant, correlation, batch);
    }
}
