/*
檔案整體說明
目的與定位：保護 G1-8 實機驗收入口的寫前證據、同檔重送與回收生命週期。
主要功能與流程：用正式匯入引擎與版控範本，借用合成 SDK 執行正常交易，或注入已證實的回滾、
提交後回應遺失。案例以交易次數、正式主鍵、清理順序及證據檔檢查不同結果。
使用邊界與維護：每案獨占記憶體資料、目錄及檔案位元組。同步借用 SDK，沒有對外連線、
背景工作或測試設定。finally 清空範本位元組並移除該案自己的證據檔與空目錄。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>驗證新建教會與會友匯入兩筆交易分開持有結果，避免未知提交後的補償競爭。</summary>
public sealed class G1ImportReadbackLifecycleTests
{
    private static readonly string[] JournalNames = ["test-tenant.json", "member-import.json"];

    /// <summary>比較正常匯入、正式回滾和成功提交但傳輸失敗，核對每種終態的資料及回執。</summary>
    [Theory]
    [InlineData("success", 3, 0)]
    [InlineData("rollback", 3, 0)]
    [InlineData("lost response", 2, 23)]
    public void ImportLifecyclePreservesEvidenceAndCleansOnlyKnownOutcomes(
        string outcome, int expectedTransactionCount, int expectedRemaining)
    {
        var directory = Directory.CreateTempSubdirectory("gs2-import-lifecycle-");
        byte[] bytes = [];
        try
        {
            bytes = File.ReadAllBytes(Path.Combine(DeploymentCli.FindRepositoryRoot(), "tools",
                "GoodShepherd2Test", "RehearsalData", "members-template.csv"));
            using var store = new MemoryOrganization();
            var sdk = new ImportTransactions(store, outcome);
            var probe = new Gs2ReadbackTestBase(sdk, directory.FullName, default);
            if (outcome == "success")
                probe.VerifyMemberImport(bytes);
            else
            {
                var error = Assert.ThrowsAny<Exception>(() => probe.VerifyMemberImport(bytes));
                Assert.Contains(outcome == "rollback" ? "member import readback failed" : "member import outcome unconfirmed",
                    error.Message, StringComparison.Ordinal);
            }

            Assert.Equal(expectedTransactionCount, sdk.Transactions);
            Assert.Equal(expectedRemaining, store.Rows.Count);
            var run = Assert.Single(directory.GetDirectories());
            Assert.True(File.Exists(Path.Combine(run.FullName, "test-tenant.json")));
            Assert.True(File.Exists(Path.Combine(run.FullName, "member-import.json")));
            Assert.Equal(outcome == "success", File.Exists(Path.Combine(run.FullName, "verified.json")));
            if (outcome == "success")
            {
                Assert.Equal("new_importjob", sdk.CleanupEntities.First());
                Assert.Equal("account", sdk.CleanupEntities.Last());
            }
            if (outcome == "lost response")
            {
                Assert.Empty(sdk.CleanupEntities);
                var recovered = JournalNames.SelectMany(file =>
                {
                    using var input = File.OpenRead(Path.Combine(run.FullName, file));
                    using var journal = JsonDocument.Parse(input);
                    return journal.RootElement.GetProperty("records").EnumerateArray()
                        .Select(row => (Entity: row.GetProperty("entity").GetString(), Id: row.GetProperty("id").GetGuid())).ToArray();
                }).ToHashSet();
                Assert.Equal(expectedRemaining, recovered.Count);
                Assert.All(store.Rows, row => Assert.Contains((row.LogicalName, row.Id), recovered));
            }
        }
        finally
        {
            Array.Clear(bytes);
            foreach (var file in directory.GetFiles("*", SearchOption.AllDirectories)) file.Delete();
            foreach (var run in directory.GetDirectories()) run.Delete();
            directory.Delete();
        }
    }

    /// <summary>借用單一案例的記憶體 SDK，補上匯入交易與提交後回應遺失的可控時序。</summary>
    private sealed class ImportTransactions(MemoryOrganization store, string outcome) : IOrganizationService
    {
        /// <summary>計入 setup、匯入及清理，每次只同步執行一筆。</summary>
        internal int Transactions { get; private set; }
        /// <summary>記錄清理時所用實體順序，不保存資料內容或外部資源。</summary>
        internal List<string> CleanupEntities { get; } = new();

        /// <summary>重用案例專用資料行讀回，模擬正式主鍵與 lookup。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => store.Retrieve(entityName, id, columnSet);

        /// <summary>重用正式欄位條件的合成查詢，模擬聯絡人顯示全名。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query) => store.RetrieveMultiple(query);

        /// <summary>注入正式交易回滾或提交後回應遺失，其他操作按實際命令內容寫到合成資料。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            Transactions++;
            var enteringImport = transaction.Requests.Count == 21;
            if (enteringImport && outcome == "rollback")
                throw new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault { FaultedRequestIndex = 1 });
            foreach (var action in transaction.Requests)
            {
                if (action is CreateRequest create)
                {
                    if (create.Target.LogicalName == "contact")
                        create.Target["fullname"] = create.Target.GetAttributeValue<string>("lastname");
                    store.Create(create.Target);
                }
                else
                {
                    var delete = Assert.IsType<DeleteRequest>(action);
                    Assert.Contains(store.Rows, row => row.LogicalName == delete.Target.LogicalName && row.Id == delete.Target.Id);
                    CleanupEntities.Add(delete.Target.LogicalName);
                    store.Delete(delete.Target.LogicalName, delete.Target.Id);
                }
            }
            if (enteringImport && outcome == "lost response") throw new TimeoutException("Synthetic response loss after commit.");
            return new ExecuteTransactionResponse();
        }

        /// <summary>本測試只允許交易入口，獨立寫入會使驗收失敗。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>本測試只模擬全新資料，禁止獨立更新。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>測試只允許一筆交易回收，依序驗證其中每個刪除。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>範本未建立小組關聯，任何額外要求都須停止。</summary>
        public void Associate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection rows) => throw new NotSupportedException();
        /// <summary>清理範本只涉及當次資料列，無額外關聯。</summary>
        public void Disassociate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection rows) => throw new NotSupportedException();
    }
}
