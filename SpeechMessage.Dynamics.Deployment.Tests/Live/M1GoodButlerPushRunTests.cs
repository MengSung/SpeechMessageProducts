/*
檔案整體說明
目的與定位：驗證 M1 好管家同一 Channel 的兩個租戶能依序發送，並在第一次外部寫入前留下可獨立對帳的批次清冊。
主要功能與流程：以兩組合成正式 ID、已接受的 SDK 資料列與故障注入，查驗寫前檔案、逐筆確認收據、程序中斷後的證據保全，以及正式讀回的條件清理候選。
使用邊界與維護：只使用測試擁有的獨立 Temp 子目錄，無 SDK 或 LINE 連線，合成委派不持有外部資源。測試結束時清除已知檔及空目錄。
驗證方式：檔案無法保全時委派次數為零，第一筆結果不明時第二筆沒有開始，且兩案成功才發布兩筆條件刪除候選。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護 M1 寫前雙租戶清冊、未知結果停止與清理候選發布的離線契約。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1GoodButlerPushRunTests
{
    private const string Channel = "1999999999";

    /// <summary>兩次送出都先讀到同一已關閉清冊，正式租戶、事件與發送主鍵各自明確。</summary>
    [Fact]
    public async Task TwoAcceptedBatches_ReadBothIntentsBeforeSending()
    {
        using var sample = new RunSample();
        var tenants = new List<Guid>();
        var candidates = await sample.ExecuteAsync((operation, _) =>
        {
            using var file = new FileStream(sample.IntentPath, FileMode.Open, FileAccess.Read, FileShare.None);
            using var journal = JsonDocument.Parse(file);
            Assert.Equal(sample.Run, journal.RootElement.GetProperty("run").GetGuid());
            Assert.Equal(sample.Organization, journal.RootElement.GetProperty("organization").GetGuid());
            Assert.Equal("GoodButler", journal.RootElement.GetProperty("product").GetString());
            Assert.Equal(Channel, journal.RootElement.GetProperty("channel").GetString());
            var saved = journal.RootElement.GetProperty("operations").EnumerateArray().ToArray();
            Assert.Equal(2, saved.Length);
            Assert.Equal(sample.First, saved[0].GetProperty("tenantId").GetGuid());
            Assert.Equal(sample.Second, saved[1].GetProperty("tenantId").GetGuid());
            var entry = Assert.Single(saved, value => value.GetProperty("code").GetString() == operation.Code);
            Assert.Equal(operation.BatchKey, entry.GetProperty("batchKey").GetString());
            Assert.Equal(operation.CorrelationId, entry.GetProperty("correlationId").GetString());
            if (operation.Code == "b002")
            {
                using var accepted = JsonDocument.Parse(File.ReadAllText(sample.ReceiptPath("b001")));
                Assert.Equal(sample.Run, accepted.RootElement.GetProperty("run").GetGuid());
                Assert.Equal(sample.Organization, accepted.RootElement.GetProperty("organization").GetGuid());
                Assert.Equal(Channel, accepted.RootElement.GetProperty("channel").GetString());
                Assert.Equal(saved[0].GetProperty("batchKey").GetString(),
                    accepted.RootElement.GetProperty("operation").GetProperty("batchKey").GetString());
                Assert.Equal(200, accepted.RootElement.GetProperty("httpStatus").GetInt32());
                Assert.Equal(sample.FirstRecord, accepted.RootElement.GetProperty("recordId").GetGuid());
                Assert.Equal("101", accepted.RootElement.GetProperty("rowVersion").GetString());
                Assert.Equal(64, accepted.RootElement.GetProperty("requestIdSha256").GetString()!.Length);
            }
            tenants.Add(operation.TenantId);
            return Task.FromResult(sample.Accepted(operation));
        });

        Assert.Equal(new[] { sample.First, sample.Second }, tenants);
        Assert.Equal(new[] { sample.FirstRecord, sample.SecondRecord }, candidates.Select(candidate => candidate.Target.Id));
        Assert.All(candidates, candidate => Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, candidate.ConcurrencyBehavior));
        using var second = JsonDocument.Parse(await File.ReadAllTextAsync(sample.ReceiptPath("b002")));
        Assert.Equal(sample.SecondRecord, second.RootElement.GetProperty("recordId").GetGuid());
    }

    /// <summary>第一筆回了沒有確認的 HTTP 終態時，寫前檔案保持且 b002 不得動作。</summary>
    [Fact]
    public async Task FirstUnconfirmedBatch_RetainsIntentsWithoutStartingSecond()
    {
        using var sample = new RunSample();
        var codes = new List<string>();
        await Assert.ThrowsAsync<InvalidDataException>(() => sample.ExecuteAsync((operation, _) =>
        {
            codes.Add(operation.Code);
            return Task.FromResult(sample.Accepted(operation) with { HttpStatus = 202 });
        }));

        Assert.Equal("b001", Assert.Single(codes));
        Assert.Contains("b002", await File.ReadAllTextAsync(sample.IntentPath), StringComparison.Ordinal);
    }

    /// <summary>第二筆送出後故障時保留兩個原鍵。同回合檔案已存在時不得覆蓋或再次發送。</summary>
    [Fact]
    public async Task SecondTransportFailure_LeavesIntentsAndPreventsBlindRerun()
    {
        using var sample = new RunSample();
        var transportFault = new IOException("Synthetic uncertain response.");
        var result = await Assert.ThrowsAsync<IOException>(() => sample.ExecuteAsync((operation, _) =>
            operation.Code == "b001" ? Task.FromResult(sample.Accepted(operation)) : Task.FromException<M1GoodButlerSendEvidence>(transportFault)));
        Assert.Same(transportFault, result);
        Assert.True(File.Exists(sample.ReceiptPath("b001")));
        Assert.False(File.Exists(sample.ReceiptPath("b002")));
        var original = await File.ReadAllBytesAsync(sample.IntentPath);

        await Assert.ThrowsAnyAsync<IOException>(() => sample.ExecuteAsync((_, _) =>
            throw new InvalidOperationException("The gateway must not be called after a journal collision.")));

        Assert.Equal(original, await File.ReadAllBytesAsync(sample.IntentPath));
    }

    /// <summary>第一筆證據即使樣式完整，只要對應其他正式租戶就不得繼續。</summary>
    [Fact]
    public async Task ForeignFirstTenant_StopsBeforeSecondWithoutRebindingTheJournal()
    {
        using var sample = new RunSample();
        var codes = new List<string>();
        var foreign = Guid.NewGuid();

        await Assert.ThrowsAsync<InvalidDataException>(() => sample.ExecuteAsync((operation, _) =>
        {
            codes.Add(operation.Code);
            return Task.FromResult(sample.Accepted(operation with { TenantId = foreign }));
        }));

        Assert.Equal("b001", Assert.Single(codes));
        using var journal = JsonDocument.Parse(await File.ReadAllTextAsync(sample.IntentPath));
        Assert.Equal(sample.First, journal.RootElement.GetProperty("operations")[0].GetProperty("tenantId").GetGuid());
    }

    /// <summary>取消發生在第一筆正式結果之後時，保留寫前鍵且 b002 不會開始。</summary>
    [Fact]
    public async Task CancellationAfterFirstReadback_LeavesJournalWithoutStartingSecond()
    {
        using var sample = new RunSample();
        using var cancellation = new CancellationTokenSource();
        var codes = new List<string>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sample.ExecuteAsync((operation, _) =>
        {
            codes.Add(operation.Code);
            cancellation.Cancel();
            return Task.FromResult(sample.Accepted(operation));
        }, cancellation.Token));

        Assert.Equal("b001", Assert.Single(codes));
        Assert.True(File.Exists(sample.IntentPath));
        Assert.True(File.Exists(sample.ReceiptPath("b001")));
        Assert.False(File.Exists(sample.ReceiptPath("b002")));
    }

    /// <summary>殘留的確認檔可能是上一個中斷回合的證據，必須在任何送出前拒絕使用相同回合鍵。</summary>
    [Fact]
    public async Task ExistingConfirmationWithoutIntent_PreventsAnySend()
    {
        using var sample = new RunSample();
        var prior = sample.ReceiptPath("b002");
        await File.WriteAllTextAsync(prior, "previous evidence");

        await Assert.ThrowsAnyAsync<IOException>(() => sample.ExecuteAsync((_, _) =>
            throw new InvalidOperationException("No send may start when a confirmation already exists.")));

        Assert.False(File.Exists(sample.IntentPath));
        Assert.Equal("previous evidence", await File.ReadAllTextAsync(prior));
    }
    /// <summary>擁有唯一 Temp 子目錄。合成的 SDK 列在回傳後只由本次驗收使用。</summary>
    private sealed class RunSample : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("speechmessage-m1-");
        /// <summary>用於建檔與批次對應的唯一驗收回合。</summary>
        internal Guid Run { get; } = Guid.NewGuid();
        /// <summary>作為這一批存取來源的合成正式組織身分。</summary>
        internal Guid Organization { get; } = Guid.NewGuid();
        /// <summary>對應 b001 的合成正式租戶主鍵。</summary>
        internal Guid First { get; } = Guid.NewGuid();
        /// <summary>對應 b002 的合成正式租戶主鍵。</summary>
        internal Guid Second { get; } = Guid.NewGuid();
        /// <summary>以正式身分保護 b001 的清理證據。</summary>
        internal Guid FirstRecord { get; } = Guid.NewGuid();
        /// <summary>以正式身分保護 b002 的清理證據。</summary>
        internal Guid SecondRecord { get; } = Guid.NewGuid();

        /// <summary>本案例約定的寫前檔案，直接讀回確認檔案內容與釋放時點。</summary>
        internal string IntentPath => Path.Combine(root.FullName, Run.ToString("N") + ".json");

        /// <summary>此回合每個測試租戶已確認的獨立證據路徑。</summary>
        internal string ReceiptPath(string code) => Path.Combine(root.FullName, Run.ToString("N") + "." + code + ".accepted.json");

        /// <summary>用真實清冊寫入與結果守門，只以合成委派代替遠端操作。</summary>
        internal Task<DeleteRequest[]> ExecuteAsync(
            Func<M1GoodButlerPushOperation, CancellationToken, Task<M1GoodButlerSendEvidence>> send, CancellationToken ct = default) =>
            M1GoodButlerPushRun.RunAsync(root.FullName, Run, Organization, Channel, First, Second, send, ct);

        /// <summary>建合成已讀回的正式列，批次鍵用共用演算法獨立產生。</summary>
        internal M1GoodButlerSendEvidence Accepted(M1GoodButlerPushOperation operation)
        {
            var isFirst = operation.TenantId == First;
            var record = isFirst ? FirstRecord : SecondRecord;
            var row = new Entity("new_sendrecord", record)
            {
                RowVersion = isFirst ? "101" : "102",
                ["new_sendrecordid"] = record,
                ["new_tenant"] = new EntityReference("account", operation.TenantId),
                ["new_product"] = "GoodButler",
                ["new_channelkey"] = Channel,
                ["new_correlationid"] = operation.CorrelationId,
                ["new_batchkey"] = SendBatchKeys.Create("GoodButler", Channel, operation.TenantId, operation.CorrelationId, 0),
                ["new_batchindex"] = 0,
                ["new_batchcount"] = 1,
                ["new_recipientcount"] = 1,
                ["new_messagecount"] = 1,
                ["new_category"] = new OptionSetValue((int)MessageCategory.Transactional),
                ["new_result"] = new OptionSetValue((int)SendRecordOutcome.Accepted),
                ["new_attempts"] = 1
            };
            return new(operation.TenantId, new(record, 1, SendRecordOutcome.Accepted), 200, 1,
                new string(isFirst ? 'A' : 'B', 64), row);
        }

        /// <summary>釋放本案例已知檔案及空目錄。意外新增的檔案會讓測試失敗。</summary>
        public void Dispose()
        {
            File.Delete(IntentPath);
            File.Delete(ReceiptPath("b001"));
            File.Delete(ReceiptPath("b002"));
            root.Delete();
        }
    }
}
