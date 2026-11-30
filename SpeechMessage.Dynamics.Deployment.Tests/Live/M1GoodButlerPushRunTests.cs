/*
檔案整體說明
目的與定位：驗證 M1 好管家同一 Channel 的兩個租戶能依序發送，並在第一次外部寫入前留下可獨立對帳的批次清冊。
主要功能與流程：以兩組合成正式 ID、已接受的 SDK 資料列與故障注入，查驗寫前檔案、逐筆確認收據、程序中斷後的證據保全，以及兩階段的精確條件清理交易與獨立租約驗回。
使用邊界與維護：只使用測試擁有的獨立 Temp 子目錄，無 SDK 或 LINE 連線，合成委派不持有外部資源。測試結束時清除已知檔及空目錄。
驗證方式：檔案無法保全時委派次數為零，第一筆結果不明時第二筆沒有開始，且兩案成功才發布兩筆條件刪除候選。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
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
    /// <summary>兩階段四筆都精確讀回後才發布，兩個同名租戶各自的正式資料列仍獨立。</summary>
    [Fact]
    public async Task MachineAndPhoneReceipts_ProduceFourFreshVersionedDeletes()
    {
        using var sample = new RunSample();
        var rows = await sample.SeedBothPhasesAsync();
        var seen = new List<string>();
        var requests = sample.Prepare(operation =>
        {
            seen.Add(operation.BatchKey);
            return rows[operation.BatchKey];
        });

        Assert.Equal(4, seen.Count);
        Assert.Equal(rows.Values.Select(row => row.Id).Order().ToArray(), requests.Select(request => request.Target.Id).Order().ToArray());
        Assert.All(requests, request => Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior));
        Assert.All(requests, request => Assert.Equal(rows.Values.Single(row => row.Id == request.Target.Id).RowVersion,
            request.Target.RowVersion));
    }

    /// <summary>只交付機器回合時，兩筆版本必須各自吻合；沒有手機收據也要能以新租約完成機器紀錄的回復。</summary>
    [Fact]
    public async Task MachineOnlyCleanup_DoesNotRequirePhoneEvidence()
    {
        using var sample = new RunSample();
        var rows = await sample.SeedBothPhasesAsync(includePhone: false);
        var sdk = new CleanupSdk(sample.Organization, rows, "");

        sample.ExecuteMachineCleanup(sdk);

        Assert.Equal(1, sdk.Transactions);
        Assert.Equal(2, sdk.Opened);
        Assert.Equal(2, sdk.Disposed);
        Assert.Equal(2, sdk.ReadbackQueries);
        Assert.Empty(rows);
        Assert.True(File.Exists(sample.ReceiptPath("b001")));
        Assert.False(File.Exists(sample.ReceiptPath("b001", sample.PhoneRun)));
        Assert.Single(Directory.GetFiles(sample.Root, "*.butler-cleanup-confirmed.json"));
        Assert.Throws<InvalidDataException>(() => sample.ExecuteMachineCleanup(sdk));
        Assert.Equal(1, sdk.Transactions);
    }

    /// <summary>已提交但應答不完整時保留原批次及版本，不得把重入當作另一筆清理交易。</summary>
    [Fact]
    public async Task MachineOnlyCleanup_UncertainTransactionRetainsIntentAndRefusesRepeat()
    {
        using var sample = new RunSample();
        var rows = await sample.SeedBothPhasesAsync(includePhone: false);
        var sdk = new CleanupSdk(sample.Organization, rows, "incomplete-response", () =>
        {
            var intent = Assert.Single(Directory.GetFiles(sample.Root, "*.butler-cleanup-intent.json"));
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(intent));
            var candidates = json.RootElement.GetProperty("records").EnumerateArray().ToArray();
            Assert.Equal(2, candidates.Length);
            Assert.All(candidates, record =>
            {
                Assert.NotEqual(Guid.Empty, record.GetProperty("id").GetGuid());
                Assert.NotEmpty(record.GetProperty("rowVersion").GetString()!);
                Assert.NotEmpty(record.GetProperty("batchKey").GetString()!);
            });
        });

        Assert.Throws<InvalidDataException>(() => sample.ExecuteMachineCleanup(sdk));
        Assert.Throws<InvalidDataException>(() => sample.ExecuteMachineCleanup(sdk));
        Assert.Equal(1, sdk.Transactions);
        Assert.Equal(1, sdk.Opened);
        Assert.Equal(sdk.Opened, sdk.Disposed);
        Assert.Empty(Directory.GetFiles(sample.Root, "*.butler-cleanup-confirmed.json"));
    }

    /// <summary>拒絕異動的版本、重複 JSON 欄位、缺少收據或跨階段替換。先完整檢核檔案，再允許讀回資料。</summary>
    [Theory]
    [InlineData("row-version", 1)]
    [InlineData("duplicate-property", 0)]
    [InlineData("cross-phase", 0)]
    [InlineData("duplicate-stable-id", 0)]
    [InlineData("missing-receipt", 0)]
    public async Task CleanupRequiresExactEvidenceAndAllVersions(string fault, int expectedReads)
    {
        using var sample = new RunSample();
        var rows = await sample.SeedBothPhasesAsync();
        var target = sample.ReceiptPath("b002", sample.PhoneRun);
        switch (fault)
        {
            case "row-version":
                rows.Values.First().RowVersion = "333";
                break;
            case "duplicate-property":
                var text = await File.ReadAllTextAsync(target);
                await File.WriteAllTextAsync(target, text.Insert(text.IndexOf('{', StringComparison.Ordinal) + 1, "\"httpStatus\":200,"));
                break;
            case "cross-phase":
                File.Copy(sample.ReceiptPath("b002"), target, overwrite: true);
                break;
            case "duplicate-stable-id":
                var payload = JsonNode.Parse(await File.ReadAllTextAsync(target))!;
                payload["recordId"] = rows.Values.First().Id;
                await File.WriteAllTextAsync(target, payload.ToJsonString());
                break;
            case "missing-receipt":
                File.Delete(target);
                break;
        }

        var reads = 0;
        Assert.Throws<InvalidDataException>(() => sample.Prepare(operation =>
        {
            reads++;
            return rows[operation.BatchKey];
        }));

        Assert.Equal(expectedReads, reads);
    }
    /// <summary>四筆只送一次交易。交易已確認後，即使原 token 被取消，仍用新租約驗回四個精確範圍。</summary>
    [Fact]
    public async Task FourConfirmedDeletesUseOneTransactionAndAnIndependentReadback()
    {
        using var sample = new RunSample();
        using var cancellation = new CancellationTokenSource();
        var rows = await sample.SeedBothPhasesAsync();
        var sdk = new CleanupSdk(sample.Organization, rows, "", cancellation.Cancel);

        sample.ExecuteCleanup(sdk, ct: cancellation.Token);

        Assert.Equal(1, sdk.Transactions);
        Assert.Equal(2, sdk.Opened);
        Assert.Equal(2, sdk.Disposed);
        Assert.Equal(4, sdk.ReadbackQueries);
        Assert.Empty(rows);
        Assert.True(File.Exists(sample.ReceiptPath("b001")));
    }

    /// <summary>缺少收據、錯組織、版本異動、交易應答不完整或有殘留時，拒絕回報清理完成。</summary>
    [Theory]
    [InlineData("missing", 0, 0, 0)]
    [InlineData("wrong-target", 0, 0, 0)]
    [InlineData("wrong-organization", 1, 0, 0)]
    [InlineData("version-drift", 1, 0, 0)]
    [InlineData("incomplete-response", 1, 1, 0)]
    [InlineData("lingering-id", 2, 1, 1)]
    public async Task CleanupStopsWithoutRetryWhenItsEvidenceIsIncomplete(string fault, int leases, int transactions, int readbacks)
    {
        using var sample = new RunSample();
        var rows = await sample.SeedBothPhasesAsync();
        if (fault == "missing") File.Delete(sample.ReceiptPath("b002", sample.PhoneRun));
        if (fault == "version-drift") rows.Values.First().RowVersion = "333";
        var sdk = new CleanupSdk(sample.Organization, rows, fault);

        Assert.Throws<InvalidDataException>(() => sample.ExecuteCleanup(sdk, wrongTarget: fault == "wrong-target"));

        Assert.Equal(leases, sdk.Opened);
        Assert.Equal(leases, sdk.Disposed);
        Assert.Equal(transactions, sdk.Transactions);
        Assert.Equal(readbacks, sdk.ReadbackQueries);
        Assert.True(File.Exists(sample.ReceiptPath("b001")));
        if (transactions == 0) Assert.Equal(4, rows.Count);
    }

    /// <summary>獨占接收本案例的 SDK 候選，控制交易應答與讀回可見性，不實作真資料庫交易。</summary>
    private sealed class CleanupSdk(Guid organization, Dictionary<string, Entity> rows, string fault, Action? onCommit = null)
        : IOrganizationConnector, IOrganizationService
    {
        private Entity? lingering;
        /// <summary>追蹤交易前與獨立驗回的租約數。</summary>
        internal int Opened { get; private set; }
        /// <summary>驗回開始前，第一個租約應已關閉。</summary>
        internal int Disposed { get; private set; }
        /// <summary>只允許一個精確交易，故障後不可重送。</summary>
        internal int Transactions { get; private set; }
        /// <summary>驗回必須按正式 ID 及批次鍵雙重確認。</summary>
        internal int ReadbackQueries { get; private set; }

        /// <summary>只向合成 construction 建租約，計數所有確定性釋放。</summary>
        public OrganizationLease Connect(string target)
        {
            Assert.Equal("construction", target);
            Assert.Equal(Opened, Disposed);
            Opened++;
            return new(this, () => Disposed++);
        }

        /// <summary>以固定假組織身分及一批 CAS 交易模擬前置與成功應答，故障可注入錯組織或少一筆應答。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            Assert.Equal(Opened - 1, Disposed);
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse
                {
                    Results = { ["Detail"] = new OrganizationDetail { UniqueName = "construction", OrganizationId = organization } }
                };
            if (request is WhoAmIRequest)
                return new WhoAmIResponse
                {
                    Results = { ["OrganizationId"] = fault == "wrong-organization" ? Guid.NewGuid() : organization }
                };
            var batch = Assert.IsType<ExecuteTransactionRequest>(request);
            Assert.Equal(1, Opened);
            Assert.True(batch.ReturnResponses);
            int expectedCount = rows.Count;
            Assert.Equal(expectedCount, batch.Requests.Count);
            var ids = new HashSet<Guid>();
            foreach (var entry in batch.Requests)
            {
                var delete = Assert.IsType<DeleteRequest>(entry);
                var row = Assert.Single(rows.Values, candidate => candidate.Id == delete.Target.Id);
                Assert.True(ids.Add(delete.Target.Id));
                Assert.Equal("new_sendrecord", delete.Target.LogicalName);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, delete.ConcurrencyBehavior);
                Assert.Equal(row.RowVersion, delete.Target.RowVersion);
                lingering ??= row;
            }

            Transactions++;
            rows.Clear();
            var responses = new OrganizationResponseCollection();
            for (var i = 0; i < (fault == "incomplete-response" ? expectedCount - 1 : expectedCount); i++) responses.Add(new DeleteResponse());
            onCommit?.Invoke();
            return new ExecuteTransactionResponse { Results = { ["Responses"] = responses } };
        }

        /// <summary>讀回使用本案精確寫前批次或交易後的雙重鍵，向外部系統查詢的任何企圖會使測試失敗。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            Assert.Equal(Opened - 1, Disposed);
            var expression = Assert.IsType<QueryExpression>(query);
            Assert.Equal("new_sendrecord", expression.EntityName);
            Assert.Equal(2, expression.TopCount);
            Assert.False(expression.ColumnSet.AllColumns);
            var batch = Assert.Single(expression.Criteria.Conditions, condition => condition.AttributeName == "new_batchkey");
            var key = Assert.IsType<string>(Assert.Single(batch.Values));
            var matches = new EntityCollection();
            if (Opened == 1)
            {
                Assert.Single(expression.Criteria.Conditions);
                matches.Entities.Add(rows[key]);
                return matches;
            }

            ReadbackQueries++;
            Assert.Equal(LogicalOperator.Or, expression.Criteria.FilterOperator);
            Assert.Equal(2, expression.Criteria.Conditions.Count);
            var id = Assert.Single(expression.Criteria.Conditions, condition => condition.AttributeName == "new_sendrecordid");
            var record = Assert.IsType<Guid>(Assert.Single(id.Values));
            if (fault == "lingering-id" && lingering!.Id == record) matches.Entities.Add(lingering);
            return matches;
        }

        /// <summary>清理只用有界查詢，禁止無關的單列讀取。</summary>
        public Entity Retrieve(string name, Guid id, ColumnSet columns) => throw new NotSupportedException();
        /// <summary>清理不建立資料。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>清理不修改現有列。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>刪除只能透過條件交易，直接刪除使測試失敗。</summary>
        public void Delete(string name, Guid id) => throw new NotSupportedException();
        /// <summary>清理不建立關聯。</summary>
        public void Associate(string name, Guid id, Relationship relationship, EntityReferenceCollection related) =>
            throw new NotSupportedException();
        /// <summary>清理不解除資料關聯。</summary>
        public void Disassociate(string name, Guid id, Relationship relationship, EntityReferenceCollection related) =>
            throw new NotSupportedException();
    }
    /// <summary>擁有唯一 Temp 子目錄。合成的 SDK 列在回傳後只由本次驗收使用。</summary>
    private sealed class RunSample : IDisposable
    {
        /// <summary>本個案的收據根，供交易進入時讀回真正寫前紀錄。</summary>
        internal string Root => root.FullName;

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
        internal string ReceiptPath(string code, Guid? run = null) => Path.Combine(root.FullName, (run ?? Run).ToString("N") + "." + code + ".accepted.json");

        /// <summary>手機驗收與機器預演使用不同伺服器事件，合成案例在兩階段共用兩個正式租戶。</summary>
        internal Guid PhoneRun { get; } = Guid.NewGuid();

        /// <summary>測試兩階段都使用真清冊／收據 writer，僅以本案資料模擬每筆已驗回列。</summary>
        internal async Task<Dictionary<string, Entity>> SeedBothPhasesAsync(bool includePhone = true)
        {
            var rows = new Dictionary<string, Entity>(StringComparer.Ordinal);
            await ExecuteAsync(Capture);
            if (includePhone)
                await M1GoodButlerPushRun.RunAsync(root.FullName, PhoneRun, Organization, Channel, First, Second, Capture, CancellationToken.None);
            return rows;

            Task<M1GoodButlerSendEvidence> Capture(M1GoodButlerPushOperation operation, CancellationToken _)
            {
                var accepted = Accepted(operation, Guid.NewGuid(),
                    Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(operation.BatchKey))));
                rows.Add(operation.BatchKey, accepted.Row);
                return Task.FromResult(accepted);
            }
        }

        /// <summary>依本案例的固定兩階段、組織與正式行身分建立清理候選，不執行任何資料修改。</summary>
        internal DeleteRequest[] Prepare(Func<M1GoodButlerPushOperation, Entity> readBatch) =>
            M1GoodButlerCleanupPlan.Prepare(root.FullName, Run, PhoneRun, Organization, Channel, First, Second, readBatch, CancellationToken.None);
        /// <summary>透過本機證據及合成 SDK 驗證精確清理交易，測試允許注入錯目標及取消。</summary>
        internal void ExecuteCleanup(CleanupSdk sdk, bool wrongTarget = false, CancellationToken ct = default) =>
            M1GoodButlerCleanupTransaction.Execute(root.FullName, Run, PhoneRun,
                new OrganizationDefinition(wrongTarget ? "association" : "construction", "test",
                    "https://construction.speechmessage.com.tw", "test"),
                Organization, Channel, First, Second, sdk, ct);

        /// <summary>只用機器證據，不能掃描手機回合或將缺少手機收據視為清理成功。</summary>
        internal void ExecuteMachineCleanup(CleanupSdk sdk) =>
            M1GoodButlerCleanupTransaction.ExecuteMachineOnly(root.FullName, Run,
                new OrganizationDefinition("construction", "test", "https://construction.speechmessage.com.tw", "test"),
                Organization, Channel, First, Second, sdk, CancellationToken.None);
        /// <summary>用真實清冊寫入與結果守門，只以合成委派代替遠端操作。</summary>
        internal Task<DeleteRequest[]> ExecuteAsync(
            Func<M1GoodButlerPushOperation, CancellationToken, Task<M1GoodButlerSendEvidence>> send, CancellationToken ct = default) =>
            M1GoodButlerPushRun.RunAsync(root.FullName, Run, Organization, Channel, First, Second, send, ct);

        /// <summary>建合成已讀回的正式列，批次鍵用共用演算法獨立產生。</summary>
        internal M1GoodButlerSendEvidence Accepted(M1GoodButlerPushOperation operation, Guid? recordId = null, string? receipt = null)
        {
            var isFirst = operation.TenantId == First;
            var record = recordId ?? (isFirst ? FirstRecord : SecondRecord);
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
                receipt ?? new string(isFirst ? 'A' : 'B', 64), row);
        }

        /// <summary>釋放本案例已知檔案及空目錄。意外新增的檔案會讓測試失敗。</summary>
        public void Dispose()
        {
            File.Delete(IntentPath);
            File.Delete(ReceiptPath("b001"));
            File.Delete(ReceiptPath("b002"));
            File.Delete(Path.Combine(root.FullName, PhoneRun.ToString("N") + ".json"));
            File.Delete(ReceiptPath("b001", PhoneRun));
            File.Delete(ReceiptPath("b002", PhoneRun));
            File.Delete(Path.Combine(root.FullName, $"{Run:N}.butler-cleanup-intent.json"));
            File.Delete(Path.Combine(root.FullName, $"{Run:N}.butler-cleanup-confirmed.json"));
            root.Delete();
        }
    }
}
