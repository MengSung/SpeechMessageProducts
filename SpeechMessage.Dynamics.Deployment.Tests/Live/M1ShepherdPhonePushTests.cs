/*
檔案整體說明
目的與定位：以合成租戶、品牌、手機和發送收據驗證 M1 手機步驟的三筆固定操作。
主要流程：執行兩筆租戶內正向與一筆跨租戶反例，對照執行順序、固定鍵、收據及重入行為；另以同一批原始收據驗精確條件清理。
使用邊界與驗證：替身不連 D365 或 LINE，不代表實機送達或清理；注入圖片與傳輸故障、版本漂移、缺收據、交易回應不全及同批次替換列。
資源與隔離：每案獨占暫存收據與替身清單，沒有共用背景工作、真手機識別或憑據，結束只移除本案檔案。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>離線驗證 M1 的發送次序與失敗即停契約，不模擬使用者實際收件。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1ShepherdPhonePushTests
{
    private const string PhoneOne = "U00000000000000000000000000000001";
    private const string PhoneTwo = "U00000000000000000000000000000002";

    /// <summary>正案各用自己的租戶與品牌，第三筆用甲教會及第二手機並須零傳輸。已落意圖的回合不能重送。</summary>
    [Fact]
    public async Task Push_BindsEachTenantAndUsesSecondPhoneForTheNegativeCase()
    {
        using var run = new Fixture();
        await run.RunAsync();
        Assert.Equal(3, run.Calls.Count);
        Assert.Equal((run.First, PhoneOne, run.FirstLogo), run.Calls[0]);
        Assert.Equal((run.Second, PhoneTwo, run.SecondLogo), run.Calls[1]);
        Assert.Equal((run.First, PhoneTwo, run.FirstLogo), run.Calls[2]);
        Assert.Equal(4, run.EvidenceCount);
        Assert.Equal(3, run.Operations.Select(operation => operation.BatchKey).Distinct(StringComparer.Ordinal).Count());
        await Assert.ThrowsAsync<IOException>(() => run.RunAsync());
        Assert.Equal(3, run.Calls.Count);
        foreach (var file in run.Evidence)
        {
            Assert.DoesNotContain(PhoneOne, file, StringComparison.Ordinal);
            Assert.DoesNotContain(PhoneTwo, file, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-request", file, StringComparison.Ordinal);
        }
    }

    /// <summary>相同內容的兩枚圖片不得進入發送；單筆結果不明或不小心發送反例時不得生成成功收據。</summary>
    [Theory]
    [InlineData("same-logo", 0, 0)]
    [InlineData("second-logo-mismatch", 0, 0)]
    [InlineData("uncertain", 1, 1)]
    [InlineData("unverified-version", 1, 1)]
    [InlineData("negative-sent", 3, 3)]
    [InlineData("repeat-record", 2, 2)]
    public async Task Push_StopsWithoutPublishingUnverifiedResult(string fault, int calls, int evidence)
    {
        using var run = new Fixture(fault);
        await Assert.ThrowsAsync<InvalidDataException>(() => run.RunAsync());
        Assert.Equal(calls, run.Calls.Count);
        Assert.Equal(evidence, run.EvidenceCount);
    }

    /// <summary>三筆各用原始版本同交易刪除，切斷租約後由第三條連線以原 ID 或批次鍵讀回零筆。</summary>
    [Fact]
    public async Task Cleanup_DeletesExactlyThreeAndVerifiesWithANewLease()
    {
        using var run = new Fixture();
        await run.RunAsync();
        run.Cleanup();
        Assert.Equal(1, run.Transactions);
        Assert.Equal(3, run.AbsenceReads);
        Assert.Equal(3, run.Opened);
        Assert.Equal(run.Opened, run.Closed);
        Assert.True(run.HasCleanupConfirmation);
        Assert.Throws<InvalidDataException>(run.Cleanup);
        Assert.Equal(1, run.Transactions);
    }

    /// <summary>讀回前置缺漏時不送交易，交易回應或零殘留證據不足時保留寫前記號且禁止重送。</summary>
    [Theory]
    [InlineData("missing-receipt", 0, 0)]
    [InlineData("stale-version", 0, 0)]
    [InlineData("short-response", 1, 0)]
    [InlineData("residual", 1, 1)]
    public async Task Cleanup_RejectsIncompleteOrDriftedEvidence(string fault, int writes, int readbacks)
    {
        using var run = new Fixture(fault);
        await run.RunAsync();
        Assert.Throws<InvalidDataException>(run.Cleanup);
        Assert.Equal(writes, run.Transactions);
        Assert.Equal(readbacks, run.AbsenceReads);
        Assert.False(run.HasCleanupConfirmation);
        Assert.Equal(run.Opened, run.Closed);
        if (writes != 0)
        {
            Assert.Throws<InvalidDataException>(run.Cleanup);
            Assert.Equal(writes, run.Transactions);
        }
    }

    /// <summary>每案擁有純合成送出與 SDK 收據，不建立共用服務、HTTP 或背景資源。</summary>
    private sealed class Fixture(string fault = "") : IDisposable, IOrganizationConnector, IOrganizationService
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("m1-phone-push-");
        private readonly Guid run = Guid.NewGuid();
        private readonly Guid organization = Guid.NewGuid();
        private readonly Guid firstRecord = Guid.NewGuid();
        private readonly Dictionary<string, Entity> rows = new(StringComparer.Ordinal);
        private bool manifestsSaved;

        /// <summary>兩個互異的本案正式主鍵形狀。</summary>
        internal Guid First { get; } = Guid.NewGuid();
        /// <summary>第二支手機的本案權威租戶。</summary>
        internal Guid Second { get; } = Guid.NewGuid();
        /// <summary>甲教會名稱及 Logo 只在合成請求被驗證，沒有對外發布。</summary>
        internal PublicAsset FirstLogo => Logo(First, 'a');
        /// <summary>可注入相同 SHA，模擬兩邊誤用同一張圖片。</summary>
        internal PublicAsset SecondLogo => Logo(Second, fault == "same-logo" ? 'a' : 'b');
        /// <summary>發送替身的輸入，單案所有，供精確對照發送路由。</summary>
        internal List<(Guid Tenant, string Phone, PublicAsset Logo)> Calls { get; } = [];
        /// <summary>正式批次鍵的先後順序與唯一性。</summary>
        internal List<M1ShepherdPhonePush.Operation> Operations { get; } = [];
        /// <summary>只從本案目錄讀取寫前和個別已驗終態。</summary>
        internal IEnumerable<string> Evidence => root.EnumerateFiles().Select(file => File.ReadAllText(file.FullName));
        /// <summary>每一個已通過的步驟才會增加收據。</summary>
        internal int EvidenceCount => root.EnumerateFiles().Count();
        /// <summary>本案執行的條件交易數；未知結果必須保持一次。</summary>
        internal int Transactions { get; private set; }
        /// <summary>獨立租約以 ID 或批次鍵讀回的次數。</summary>
        internal int AbsenceReads { get; private set; }
        /// <summary>本案建立的合成 SDK 租約數。</summary>
        internal int Opened { get; private set; }
        /// <summary>證明成功或故障均歸還租約。</summary>
        internal int Closed { get; private set; }
        /// <summary>只有完整獨立讀回後才存確認檔。</summary>
        internal bool HasCleanupConfirmation => root.EnumerateFiles("*.phone-push-cleanup-confirmed.json").Any();

        /// <summary>以合成已確認的手機範圍呼叫相同三步協調器；實機外層必須透過同輪收據取得該範圍。</summary>
        internal Task RunAsync() => M1ShepherdPhonePush.RunVerifiedAsync(root.FullName, run, organization,
            new M1ShepherdPhoneEnrollment.Scope(First, Second, PhoneTwo), PhoneOne, FirstLogo, SecondLogo,
            VerifyLogo, SendAsync, ReadVersion, CancellationToken.None);

        /// <summary>確認兩枚圖都在首筆前驗證，第二張可模擬讀回不全。</summary>
        private Task VerifyLogo(PublicAsset asset, Guid tenant, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(tenant == First ? FirstLogo : SecondLogo, asset);
            return tenant == Second && fault == "second-logo-mismatch"
                ? Task.FromException(new InvalidDataException("Synthetic logo mismatch."))
                : Task.CompletedTask;
        }

        /// <summary>只在有效的本輪正式鍵返回版本，可注入不合法版本以驗失敗保留意圖。</summary>
        private string ReadVersion(M1ShepherdPhonePush.Operation operation, Guid record, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Contains(operation, Operations);
            Assert.NotEqual(Guid.Empty, record);
            return fault == "unverified-version" ? "0" : "7";
        }

        /// <summary>將回應和觀察結果一起交回，精確注入未知、重用正式主鍵及反例有傳輸。</summary>
        private Task<M1ShepherdPhonePush.Delivery> SendAsync(M1ShepherdPhonePush.Operation operation, string phone,
            PublicAsset logo, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add((operation.Tenant, phone, logo));
            Operations.Add(operation);
            var rejected = operation.Reason != PushRejectedReason.None;
            var record = Calls.Count == 1 || fault == "repeat-record" ? firstRecord : Guid.NewGuid();
            rows.Add(operation.BatchKey, BuildRow(operation, record, rejected));
            var result = new M1ShepherdPhonePush.Delivery(rejected ? 0 : 1, fault == "uncertain", operation.Reason,
                [new(record, 1, rejected ? SendRecordOutcome.Rejected : SendRecordOutcome.Accepted)],
                !rejected || fault == "negative-sent" ? 1 : 0, rejected ? 0 : 200,
                rejected ? [] : ["synthetic-request" + Calls.Count]);
            return Task.FromResult(result);
        }

        /// <summary>核定固定測試組織及 F12 清冊後，從當輪真正派生的收據重新執行清理。</summary>
        internal void Cleanup()
        {
            if (!manifestsSaved)
            {
                SaveManifest("c001", First);
                SaveManifest("c002", Second);
                if (fault == "missing-receipt")
                    File.Delete(Path.Combine(root.FullName, run.ToString("N") + ".phone-push-c002.json"));
                manifestsSaved = true;
            }
            M1ShepherdPhonePush.DeleteRecords(root.FullName, root.FullName, run,
                new OrganizationDefinition("goodshepherd20", "test", "https://goodshepherd20.speechmessage.com.tw", "test"),
                organization, this, CancellationToken.None);
        }

        /// <summary>僅為合成測試儲存已確認的原 F12 正式鍵，不保留真實 D365 資料。</summary>
        private void SaveManifest(string code, Guid tenant)
        {
            var manifest = TestTenantManifest.Create("goodshepherd20", "GoodShepherd2", code,
                [new("account", tenant), new("new_slotrequest", Guid.NewGuid())]);
            _ = manifest.Save(root.FullName);
            _ = manifest.RecordCreationOutcome(root.FullName, TestTenantCreationOutcome.Confirmed);
        }

        /// <summary>固定租約同一時間只開一個，方便斷言交易與讀回的所有權。</summary>
        public OrganizationLease Connect(string name)
        {
            Assert.Equal("goodshepherd20", name);
            Assert.Equal(Opened++, Closed);
            return new OrganizationLease(this, () => Closed++);
        }

        /// <summary>除了身分讀回，只允許單一三筆 SDK 交易並核對各列版本及正式鍵。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse
                {
                    Results = { ["Detail"] = new OrganizationDetail { OrganizationId = organization, UniqueName = "goodshepherd20" } }
                };
            if (request is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["OrganizationId"] = organization, ["UserId"] = firstRecord } };
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            Assert.True(transaction.ReturnResponses);
            Assert.Equal(2, Opened);
            Assert.Single(root.EnumerateFiles("*.phone-push-cleanup-intent.json"));
            Assert.Equal(3, transaction.Requests.Count);
            Assert.Equal(0, Transactions++);
            var ids = transaction.Requests.Cast<DeleteRequest>().Select(delete =>
            {
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, delete.ConcurrencyBehavior);
                Assert.Equal("7", delete.Target.RowVersion);
                Assert.Equal("new_sendrecord", delete.Target.LogicalName);
                return delete.Target.Id;
            }).ToArray();
            Assert.Equal(rows.Values.Select(row => row.Id).Order().ToArray(), ids.Order().ToArray());
            if (fault != "residual") rows.Clear();
            else
            {
                var key = Operations[0].BatchKey;
                var replacement = (rows[key].Id = Guid.NewGuid());
                Assert.DoesNotContain(replacement, ids);
            }
            var responses = new OrganizationResponseCollection { new DeleteResponse(), new DeleteResponse() };
            if (fault != "short-response") responses.Add(new DeleteResponse());
            return new ExecuteTransactionResponse { Results = { ["Responses"] = responses } };
        }

        /// <summary>只應依精確批次讀原列，或在新租約用 ID／批次鍵二者查殘留。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var read = Assert.IsType<QueryExpression>(query);
            Assert.Equal("new_sendrecord", read.EntityName);
            var key = Assert.IsType<string>(Assert.Single(
                Assert.Single(read.Criteria.Conditions, item => item.AttributeName == "new_batchkey").Values));
            if (read.Criteria.FilterOperator != LogicalOperator.Or)
            {
                Assert.Equal(1, Opened);
                var row = rows[key];
                if (fault == "stale-version") row.RowVersion = "8";
                return new([row]);
            }
            Assert.Equal(3, Opened);
            Assert.Contains(read.Criteria.Conditions, item => item.AttributeName == "new_sendrecordid");
            AbsenceReads++;
            return rows.TryGetValue(key, out var remaining) ? new([remaining]) : new();
        }

        /// <summary>映射該筆合成推播的正式資料列，不留手機 ID、本文或原始 HTTP 值。</summary>
        private static Entity BuildRow(M1ShepherdPhonePush.Operation operation, Guid record, bool rejected) =>
            new("new_sendrecord", record)
            {
                RowVersion = "7",
                ["new_sendrecordid"] = record,
                ["new_tenant"] = new EntityReference("account", operation.Tenant),
                ["new_product"] = "GoodShepherd2",
                ["new_channelkey"] = "2012804957",
                ["new_correlationid"] = operation.Correlation,
                ["new_batchkey"] = operation.BatchKey,
                ["new_batchindex"] = rejected ? -1 : 0,
                ["new_batchcount"] = 1,
                ["new_recipientcount"] = 1,
                ["new_messagecount"] = 1,
                ["new_category"] = new OptionSetValue((int)MessageCategory.Transactional),
                ["new_result"] = new OptionSetValue((int)(rejected ? SendRecordOutcome.Rejected : SendRecordOutcome.Accepted)),
                ["new_attempts"] = rejected ? 0 : 1,
                ["new_errorcode"] = rejected ? "ForeignRecipient" : null
            };

        /// <summary>清理不直接建立資料列。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>清理只由條件交易刪除。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>不以單筆原地更新處理原發送列。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>發送列只能按批次或 ID／批次組合讀回。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columns) => throw new NotSupportedException();
        /// <summary>不改寫 D365 關聯。</summary>
        public void Associate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw new NotSupportedException();
        /// <summary>不移除 D365 關聯。</summary>
        public void Disassociate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw new NotSupportedException();

        /// <summary>供 F7 既有格式檢查的合成公開資產，不發出任何 GET。</summary>
        private static PublicAsset Logo(Guid tenant, char digest)
        {
            var sha = new string(digest, 64);
            return new(new Uri("https://gs2-test.speechmessage.com.tw/assets/GoodShepherd2/" + tenant.ToString("N") +
                "/" + sha[..16] + "-0123456789abcdef.png"), sha);
        }

        /// <summary>只清除此案建立的單層收據目錄。</summary>
        public void Dispose()
        {
            foreach (var file in root.EnumerateFiles()) file.Delete();
            if (manifestsSaved)
            {
                var manifests = new DirectoryInfo(Path.Combine(root.FullName, "test-tenants"));
                foreach (var file in manifests.EnumerateFiles()) file.Delete();
                manifests.Delete();
            }
            root.Delete();
        }
    }
}
