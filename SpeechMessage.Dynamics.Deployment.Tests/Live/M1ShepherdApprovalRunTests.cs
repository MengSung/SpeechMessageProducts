/*
檔案整體說明
目的與定位：驗證 M1 c001 審核單在機器預演、手機決定及清理間沿用同一權威事件。
主要功能與流程：每案使用個別暫存目錄與合成 SDK 資料，重開原寫前紀錄，驗證精確鍵查詢、不可覆寫、建立後待審證據與核准後的版本條件。
使用邊界與維護：無 D365、LINE 或 SQL 連線。測試用資料不含 token 或使用者資訊；暫存目錄只含本案生成的檔案，先關閉受測串流才逐檔刪除並釋放空目錄。
失敗與驗證：注入跨租戶、錯事件、重複列、錯決定人、漏版本及回合衝突；決定性斷言檢查未發布確認檔或未產生刪除候選。離線結果不構成手機或實機驗收。
*/
using System;
using System.IO;
using System.Linq;
using System.Threading;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護 M1 預演留下的待審記錄只能由同一回合確定送驗、決定與清理。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1ShepherdApprovalRunTests
{
    /// <summary>首次回覆須是唯一正式列；第二次須多一筆且第一筆未變，不能以換鍵或另一租戶補足。</summary>
    [Theory]
    [InlineData("pass")]
    [InlineData("version")]
    [InlineData("tenant")]
    [InlineData("cardinality")]
    [InlineData("replacement")]
    [InlineData("first-baseline")]
    [InlineData("first-tenant")]
    [InlineData("first-channel")]
    [InlineData("first-product")]
    [InlineData("first-outcome")]
    public void PhoneWebhookReplies_RequireTwoStableScopedRows(string fault)
    {
        using var scenario = new Scenario();
        var operation = scenario.Start();
        if (fault != "first-baseline") operation.RecordReplyBaseline(new EntityCollection());
        var first = Reply("wh-first");
        var second = Reply("wh-second");
        switch (fault)
        {
            case "first-tenant": first["new_tenant"] = new EntityReference("account", Guid.NewGuid()); break;
            case "first-channel": first["new_channelkey"] = "2012804966"; break;
            case "first-product": first["new_product"] = "GoodButler"; break;
            case "first-outcome": first["new_result"] = new OptionSetValue(-1); break;
        }
        if (fault.StartsWith("first-", StringComparison.Ordinal))
        {
            Assert.Throws<InvalidDataException>(() => operation.RecordFirstReply(new EntityCollection([first])));
            Assert.DoesNotContain(Directory.GetFiles(scenario.Root), path => path.EndsWith(".approval-reply-first.json", StringComparison.Ordinal));
            return;
        }
        operation.RecordFirstReply(new EntityCollection([first]));
        var rows = new EntityCollection([second, first]);
        switch (fault)
        {
            case "version": first.RowVersion = "20"; break;
            case "tenant": second["new_tenant"] = new EntityReference("account", Guid.NewGuid()); break;
            case "cardinality": rows.Entities.Remove(second); break;
            case "replacement": rows.Entities[1] = Reply("wh-replacement"); break;
        }
        if (fault == "pass")
        {
            var proof = operation.RecordSecondReply(rows);
            Assert.Equal("wh-first", proof.RequireCorrelation(scenario.Run, scenario.Organization, scenario.Tenant, "2012804957"));
            Assert.Throws<InvalidDataException>(() => proof.RequireCorrelation(Guid.NewGuid(), scenario.Organization, scenario.Tenant, "2012804957"));
            Assert.Throws<InvalidDataException>(() => proof.RequireCorrelation(scenario.Run, Guid.NewGuid(), scenario.Tenant, "2012804957"));
            Assert.Throws<InvalidDataException>(() => proof.RequireCorrelation(scenario.Run, scenario.Organization, Guid.NewGuid(), "2012804957"));
            Assert.Throws<InvalidDataException>(() => proof.RequireCorrelation(scenario.Run, scenario.Organization, scenario.Tenant, "2012804966"));
            first.RowVersion = "30";
            Assert.Throws<InvalidDataException>(() => operation.RequireReplyCleanup(rows));
        }
        else Assert.Throws<InvalidDataException>(() => operation.RecordSecondReply(rows));

        Entity Reply(string correlation)
        {
            var row = new Entity("new_sendrecord", Guid.NewGuid()) { RowVersion = "21" };
            row["new_sendrecordid"] = row.Id;
            row["new_tenant"] = new EntityReference("account", scenario.Tenant);
            row["new_product"] = "GoodShepherd2";
            row["new_channelkey"] = "2012804957";
            row["new_correlationid"] = correlation;
            row["new_batchkey"] = SendBatchKeys.Create("GoodShepherd2", "2012804957", scenario.Tenant, correlation, 0);
            row["new_batchindex"] = 0;
            row["new_batchcount"] = 1;
            row["new_recipientcount"] = 1;
            row["new_messagecount"] = 1;
            row["new_category"] = new OptionSetValue((int)MessageCategory.Transactional);
            row["new_result"] = new OptionSetValue((int)SendRecordOutcome.Accepted);
            row["new_attempts"] = 1;
            return row;
        }
    }

    /// <summary>寫前檔獨占發布，重開讀回同一正式事件的四個鍵；相同事件禁止再開始。</summary>
    [Fact]
    public void OriginalIntentSurvivesRestartAndPreventsNewCreate()
    {
        using var scenario = new Scenario();
        var original = scenario.Start();
        var restored = scenario.Restore();

        var request = original.Request();
        var query = restored.QueryEvent();
        Assert.Equal(scenario.Tenant, request.TenantId);
        Assert.Equal(scenario.Run, request.SubjectId);
        Assert.Equal(2, query.TopCount);
        Assert.Equal(LogicalOperator.And, query.Criteria.FilterOperator);
        Assert.Equal(4, query.Criteria.Conditions.Count);
        Assert.Equal(scenario.Tenant, Assert.Single(query.Criteria.Conditions, c => c.AttributeName == "new_tenantid").Values[0]);
        Assert.Equal(request.Type, Assert.Single(query.Criteria.Conditions, c => c.AttributeName == "new_type").Values[0]);
        Assert.Equal(request.SubjectEntity, Assert.Single(query.Criteria.Conditions, c => c.AttributeName == "new_subjectentity").Values[0]);
        Assert.Equal(scenario.Run.ToString("N"), Assert.Single(query.Criteria.Conditions, c => c.AttributeName == "new_subjectid").Values[0]);
        Assert.DoesNotContain("new_tokenhash", query.ColumnSet.Columns);
        Assert.ThrowsAny<IOException>(() => scenario.Start());
        Assert.Throws<InvalidDataException>(() =>
            M1ShepherdApprovalRun.Load(scenario.Root, scenario.Run, scenario.Organization, Guid.NewGuid(), scenario.Approver));
    }

    /// <summary>兩階段使用同一正式審核 ID、預期手機的 Contact 及當下版本，才發布條件刪除候選。</summary>
    [Fact]
    public void ConfirmedPendingThenApprovedYieldsOneExactDelete()
    {
        using var scenario = new Scenario();
        scenario.Start().ConfirmPending(scenario.Approval, scenario.Expires, scenario.Rows());
        var approved = scenario.Row(approved: true);
        Assert.Throws<InvalidDataException>(() => scenario.Restore().PrepareApprovedDelete(new EntityCollection([approved])));
        scenario.Restore().RecordFirstApproval(new EntityCollection([approved]));
        var delete = scenario.Restore().PrepareApprovedDelete(new EntityCollection([approved]));

        Assert.Equal(scenario.Approval, delete.Target.Id);
        Assert.Equal("new_approval", delete.Target.LogicalName);
        Assert.Equal(approved.RowVersion, delete.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, delete.ConcurrencyBehavior);
        Assert.Equal(3, Directory.GetFiles(scenario.Root).Length);
    }

    /// <summary>待審讀回有歧義時，保留寫前檔，拒絕確認或清理；無法以另一資料列補足。</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("page")]
    [InlineData("tenant")]
    [InlineData("subject")]
    [InlineData("id")]
    [InlineData("expiry")]
    [InlineData("decision")]
    public void PendingMismatchPreservesOnlyIntent(string fault)
    {
        using var scenario = new Scenario();
        var run = scenario.Start();
        var rows = scenario.Rows();
        var row = rows.Entities[0];
        switch (fault)
        {
            case "duplicate": rows.Entities.Add(scenario.Row()); break;
            case "page": rows.MoreRecords = true; break;
            case "tenant": row["new_tenantid"] = new EntityReference("account", Guid.NewGuid()); break;
            case "subject": row["new_subjectid"] = Guid.NewGuid().ToString("N"); break;
            case "id": row["new_approvalid"] = Guid.NewGuid(); break;
            case "expiry": row["new_expiresat"] = scenario.Expires.UtcDateTime.AddSeconds(1); break;
            case "decision": row["new_decidedby"] = new EntityReference("contact", scenario.Approver); break;
        }

        Assert.Throws<InvalidDataException>(() => run.ConfirmPending(scenario.Approval, scenario.Expires, rows));
        Assert.Single(Directory.GetFiles(scenario.Root));
        Assert.Throws<InvalidDataException>(() => run.PrepareApprovedDelete(scenario.Rows(approved: true)));
    }

    /// <summary>核准後遇到非預期決定者、時間、未更新的版本或第二筆資料，保留原證據供人工查明。</summary>
    [Theory]
    [InlineData("actor")]
    [InlineData("time")]
    [InlineData("version")]
    [InlineData("original-version")]
    [InlineData("second-write")]
    [InlineData("second-time")]
    public void AfterPhone_RejectsConflictingEvidence(string fault)
    {
        using var scenario = new Scenario();
        var run = scenario.Start();
        run.ConfirmPending(scenario.Approval, scenario.Expires, scenario.Rows());
        run.RecordFirstApproval(scenario.Rows(approved: true));
        var row = scenario.Row(approved: true);
        switch (fault)
        {
            case "actor": row["new_decidedby"] = new EntityReference("contact", Guid.NewGuid()); break;
            case "time": row["new_decidedat"] = scenario.Expires.UtcDateTime.AddSeconds(1); break;
            case "version": row.RowVersion = "invalid"; break;
            case "original-version": row.RowVersion = "71"; break;
            case "second-write": row.RowVersion = "73"; break;
            case "second-time": row["new_decidedat"] = scenario.Expires.UtcDateTime.AddMinutes(-5); break;
        }

        Assert.Throws<InvalidDataException>(() => run.PrepareApprovedDelete(new EntityCollection([row])));
        Assert.Equal(3, Directory.GetFiles(scenario.Root).Length);
    }

    /// <summary>每次測試只擁有自己的合成正式鍵、時鐘常值及清冊路徑，完全不共享遠端或行程資源。</summary>
    private sealed class Scenario : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("speechmessage-m1-approval-");
        /// <summary>本例的寫前根。</summary>
        internal string Root => directory.FullName;
        /// <summary>唯一測試回合與事件。</summary>
        internal Guid Run { get; } = Guid.NewGuid();
        /// <summary>本例獨立的組織正式識別。</summary>
        internal Guid Organization { get; } = Guid.NewGuid();
        /// <summary>本例唯一權威 c001 租戶。</summary>
        internal Guid Tenant { get; } = Guid.NewGuid();
        /// <summary>本例正式審核 ID。</summary>
        internal Guid Approval { get; } = Guid.NewGuid();
        /// <summary>核定手機的合成正式聯絡人。</summary>
        internal Guid Approver { get; } = Guid.NewGuid();
        /// <summary>固定整秒 UTC，便於檢查欄位投影。</summary>
        internal DateTimeOffset Expires { get; } = new(2027, 1, 4, 8, 0, 0, TimeSpan.Zero);

        /// <summary>保存原始紀錄，測試本人擁有權維持至清理。</summary>
        internal M1ShepherdApprovalRun Start() => M1ShepherdApprovalRun.Start(Root, Run, Organization, Tenant, Approver, CancellationToken.None);

        /// <summary>透過正式讀者模擬另一程序沿用安全純值。</summary>
        internal M1ShepherdApprovalRun Restore() => M1ShepherdApprovalRun.Load(Root, Run, Organization, Tenant, Approver);

        /// <summary>回傳一列的合成集合，對照實機同事件的 TopCount 查詢。</summary>
        internal EntityCollection Rows(bool approved = false) => new([Row(approved)]);

        /// <summary>分別生成待審與核准資料列，故障由 caller 局部注入。</summary>
        internal Entity Row(bool approved = false)
        {
            var row = new Entity("new_approval", Approval) { RowVersion = approved ? "72" : "71" };
            row["new_approvalid"] = Approval;
            row["new_tenantid"] = new EntityReference("account", Tenant);
            row["new_type"] = "m1_live";
            row["new_subjectentity"] = "new_approval";
            row["new_subjectid"] = Run.ToString("N");
            row["new_approverfeature"] = "m1_live_approvals";
            row["new_expiresat"] = Expires.UtcDateTime;
            row["statecode"] = new OptionSetValue(0);
            row["new_status"] = new OptionSetValue(approved ? 100000001 : 100000000);
            if (approved)
            {
                row["new_decidedby"] = new EntityReference("contact", Approver);
                row["new_decidedat"] = Expires.UtcDateTime.AddMinutes(-10);
            }
            return row;
        }

        /// <summary>只移除本例的檔案，若出現未預期子目錄則保留錯誤。</summary>
        public void Dispose()
        {
            foreach (var file in directory.EnumerateFiles()) file.Delete();
            directory.Delete();
        }
    }
}
