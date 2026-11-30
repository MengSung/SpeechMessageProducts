/*
檔案整體說明
目的與定位：重現 D365 9.1 的名額申請 Create 同步 PreOperation 帶入稽核欄位及建檔預設投影時，既有欄位守門錯誤拒絕合法請求的 F3 實機特徵。
主要流程：透過既有合成交易執行真實 SlotRequestPlugin；注入平台呼叫者身分與 SDK EntityReference，驗證有效租戶拿到核定產品池的名額。另以非預設狀態、組織不符、不完整投影與 caller 自填輸出證明守門在寫入前拒絕。
信任邊界與生命週期：各案擁有自己的合成資料與固定組織設定。合成交易在成功或拋錯時由既有 fixture 排空，驗證沒有留下活躍交易；不連線、不存取憑據，也不讓離線結果代替 D365 讀回。
失敗與驗證：正例以正式名額、結果與稽核參考未遭改寫為斷言；反例必須保留固定外掛錯誤、沒有業務寫入或配置發布。診斷測試另驗多欄拒絕固定標籤、敏感資料拒絕回顯與追蹤筆數上限。
*/
using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Dynamics.Platform.Plugins.ChannelPool;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.ChannelPool;

/// <summary>隔離驗證申請單平台稽核欄位與 caller 欄位之間的信任邊界。</summary>
public sealed class SlotRequestAuditFieldTests
{
    /// <summary>實機好管家回報 modifiedby 後拒絕。模擬由平台傳入的同一呼叫者 lookup，確認真外掛完成配發。</summary>
    [Fact]
    public void PlatformModifiedBy_DoesNotBlockAllocation()
    {
        var db = new PoolTransactionFixture();
        var channelId = db.AddChannel(1, product: "GoodButler");
        var request = PoolTransactionFixture.Request(db.AddTenant());
        var caller = Guid.NewGuid();
        var modifiedBy = new EntityReference("systemuser", caller);
        request["modifiedby"] = modifiedBy;

        var result = db.Execute(new SlotRequestPlugin(PoolTransactionFixture.Config), request, "construction",
            changeContext: context => context.SetupGet(row => row.UserId).Returns(caller));

        Assert.Equal(100000000, result.GetAttributeValue<OptionSetValue>("new_result").Value);
        Assert.Equal(channelId, result.GetAttributeValue<EntityReference>("new_channel").Id);
        var slot = Assert.Single(db.Rows.Where(row => row.LogicalName == "new_channelslot"));
        Assert.Equal(slot.Id, result.GetAttributeValue<EntityReference>("new_slot").Id);
        Assert.Same(modifiedBy, result.GetAttributeValue<EntityReference>("modifiedby"));
        Assert.Equal(0, db.ActiveTransactions);
    }


    /// <summary>重現 c121、b101 的完整平台預設投影，配發只用既有租戶資料，四欄保持原樣且交易排空。</summary>
    [Theory]
    [InlineData("goodshepherd20", "GoodShepherd2")]
    [InlineData("construction", "GoodButler")]
    public void PlatformCreateDefaults_PreserveAllocationAndProjection(string organization, string product)
    {
        var db = new PoolTransactionFixture();
        var channel = db.AddChannel(1, product: product);
        var tenant = db.AddTenant();
        var organizationId = Guid.NewGuid();
        var request = PoolTransactionFixture.Request(tenant);
        SetPlatformCreateDefaults(request, organizationId);
        var organizationReference = request["organizationid"];

        var result = db.Execute(new SlotRequestPlugin(PoolTransactionFixture.Config), request, organization,
            changeContext: context => context.SetupGet(row => row.OrganizationId).Returns(organizationId));

        Assert.Equal(100000000, result.GetAttributeValue<OptionSetValue>("new_result").Value);
        Assert.Equal(channel, result.GetAttributeValue<EntityReference>("new_channel").Id);
        var slot = Assert.Single(db.Rows.Where(row => row.LogicalName == "new_channelslot"));
        Assert.Equal(slot.Id, result.GetAttributeValue<EntityReference>("new_slot").Id);
        Assert.Equal(tenant, slot.GetAttributeValue<EntityReference>("new_tenant").Id);
        Assert.Same(organizationReference, result["organizationid"]);
        Assert.Null(result["modifiedonbehalfby"]);
        Assert.Equal(0, result.GetAttributeValue<OptionSetValue>("statecode").Value);
        Assert.Equal(1, result.GetAttributeValue<OptionSetValue>("statuscode").Value);
        Assert.Equal(0, db.ActiveTransactions);
    }

