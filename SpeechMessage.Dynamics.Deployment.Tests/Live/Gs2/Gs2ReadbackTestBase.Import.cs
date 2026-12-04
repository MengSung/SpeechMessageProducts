/*
檔案整體說明
目的與定位：G1-8 SDK 驗收的專用測試教會、證據及回收流程，由既有組織驗證及協作鎖保護。
主要功能與流程：建立合成教會及操作人，把版控範本交給正式匯入器。SDK 轉接器在送出前記錄
每筆正式主鍵，確認同檔重送未再送出交易，逐筆讀回後依相依順序回收資料。
使用邊界與維護：只借當次案例的 SDK，候選及證據路徑均為所在回合私有。資料核對使用固定主鍵
及教會查閱，回收另給有限的時間。同步請求返回後才釋放租約，沒有背景工作、等待或跨案狀態。
不保存會友名稱、電話或檔案內容。未確認提交時保留寫前清單，避免與晚到交易競爭。
離線測試及發現只證明入口、編譯與形狀，服務端實際提交與回收由核定 LiveGS2 驗收。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessageProducts.GoodShepherd.Core.Import;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>在既有讀回案例生命週期中執行單輪 G1-8 專用教會驗收。</summary>
internal sealed partial class Gs2ReadbackTestBase
{
    private const int ExpectedImportRows = 20;
    private const string ImportJob = "new_importjob";

    /// <summary>使用專用教會驗證正常匯入、權威批次重送及正式主鍵歸零。</summary>
    internal void VerifyMemberImport(byte[] bytes)
    {
        var code = FindUnusedTenantCodes(1).Single();
        var tenant = new Entity("account", Guid.NewGuid())
        {
            ["name"] = "GS2 G1-8 驗收 " + code,
            ["new_tenantcode"] = code,
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001)
        };
        var actor = new Entity("contact", Guid.NewGuid())
        {
            ["lastname"] = "GS2 G1-8 測試操作人",
            ["parentcustomerid"] = tenant.ToEntityReference()
        };
        Entity[] fixture = [tenant, actor];
        var run = Guid.NewGuid().ToString("N");
        var path = Path.Combine(artifactRoot, run);
        var writer = new TransactionalImportWriter();
        var fileHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        var imported = Array.Empty<Entity>();
        var outcomeKnown = false;
        Exception? failure = null;
        try
        {
            Journal("test-tenant.json", fixture, cancellationToken);
            _ = ExecuteImportTransaction(fixture.Select(row => new CreateRequest { Target = row }), cancellationToken);
            outcomeKnown = true;

            var readback = new ImportReadbackSdk(service, beforeSubmit: submitted =>
            {
                Require(submitted.Length == ExpectedImportRows + 1 && submitted.Count(row => row.LogicalName == ImportJob) == 1 &&
                    submitted.Count(row => row.LogicalName == "contact") == ExpectedImportRows, "member import write shape");
                foreach (var row in submitted)
                    Require(HasImportTenant(row, tenant.Id), "member import write tenant");
                Journal("member-import.json", submitted, cancellationToken);
                imported = submitted;
                outcomeKnown = false;
            }, afterSubmit: committed =>
            {
                outcomeKnown = true;
                if (!committed) imported = [];
            });
            var preview = writer.Preview(readback, tenant.Id, actor.Id, bytes, cancellationToken);
            Require(preview.IsValid && preview.AcceptedCount == ExpectedImportRows, "member CSV preview");
            var result = writer.Confirm(readback, tenant.Id, actor.Id, bytes, preview.FileSha256, cancellationToken);
            Require(result.Issues.Count == 0 && !result.IsReplay && result.CreatedCount == ExpectedImportRows &&
                result.UpdatedCount == 0 && result.SkippedCount == 0 && imported.Any(row => row.Id == result.JobId &&
                    row.LogicalName == ImportJob), "member import commit");
            var committedRows = ReadImportRows(imported, tenant.Id, cancellationToken);
            var sameName = committedRows.Where(row => row.LogicalName == "contact" &&
                row.GetAttributeValue<string>("lastname") == "彩排同名會友").ToArray();
            Require(sameName.Length == 2 && sameName[0].Id != sameName[1].Id &&
                sameName[0].GetAttributeValue<string>("mobilephone") != sameName[1].GetAttributeValue<string>("mobilephone"),
                "same name members remain distinct");
            var replay = writer.Confirm(readback, tenant.Id, actor.Id, bytes, preview.FileSha256, cancellationToken);
            Require(replay.IsReplay && replay.JobId == result.JobId && replay.FileSha256 == result.FileSha256 &&
                replay.CreatedCount == ExpectedImportRows && readback.SubmittedCount == 1, "same file replay");
            _ = ReadImportRows(imported, tenant.Id, cancellationToken);
        }
        catch (Exception error) { failure = error; }

        // 同一組織鎖內以獨立期限清理。未知寫入可能晚到，所以保留完整寫前清單及測試教會。
        if (!outcomeKnown)
            throw new ReadbackFailure($"member import outcome unconfirmed ({failure?.GetType().Name}); evidence {run}");
        try
        {
            using var deadline = new CancellationTokenSource(VerificationTimeout);
            var ct = deadline.Token;
            _ = ReadImportRows(imported.Append(actor).ToArray(), tenant.Id, ct);
            var account = service.Retrieve("account", tenant.Id, new ColumnSet("new_tenantcode", "new_istenant", "new_istesttenant"));
            Require(account.LogicalName == "account" && account.Id == tenant.Id &&
                account.GetAttributeValue<string>("new_tenantcode") == code &&
                account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
                account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001,
                "member import cleanup account");
            var deletionOrder = imported.OrderBy(row => row.LogicalName == ImportJob ? 0 : 1).Append(actor).Append(tenant);
            _ = ExecuteImportTransaction(deletionOrder.Select(row => new DeleteRequest { Target = row.ToEntityReference() }), ct);
            RequireImportAbsent(fixture.Concat(imported), ct);
        }
        catch (Exception error)
        {
            var original = failure is null ? "" : " after " + failure.GetType().Name;
            throw new ReadbackFailure($"member import cleanup failed ({error.GetType().Name}{original}); evidence {run}");
        }
        if (failure is not null)
            throw new ReadbackFailure($"member import readback failed ({failure.GetType().Name}); evidence {run}");
        _ = SchemaFiles.WriteNew(path, "verified.json", new
        {
            Sha256 = fileHash,
            Imported = ExpectedImportRows,
            SameNameCount = 2,
            SameBatchReplayed = true,
            Remaining = 0
        });

        // 每次候選只記錄正式識別與輸入雜湊，避免將原始 CSV 或聯絡人內容帶進證據。
        void Journal(string fileName, Entity[] rows, CancellationToken ct)
        {
            Require(rows.All(row => row.Id != Guid.Empty) && rows.Select(row => row.Id).Distinct().Count() == rows.Length,
                "member import candidate identities");
            RequireImportAbsent(rows, ct);
            SchemaDeploymentCli.EnsureNoLinks(path);
            _ = SchemaFiles.WriteNew(path, fileName, new
            {
                Tenant = tenant.Id,
                Code = code,
                Sha256 = fileHash,
                Records = rows.Select(row => new { Entity = row.LogicalName, row.Id }).ToArray()
            });
        }
    }

    /// <summary>執行單次 setup 或清理交易。呼叫端於確認成功前保留原有復原證據。</summary>
    private ExecuteTransactionResponse ExecuteImportTransaction(IEnumerable<OrganizationRequest> commands, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var requests = new OrganizationRequestCollection();
        requests.AddRange(commands);
        Require(requests.Count is >= 1 and <= ExpectedImportRows + 3, "member import transaction size");
        var response = service.Execute(new ExecuteTransactionRequest { Requests = requests });
        return response as ExecuteTransactionResponse ?? throw new ReadbackFailure("member import transaction response");
    }

    /// <summary>讀回每個正式主鍵的教會歸屬，以同一 ID 比對重送前後的存在證據。</summary>
    private Entity[] ReadImportRows(Entity[] rows, Guid churchId, CancellationToken ct)
    {
        var actual = new List<Entity>(rows.Length);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var columns = row.LogicalName == ImportJob ? new ColumnSet("new_tenantid") :
                new ColumnSet("parentcustomerid", "lastname", "mobilephone");
            var current = service.Retrieve(row.LogicalName, row.Id, columns);
            Require(current.Id == row.Id && current.LogicalName == row.LogicalName && HasImportTenant(current, churchId),
                "member import readback ownership");
            actual.Add(current);
        }
        return actual.ToArray();
    }

    /// <summary>按既有精確主鍵查詢的容量分批，沒有權威資料的查無結果即不通過。</summary>
    private void RequireImportAbsent(IEnumerable<Entity> rows, CancellationToken ct)
    {
        foreach (var group in rows.Chunk(6)) RequireAbsent(group, ct);
    }

    /// <summary>只接受本輪實體的正式 account lookup，拒絕不同組織型別或空識別。</summary>
    private static bool HasImportTenant(Entity row, Guid tenantId) =>
        row.GetAttributeValue<EntityReference>(row.LogicalName == ImportJob ? "new_tenantid" : "parentcustomerid") is
            { LogicalName: "account", Id: var id } && id == tenantId;

    /// <summary>只借用案例 SDK。捕獲單次匯入交易，保留唯一的寫前及終態回呼，禁止獨立寫入。</summary>
    private sealed class ImportReadbackSdk(IOrganizationService service, Action<Entity[]> beforeSubmit,
        Action<bool> afterSubmit) : IOrganizationService
    {
        /// <summary>重送必須完全由讀取完成，第二筆提交直接拒絕。</summary>
        internal int SubmittedCount { get; private set; }

        /// <summary>將驗收的正式 SDK 查詢結果原樣交回匯入器。</summary>
        public Entity Retrieve(string name, Guid id, ColumnSet columns) => service.Retrieve(name, id, columns);

        /// <summary>以既有匯入器的教會及正式資料列範圍讀取。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query) => service.RetrieveMultiple(query);

        /// <summary>確認只含正式 Create 的交易，保存主鍵後才允許同步 SDK 入場。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is not ExecuteTransactionRequest transaction || SubmittedCount != 0 ||
                transaction.Requests.Any(child => child is not CreateRequest))
                throw new ReadbackFailure("unexpected member import write");
            beforeSubmit(transaction.Requests.Cast<CreateRequest>().Select(create => create.Target).ToArray());
            SubmittedCount++;
            try
            {
                var response = service.Execute(request);
                if (response is ExecuteTransactionResponse) afterSubmit(true);
                return response;
            }
            catch (FaultException<OrganizationServiceFault> error) when (error.Detail is ExecuteTransactionFault)
            {
                afterSubmit(false);
                throw;
            }
            catch (FaultException<ExecuteTransactionFault>)
            {
                afterSubmit(false);
                throw;
            }
        }

        /// <summary>驗收只允許以匯入交易建立會友。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>驗收只允許受控交易，不接受獨立更新。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>刪除由案例 owner 在精確回收流程處理。</summary>
        public void Delete(string name, Guid id) => throw new NotSupportedException();
        /// <summary>二十筆範本不建立獨立關聯。</summary>
        public void Associate(string name, Guid id, Relationship link, EntityReferenceCollection rows) => throw new NotSupportedException();
        /// <summary>資源回收由案例 owner 處理，本驗收轉接器不解除關聯。</summary>
        public void Disassociate(string name, Guid id, Relationship link, EntityReferenceCollection rows) => throw new NotSupportedException();
    }
}
