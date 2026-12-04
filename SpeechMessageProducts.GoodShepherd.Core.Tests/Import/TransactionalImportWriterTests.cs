/*
檔案整體說明
目的與定位：確認 G1-8 的預覽、確認、D365 交易與同檔重送使用同一套輸入驗證。
主要流程：以合成 SDK 模擬聯絡人、牧養查詢及單一交易，在測試中注入查回其他教會、
中途寫入失敗、已提交後重送和缺少教會身分。核對交易邊界、候選數、資料表和欄位。另逐欄核對完成批次只保留雜湊、計數及操作中繼資料。
以一千筆新會友覆蓋預設列數邊界，驗證送至 SDK 的交易含一筆完成批次，交易失敗時沒有分批重送。
使用邊界與維護：每個案例獨佔假資料、同步服務與記憶體輸入，沒有網路、
憑證或外部服務。M2 另由版本庫固定路徑讀取合成範本並在案例結束清除位元組。SDK 假服務只接受測試預期的讀寫。
*/
using System.ServiceModel;
using System.Text;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Import;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Import;

/// <summary>驗證會友與完成批次只用一筆交易發布，來源驗證失敗時沒有 SDK 寫入。</summary>
public sealed class TransactionalImportWriterTests
{
    /// <summary>兩位同名會友和完成摘要同時提交，摘要必綁正式教會且重送回傳原批次。</summary>
    [Fact]
    public void Import_SameFileTwice_Idempotent()
    {
        var sdk = new ImportSdk();
        var writer = new TransactionalImportWriter();
        var bytes = Csv("同名,0900000001,\r\n同名,0900000002,");
        var preview = writer.Preview(sdk, sdk.Tenant, sdk.Actor, bytes);
        Assert.True(preview.IsValid);
        Assert.Equal(2, preview.AcceptedCount);
        Assert.Empty(sdk.Stored);

        var first = writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, preview.FileSha256);
        var replay = writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, preview.FileSha256);

        Assert.Equal(2, first.CreatedCount);
        Assert.Equal(first.JobId, replay.JobId);
        Assert.True(replay.IsReplay);
        Assert.Equal(1, sdk.TransactionCalls);
        var contacts = sdk.Stored.Where(row => row.LogicalName == "contact").ToArray();
        Assert.Equal(2, contacts.Length);
        Assert.Equal(2, contacts.Select(row => row.Id).Distinct().Count());
        Assert.All(contacts, row => Assert.Equal(sdk.Tenant, row.GetAttributeValue<EntityReference>("parentcustomerid").Id));
        var job = Assert.Single(sdk.Stored, row => row.LogicalName == "new_importjob");
        Assert.Equal(preview.FileSha256, job.GetAttributeValue<string>("new_filehash"));
        var jobTenant = job.GetAttributeValue<EntityReference>("new_tenantid");
        Assert.Equal("account", jobTenant.LogicalName);
        Assert.Equal(sdk.Tenant, jobTenant.Id);
        Assert.DoesNotContain(job.Attributes.Values, value => value is byte[]);
        Assert.DoesNotContain("0900000001", job.GetAttributeValue<string>("new_summary"), StringComparison.Ordinal);
    }

    /// <summary>將實際 M2 範本送入同一匯入器，確認 20 筆、同名各有主鍵與同批次重送零寫入。</summary>
    [Fact]
    public void Import_SameNameDifferentPhone_TwoRecords()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "SpeechMessageProducts.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var path = Path.Combine(root.FullName, "tools", "GoodShepherd2Test", "RehearsalData", "members-template.csv");
        Assert.InRange(new FileInfo(path).Length, 1, MemberImportTemplate.MaximumBytes);
        var bytes = File.ReadAllBytes(path);
        try
        {
            var sdk = new ImportSdk();
            var writer = new TransactionalImportWriter();
            var preview = writer.Preview(sdk, sdk.Tenant, sdk.Actor, bytes);
            Assert.True(preview.IsValid);
            Assert.Equal(20, preview.AcceptedCount);

            var first = writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, preview.FileSha256);
            var contacts = sdk.Stored.Where(row => row.LogicalName == "contact").ToArray();
            var sameName = contacts.Where(row => row.GetAttributeValue<string>("lastname") == "彩排同名會友").ToArray();
            Assert.Equal(20, first.CreatedCount);
            Assert.Equal(0, first.UpdatedCount + first.SkippedCount);
            Assert.Equal(20, contacts.Select(row => row.Id).Distinct().Count());
            Assert.Equal(2, sameName.Length);
            Assert.Equal(2, sameName.Select(row => row.GetAttributeValue<string>("mobilephone")).Distinct().Count());
            Assert.All(contacts, row => Assert.Equal(sdk.Tenant, row.GetAttributeValue<EntityReference>("parentcustomerid").Id));

            var replay = writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, preview.FileSha256);
            Assert.True(replay.IsReplay);
            Assert.Equal(first.JobId, replay.JobId);
            Assert.Equal(first.FileSha256, replay.FileSha256);
            Assert.Equal(20, replay.CreatedCount);
            Assert.Equal(1, sdk.TransactionCalls);
            Assert.Equal(contacts.Select(row => row.Id), sdk.Stored.Where(row => row.LogicalName == "contact").Select(row => row.Id));
            Assert.Single(sdk.Stored, row => row.LogicalName == "new_importjob");
        }
        finally
        {
            Array.Clear(bytes, 0, bytes.Length);
        }
    }

    /// <summary>
    /// 將合成 CSV 送入正式確認核心並記錄 SDK 交易。批次只允許既定欄位，
    /// 確認檔案識別為 SHA-256、摘要只有計數，原檔與 CSV 標題均不會進入持久化請求。
    /// </summary>
    [Fact]
    public void Import_OriginalFileNotRetained()
    {
        var sdk = new ImportSdk();
        var writer = new TransactionalImportWriter();
        var bytes = Csv("合成會友,0900000001,");
        try
        {
            var preview = writer.Preview(sdk, sdk.Tenant, sdk.Actor, bytes);
            var result = writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, preview.FileSha256);

            var job = Assert.Single(sdk.Stored, row => row.LogicalName == "new_importjob");
            string[] allowed =
            [
                "new_completedon", "new_errorcount", "new_filehash", "new_importtype", "new_jobstatus",
                "new_name", "new_requestedbycontactid", "new_rowcount", "new_summary", "new_tenantid"
            ];
            Assert.Equal(allowed, job.Attributes.Keys.OrderBy(name => name, StringComparer.Ordinal));
            Assert.Equal(result.FileSha256, job.GetAttributeValue<string>("new_filehash"));
            Assert.Equal("1,0,0", job.GetAttributeValue<string>("new_summary"));
            Assert.All(sdk.Stored, row =>
            {
                Assert.DoesNotContain(row.Attributes.Values, value => value is byte[]);
                Assert.DoesNotContain(row.Attributes.Values.OfType<string>(), value =>
                    value.Contains(MemberImportTemplate.Header, StringComparison.Ordinal));
            });
        }
        finally
        {
            Array.Clear(bytes, 0, bytes.Length);
        }
    }

    /// <summary>格式錯誤或預覽 SHA 不符時，服務連教會身分查詢也不啟動。</summary>
    [Fact]
    public void Import_AnyRowInvalid_NothingWritten()
    {
        var sdk = new ImportSdk();
        var writer = new TransactionalImportWriter();
        var bytes = Csv("甲,0900000001,\r\n乙,不合法,");
        var denied = writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, new string('A', 64));

        Assert.Equal("invalid-phone", Assert.Single(denied.Issues).Code);
        Assert.Equal(0, sdk.Reads);
        Assert.Equal(0, sdk.TransactionCalls);
    }

    /// <summary>牧養篩選遭 SDK 假服務回傳他教會資料時，確認流程拒絕整批。</summary>
    [Fact]
    public void Import_CrossTenantReference_Rejected()
    {
        var sdk = new ImportSdk { ReturnCrossTenantGroup = true };
        var writer = new TransactionalImportWriter();
        var bytes = Csv("甲,0900000001,G01");
        var preview = ImportValidator.Validate(bytes);

        var result = writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, preview.FileSha256);

        Assert.Equal("invalid-pastoral-reference", Assert.Single(result.Issues).Code);
        Assert.Equal(0, sdk.TransactionCalls);
    }

    /// <summary>交易後續命令故障時不得分筆寫入，批次及會友都沒有發布。</summary>
    [Fact]
    public void Import_TransactionFailure_LeavesZeroPublished()
    {
        var sdk = new ImportSdk { AbortTransaction = true };
        var writer = new TransactionalImportWriter();
        var bytes = Csv("甲,0900000001,\r\n乙,0900000002,");
        var hash = ImportValidator.Validate(bytes).FileSha256;

        Assert.Throws<InvalidOperationException>(() => writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, hash));
        Assert.Empty(sdk.Stored);
        Assert.Equal(1, sdk.TransactionCalls);
    }

    /// <summary>
    /// 驗證預設一千筆新會友用單一交易提交，且完成批次額外佔一筆 SDK 命令。
    /// 注入交易拒絕時，確認完整故障返回、零發布及零分批重試。伺服器容量由實機另驗。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_DefaultRowLimit_SubmitsOneTransaction(bool rejectTransaction)
    {
        const int expectedRows = 1000;
        var sdk = new ImportSdk { AbortTransaction = rejectTransaction };
        var writer = new TransactionalImportWriter();
        var bytes = Csv(string.Join("\r\n", Enumerable.Range(1, expectedRows)
            .Select(index => FormattableString.Invariant($"合成會友{index},091000{index:D4},"))));
        try
        {
            var preview = writer.Preview(sdk, sdk.Tenant, sdk.Actor, bytes);
            Assert.True(preview.IsValid);
            Assert.Equal(expectedRows, preview.AcceptedCount);
            Assert.Empty(sdk.Stored);
            Assert.Equal(0, sdk.TransactionCalls);

            if (rejectTransaction)
            {
                var failure = Assert.Throws<InvalidOperationException>(() =>
                    writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, preview.FileSha256));

                Assert.Equal("Injected batch failure.", failure.Message);
                Assert.Empty(sdk.Stored);
            }
            else
            {
                var summary = writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, preview.FileSha256);

                Assert.Equal(expectedRows, summary.CreatedCount);
                var batch = Assert.Single(sdk.Stored, row => row.LogicalName == "new_importjob");
                Assert.Equal(summary.JobId, batch.Id);
                Assert.Equal(expectedRows, batch.GetAttributeValue<int>("new_rowcount"));
                Assert.Equal(expectedRows, sdk.Stored.Count(row => row.LogicalName == "contact"));
            }

            Assert.Equal(1, sdk.TransactionCalls);
            Assert.Equal(1001, sdk.LastTransactionRequestCount);
        }
        finally
        {
            Array.Clear(bytes, 0, bytes.Length);
        }
    }


    /// <summary>模擬同檔另一請求先完成。只有交易第零筆唯一鍵衝突可恢復原批次。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Import_ConcurrentWinner_OnlyRecoversJobConflict(bool directFault)
    {
        var sdk = new ImportSdk { InjectConcurrentWinner = true, DirectFault = directFault };
        var writer = new TransactionalImportWriter();
        var bytes = Csv("甲,0900000001,");
        var hash = ImportValidator.Validate(bytes).FileSha256;

        var result = writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, hash);

        Assert.True(result.IsReplay);
        Assert.Equal(1, result.CreatedCount);
        Assert.Equal(1, sdk.TransactionCalls);
        Assert.Equal(2, sdk.Stored.Count);
        Assert.Equal(Assert.Single(sdk.Stored, row => row.LogicalName == "new_importjob").Id, result.JobId);
    }

    /// <summary>確認端拒絕另一教會的操作人及被置換的內容，連交易都未啟動。</summary>
    [Fact]
    public void Import_ChangedBodyOrWrongTenant_DeniesBeforeWriting()
    {
        var sdk = new ImportSdk();
        var writer = new TransactionalImportWriter();
        var bytes = Csv("甲,0900000001,");
        var otherHash = ImportValidator.Validate(Csv("乙,0900000002,")).FileSha256;

        var mismatch = writer.Confirm(sdk, sdk.Tenant, sdk.Actor, bytes, otherHash);
        Assert.Equal("preview-hash-mismatch", Assert.Single(mismatch.Issues).Code);
        Assert.Equal(0, sdk.Reads);
        var ownHash = ImportValidator.Validate(bytes).FileSha256;
        Assert.Throws<InvalidOperationException>(() => writer.Confirm(sdk, Guid.NewGuid(), sdk.Actor, bytes, ownHash));
        Assert.Equal(0, sdk.TransactionCalls);
    }

    /// <summary>C-013 的匯入寫入層缺少教會 ID 時，拒絕有效 CSV 且 SDK 零讀取、零寫入。</summary>
    [Fact]
    public void Import_ConfirmWithoutTenant_RejectsBeforeSdk()
    {
        var sdk = new ImportSdk();
        var writer = new TransactionalImportWriter();
        var bytes = Csv("甲,0900000001,");
        var hash = ImportValidator.Validate(bytes).FileSha256;

        Assert.Throws<InvalidOperationException>(() => writer.Confirm(sdk, Guid.Empty, sdk.Actor, bytes, hash));

        Assert.Equal(0, sdk.Reads);
        Assert.Equal(0, sdk.TransactionCalls);
        Assert.Empty(sdk.Stored);
    }

    /// <summary>使用固定標頭產生這次呼叫獨佔的合成位元組。</summary>
    private static byte[] Csv(string lines) =>
        Encoding.UTF8.GetBytes(MemberImportTemplate.Header + "\r\n" + lines);

    /// <summary>以同一個當案假服務記錄查詢與交易，僅在完整交易構成後發布。</summary>
    private sealed class ImportSdk : IOrganizationService
    {
        internal Guid Tenant { get; } = Guid.NewGuid();
        internal Guid Actor { get; } = Guid.NewGuid();
        internal List<Entity> Stored { get; } = new();
        internal int Reads { get; private set; }
        internal int TransactionCalls { get; private set; }

        /// <summary>記錄最後一個交易封套的命令數，包含尚未發布就失敗的批次。</summary>
        internal int LastTransactionRequestCount { get; private set; }
        internal bool ReturnCrossTenantGroup { get; set; }
        internal bool AbortTransaction { get; set; }
        internal bool InjectConcurrentWinner { get; set; }
        internal bool DirectFault { get; set; }

        /// <summary>只接受操作人 Contact 讀回，回傳當案租戶 lookup。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            Reads++;
            Assert.Equal("contact", entityName);
            Assert.Equal(Actor, id);
            return new Entity(entityName, id) { ["parentcustomerid"] = new EntityReference("account", Tenant) };
        }

        /// <summary>批次讀回精確核對租戶條件。牧養測試注入錯誤的權威查詢回應。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            Reads++;
            var spec = Assert.IsType<QueryExpression>(query);
            if (spec.EntityName == "new_importjob")
            {
                Assert.Contains(spec.Criteria.Conditions, c => c.AttributeName == "new_tenantid" && Equals(c.Values[0], Tenant));
                return new EntityCollection(Stored.Where(row => row.LogicalName == "new_importjob").ToList());
            }

            if (spec.EntityName == "list" && ReturnCrossTenantGroup)
                return new EntityCollection(new List<Entity>
                {
                    new("list", Guid.NewGuid())
                    {
                        ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", Guid.NewGuid()),
                        ["node.new_tenantid"] = new AliasedValue("new_pastoralnode", "new_tenantid",
                            new EntityReference("account", Guid.NewGuid())),
                        ["node.new_code"] = new AliasedValue("new_pastoralnode", "new_code", "G01")
                    }
                });

            Assert.Equal("contact", spec.EntityName);
            return new EntityCollection();
        }

        /// <summary>每批只允許一筆 ExecuteTransaction。故障案例在正式發布前中止。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            TransactionCalls++;
            LastTransactionRequestCount = transaction.Requests.Count;
            var rows = transaction.Requests.Select(command => Assert.IsType<CreateRequest>(command).Target).ToArray();
            Assert.Equal("new_importjob", rows[0].LogicalName);
            if (AbortTransaction) throw new InvalidOperationException("Injected batch failure.");
            Stored.AddRange(rows);
            if (InjectConcurrentWinner)
            {
                var competing = new ExecuteTransactionFault
                {
                    FaultedRequestIndex = 0,
                    InnerFault = new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060892) }
                };
                if (DirectFault) throw new FaultException<ExecuteTransactionFault>(competing);
                throw new FaultException<OrganizationServiceFault>(competing);
            }
            return new ExecuteTransactionResponse();
        }

        /// <summary>只允許交易封套內的建立，因此單筆入口一律拒絕。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>只允許交易封套內的更新，因此單筆入口一律拒絕。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>匯入不提供刪除。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>匯入使用案件核定的欄位，無獨立關聯寫入。</summary>
        public void Associate(string name, Guid id, Relationship link, EntityReferenceCollection rows) => throw new NotSupportedException();
        /// <summary>匯入不解除其他資料關聯。</summary>
        public void Disassociate(string name, Guid id, Relationship link, EntityReferenceCollection rows) => throw new NotSupportedException();
    }
}