    /// <summary>逐筆變更實機投影中的型別、預設狀態、組織身分或欄位完整性，確認守門在業務寫入前拒絕。</summary>
    [Theory]
    [InlineData("state-value", "state")]
    [InlineData("status-value", "status")]
    [InlineData("status-type", "status")]
    [InlineData("organization-mismatch", "organization")]
    [InlineData("organization-key", "organization")]
    [InlineData("organization-wrong-type", "organization")]
    [InlineData("delegate", "modifiedonbehalfby")]
    [InlineData("partial", "status")]
    [InlineData("caller-slot", "slot")]
    public void PlatformCreateDefaults_RejectsNoncanonicalOrExtraInput(string change, string rejectedField)
    {
        var db = new PoolTransactionFixture();
        db.AddChannel(1);
        var request = PoolTransactionFixture.Request(db.AddTenant());
        var organizationId = Guid.NewGuid();
        SetPlatformCreateDefaults(request, organizationId);
        switch (change)
        {
            case "state-value": request["statecode"] = new OptionSetValue(1); break;
            case "status-value": request["statuscode"] = new OptionSetValue(2); break;
            case "status-type": request["statuscode"] = 1; break;
            case "organization-mismatch": request["organizationid"] = new EntityReference("organization", Guid.NewGuid()); break;
            case "organization-key":
                request.GetAttributeValue<EntityReference>("organizationid").KeyAttributes.Add("new_key", "synthetic");
                break;
            case "organization-wrong-type": request["organizationid"] = organizationId; break;
            case "delegate": request["modifiedonbehalfby"] = new EntityReference("systemuser", Guid.NewGuid()); break;
            case "partial": request.Attributes.Remove("modifiedonbehalfby"); break;
            case "caller-slot": request["new_slot"] = new EntityReference("new_channelslot", Guid.NewGuid()); break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }

        Assert.Throws<InvalidPluginExecutionException>(() =>
            db.Execute(new SlotRequestPlugin(PoolTransactionFixture.Config), request,
                changeContext: context => context.SetupGet(row => row.OrganizationId).Returns(organizationId)));

        Assert.Contains("F3 SlotRequestGuard=target-" + rejectedField, db.Traces);
        Assert.False(request.Contains("new_result"));
        Assert.Equal(0, db.BusinessWrites);
        Assert.Equal(0, db.ActiveTransactions);
    }

    /// <summary>以各測試自己的組織 ID 重現已讀回的 SDK 型別及預設值，資料在單案執行後清除。</summary>
    private static void SetPlatformCreateDefaults(Entity request, Guid organizationId)
    {
        request["modifiedonbehalfby"] = null;
        request["organizationid"] = new EntityReference("organization", organizationId);
        request["statecode"] = new OptionSetValue(0);
        request["statuscode"] = new OptionSetValue(1);
    }

    /// <summary>同名欄位帶其他使用者、另一實體或空 ID 都不能變成外掛認可的稽核欄位。</summary>
    [Theory]
    [InlineData("systemuser", false)]
    [InlineData("account", false)]
    [InlineData("systemuser", true)]
    public void InvalidModifiedBy_IsRejectedWithoutBusinessWrites(string logicalName, bool empty)
    {
        var db = new PoolTransactionFixture();
        var request = PoolTransactionFixture.Request(db.AddTenant());
        request["modifiedby"] = new EntityReference(logicalName, empty ? Guid.Empty : Guid.NewGuid());

        var error = Assert.Throws<InvalidPluginExecutionException>(() =>
            db.Execute(new SlotRequestPlugin(PoolTransactionFixture.Config), request));

        Assert.Equal("F3 invalid or conflicting pool state.", error.Message);
        Assert.Contains("F3 SlotRequestGuard=target-modifiedby", db.Traces);
        Assert.False(request.Contains("new_result"));
        Assert.Equal(0, db.BusinessWrites);
        Assert.Equal(0, db.ActiveTransactions);
    }

    /// <summary>核對四個已發布唯讀稽核欄位可共存，保留原值且不拿稽核時間作名額配發時間。</summary>
    [Fact]
    public void PlatformAuditFields_DoNotSupplyBusinessIdentityOrTime()
    {
        var db = new PoolTransactionFixture();
        db.AddChannel(1);
        var tenant = db.AddTenant();
        var request = PoolTransactionFixture.Request(tenant);
        var caller = Guid.NewGuid();
        var actor = new EntityReference("systemuser", caller);
        var auditTime = new DateTime(2026, 11, 26, 11, 55, 0, DateTimeKind.Utc);
        var operationTime = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
        request["modifiedby"] = actor;
        request["createdby"] = actor;
        request["modifiedon"] = auditTime;
        request["createdon"] = auditTime;

        var result = db.Execute(new SlotRequestPlugin(PoolTransactionFixture.Config), request,
            changeContext: context => context.SetupGet(row => row.UserId).Returns(caller));

        var slot = Assert.Single(db.Rows.Where(row => row.LogicalName == "new_channelslot"));
        Assert.Equal(100000000, result.GetAttributeValue<OptionSetValue>("new_result").Value);
        Assert.Equal(tenant, slot.GetAttributeValue<EntityReference>("new_tenant").Id);
        Assert.Equal(operationTime, slot.GetAttributeValue<DateTime>("new_allocatedon"));
        Assert.Same(actor, result.GetAttributeValue<EntityReference>("createdby"));
        Assert.Equal(auditTime, result.GetAttributeValue<DateTime>("createdon"));
        Assert.Equal(auditTime, result.GetAttributeValue<DateTime>("modifiedon"));
        Assert.Equal(0, db.ActiveTransactions);
    }

    /// <summary>注入錯誤型別或早於 D365 SQL 儲存範圍的時間，仍保留已知欄位守門及交易回滾。</summary>
    [Theory]
    [InlineData("createdon", false)]
    [InlineData("modifiedon", true)]
    public void InvalidAuditDate_IsRejectedWithoutBusinessWrites(string field, bool invalidDate)
    {
        var db = new PoolTransactionFixture();
        var request = PoolTransactionFixture.Request(db.AddTenant());
        request[field] = invalidDate ? DateTime.MinValue : "invalid-audit-date";

        Assert.Throws<InvalidPluginExecutionException>(() =>
            db.Execute(new SlotRequestPlugin(PoolTransactionFixture.Config), request));

        Assert.Contains("F3 SlotRequestGuard=target-" + field, db.Traces);
        Assert.False(request.Contains("new_result"));
        Assert.Equal(0, db.BusinessWrites);
        Assert.Equal(0, db.ActiveTransactions);
    }

    /// <summary>合格的 modifiedby 不允許 caller 夾帶伺服器才能產生的配置結果。</summary>
    [Fact]
    public void PlatformModifiedBy_WithCallerResult_IsRejected()
    {
        var db = new PoolTransactionFixture();
        var request = PoolTransactionFixture.Request(db.AddTenant());
        var caller = Guid.NewGuid();
        request["modifiedby"] = new EntityReference("systemuser", caller);
        request["new_result"] = new OptionSetValue(100000000);

        Assert.Throws<InvalidPluginExecutionException>(() =>
            db.Execute(new SlotRequestPlugin(PoolTransactionFixture.Config), request,
                changeContext: context => context.SetupGet(row => row.UserId).Returns(caller)));

        Assert.Equal(0, db.BusinessWrites);
        Assert.Equal(0, db.ActiveTransactions);
    }

    /// <summary>
    /// 在有效稽核資料後注入三個額外欄位，重現實機守門錯誤。每個可辨識欄位都有固定標籤；
    /// 未知欄名與欄值不洩漏，且沒有寫入、配置結果或未排空的交易。
    /// </summary>
    [Fact]
    public void RejectedTargetTracesAllRecognizedFieldsWithoutEchoingData()
    {
        var db = new PoolTransactionFixture();
        var request = PoolTransactionFixture.Request(db.AddTenant());
        var caller = Guid.NewGuid();
        request["modifiedby"] = new EntityReference("systemuser", caller);
        request["createdonbehalfby"] = new EntityReference("systemuser", Guid.NewGuid());
        request["timezoneruleversionnumber"] = 0;
        request["unpublished_fake_secret_field"] = "synthetic-marker-value";

        var error = Assert.Throws<InvalidPluginExecutionException>(() =>
            db.Execute(new SlotRequestPlugin(PoolTransactionFixture.Config), request, "construction",
                changeContext: context => context.SetupGet(row => row.UserId).Returns(caller)));

        Assert.Equal("F3 invalid or conflicting pool state.", error.Message);
        Assert.Contains("F3 SlotRequestGuard=target-createdonbehalfby", db.Traces);
        Assert.Contains("F3 SlotRequestGuard=target-timezone-rule", db.Traces);
        Assert.Contains("F3 SlotRequestGuard=target-unexpected", db.Traces);
        Assert.DoesNotContain(db.Traces, trace =>
            trace.Contains("unpublished_fake_secret_field") || trace.Contains("synthetic-marker-value"));
        Assert.False(request.Contains("new_result"));
        Assert.Equal(0, db.BusinessWrites);
        Assert.Equal(0, db.ActiveTransactions);
    }

    /// <summary>以十二個無效欄位注入過量 Target。僅記八筆固定細節與截斷標籤，照常拒絕整個交易。</summary>
    [Fact]
    public void RejectedTargetCapsDiagnosticDetails()
    {
        var db = new PoolTransactionFixture();
        var request = PoolTransactionFixture.Request(db.AddTenant());
        for (int index = 0; index < 12; index++)
            request["synthetic_field_" + index] = "not-for-trace";

        Assert.Throws<InvalidPluginExecutionException>(() =>
            db.Execute(new SlotRequestPlugin(PoolTransactionFixture.Config), request));

        Assert.Equal(8, db.Traces.Count(trace => trace == "F3 SlotRequestGuard=target-unexpected"));
        Assert.Contains("F3 SlotRequestGuard=target-rejection-limit", db.Traces);
        Assert.DoesNotContain(db.Traces, trace => trace.Contains("not-for-trace"));
        Assert.Equal(0, db.BusinessWrites);
        Assert.Equal(0, db.ActiveTransactions);
    }
}
