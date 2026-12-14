/*
檔案整體說明

目的與定位：提供 G3-0、G4-0、G5-0 逐鍵拒重、必要範圍 Lookup 與單教會精確清理的驗收。
主要流程：由版本庫固定清冊產生具名測項，先以共用執行層核對組織、操作鎖及 Published metadata，再送出
包含合成列、故障注入及反序清理的單一交易。拒絕必須對應指定請求，不能以其他請求失敗當作通過。
所有案例皆會送出寫入請求，即使同交易清理也須標為 D365WriteReadback，排除於唯讀篩選之外。
場地時段鎖另由有界的雙連線競爭案例核對提交、回滾及交易外清理。
使用邊界與維護：只對 goodshepherd20。測試資料僅使用保留且未使用的教會代碼，所有 Lookup 引用本案新主鍵；
平台 Channel 使用登錄中合成列，匿名問卷回答只用父問卷。並行與取消由共用執行層的鎖、期限及 SDK owner 控制。
失敗與生命週期：原請求不重送。若故障列意外建立，反序刪除仍在同一交易內完成；最後另以原主鍵確認零殘留。
合成列與 SDK 回應止於本案，計畫只在本機解析，無共用可變快取。離線測試只驗請求形狀及覆蓋，不算實機證據。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>逐階段執行明確具名的資料面驗收。組織及工作包 opt-in 由共用基底核對。</summary>
public sealed class PhaseDataReadbackTests(ITestOutputHelper output)
{
    private const string Organization = Gs2ReadbackTestBase.OrganizationName;
    private const string G3 = "G3-0";
    private const string G4 = "G4-0";
    private const string G5 = "G5-0";

    /// <summary>列舉第 11 階段 20 把鍵。</summary>
    public static TheoryData<string, string> G3Keys => Keys(G3);
    /// <summary>列舉第 12 階段平台 8 把鍵。</summary>
    public static TheoryData<string, string> G4Keys => Keys(G4);
    /// <summary>列舉第 13 階段 3 把鍵。</summary>
    public static TheoryData<string, string> G5Keys => Keys(G5);
    /// <summary>列舉第 11 階段 22 張表，包含借用父場地範圍的時段鎖。</summary>
    public static TheoryData<string> G3Tables => Tables(G3);
    /// <summary>列舉第 12 階段平台表，含全平台 Channel 快照。</summary>
    public static TheoryData<string> G4Tables => Tables(G4);
    /// <summary>列舉第 13 階段問卷表，匿名回答沿問卷繼承範圍。</summary>
    public static TheoryData<string> G5Tables => Tables(G5);

    /// <summary>每把 G3 鍵須 Active，並在指定重複列的索引返回拒絕。</summary>
    [Theory, MemberData(nameof(G3Keys)), Trait("Category", "LiveGS2"), Trait("Kind", "D365WriteReadback"), Trait("WP", G3)]
    public void G3_Key_Duplicate_Rejected(string table, string key) => VerifyKey(G3, table, key);

    /// <summary>每把 G4 鍵獨立驗收，其他付款鍵須保持不同，避免拒錯鍵仍通過。</summary>
    [Theory, MemberData(nameof(G4Keys)), Trait("Category", "LiveGS2"), Trait("Kind", "D365WriteReadback"), Trait("WP", G4)]
    public void G4_Key_Duplicate_Rejected(string table, string key) => VerifyKey(G4, table, key);

    /// <summary>每把 G5 鍵以同交易合成問卷驗拒重，驗後原主鍵須消失。</summary>
    [Theory, MemberData(nameof(G5Keys)), Trait("Category", "LiveGS2"), Trait("Kind", "D365WriteReadback"), Trait("WP", G5)]
    public void G5_Key_Duplicate_Rejected(string table, string key) => VerifyKey(G5, table, key);

    /// <summary>驗 G3 教會或父場地的必要 Lookup，另測少該欄的請求。</summary>
    [Theory, MemberData(nameof(G3Tables)), Trait("Category", "LiveGS2"), Trait("Kind", "D365WriteReadback"), Trait("WP", G3)]
    public void G3_Tenant_Lookup_Required(string table) => VerifyScope(G3, table);

    /// <summary>驗 G4 教會或 Channel 的必要 Lookup，另測少該欄的請求。</summary>
    [Theory, MemberData(nameof(G4Tables)), Trait("Category", "LiveGS2"), Trait("Kind", "D365WriteReadback"), Trait("WP", G4)]
    public void G4_Tenant_Lookup_Required(string table) => VerifyScope(G4, table);

    /// <summary>驗 G5 教會或父問卷的必要 Lookup，另測少該欄的請求。</summary>
    [Theory, MemberData(nameof(G5Tables)), Trait("Category", "LiveGS2"), Trait("Kind", "D365WriteReadback"), Trait("WP", G5)]
    public void G5_Tenant_Lookup_Required(string table) => VerifyScope(G5, table);

    /// <summary>兩筆借用同時競爭同一已發布場地時段鍵。須有一勝一敗、敗方無部分提交且全部候選入清理回執。</summary>
    [G3ReadbackFact, Trait("Category", "LiveGS2"), Trait("Kind", "D365WriteReadback"), Trait("WP", G3)]
    public void Venue_SlotLock_Overlap_Rejected() => Gs2ReadbackTestBase.Run(Organization, probe =>
    {
        var operation = probe.ExecuteVenueSlotRace();
        output.WriteLine("One booking committed with both slots, the losing transaction rolled back, and all fixture IDs are absent. Evidence: {0}", operation);
    }, G3);

    /// <summary>以行事曆兩個獨立主鍵確認先刪一教會時另一方仍在。</summary>
    [Fact, Trait("Category", "LiveGS2"), Trait("Kind", "D365WriteReadback"), Trait("WP", G3)]
    public void G3_TestTenant_Cleanup_ExactlyThisTenant() => VerifyCleanup(G3, "new_calendarevent");

    /// <summary>以帳期兩個獨立主鍵確認先刪一教會時另一方仍在。</summary>
    [Fact, Trait("Category", "LiveGS2"), Trait("Kind", "D365WriteReadback"), Trait("WP", G4)]
    public void G4_TestTenant_Cleanup_ExactlyThisTenant() => VerifyCleanup(G4, "new_billingperiod");

    /// <summary>以問卷兩個獨立主鍵確認先刪一教會時另一方仍在。</summary>
    [Fact, Trait("Category", "LiveGS2"), Trait("Kind", "D365WriteReadback"), Trait("WP", G5)]
    public void G5_TestTenant_Cleanup_ExactlyThisTenant() => VerifyCleanup(G5, "new_survey");

    /// <summary>僅載入固定清冊，以實體與鍵名列出每個驗收案例。</summary>
    private static TheoryData<string, string> Keys(string workPackage)
    {
        var data = new TheoryData<string, string>();
        foreach (var table in PhaseReadbackFixtures.Load(workPackage).Entities)
        foreach (var key in table.Keys)
            data.Add(table.LogicalName, key.LogicalName);
        return data;
    }

    /// <summary>僅從固定清冊選擇受測的表，避免任意實體名稱觸發資料測試。</summary>
    private static TheoryData<string> Tables(string workPackage)
    {
        var data = new TheoryData<string>();
        foreach (var table in PhaseReadbackFixtures.Load(workPackage).Entities)
            data.Add(table.LogicalName);
        return data;
    }

    /// <summary>確認唯一 Active 鍵與精確欄集合，再送出正向及衝突列，最後沿正式主鍵確認無殘留。</summary>
    private void VerifyKey(string wp, string table, string key) => Gs2ReadbackTestBase.Run(Organization, probe =>
    {
        var schema = PhaseReadbackFixtures.Load(wp);
        var expected = schema.Entities.Single(entity => entity.LogicalName == table).Keys.Single(item => item.LogicalName == key);
        var active = Assert.Single(probe.ReadMetadata(table).Keys.Where(item => item.LogicalName == key));
        Assert.NotEqual(Guid.Empty, active.MetadataId.GetValueOrDefault());
        Assert.Equal(EntityKeyIndexStatus.Active, active.EntityKeyIndexStatus);
        Assert.Equal(expected.Attributes.Order(StringComparer.Ordinal), active.KeyAttributes.Order(StringComparer.Ordinal));
        var test = PhaseReadbackFixtures.Duplicate(schema, table, expected, probe.FindUnusedTenantCodes(1)[0]);
        probe.ExecuteSelfCleaning(test.Rows, test.Transaction,
            _ => throw new InvalidOperationException("Duplicate alternate key was accepted."),
            failure => G2ReadbackTests.IsDuplicateFault(failure, test.Observation), extendedPhaseFixture: true);
        output.WriteLine("Active {0} ({1}); rejected duplicate at request {2}; exact IDs absent.",
            key, string.Join(",", active.KeyAttributes), test.Observation);
    }, wp);

    /// <summary>查核 ApplicationRequired、目標與限制刪除後另送故障列，確保中繼資料需求與 SDK 拒絕皆有證據。</summary>
    private void VerifyScope(string wp, string table) => Gs2ReadbackTestBase.Run(Organization, probe =>
    {
        var schema = PhaseReadbackFixtures.Load(wp);
        var entity = schema.Entities.Single(item => item.LogicalName == table);
        var field = PhaseReadbackFixtures.Scope(table);
        var expected = entity.Fields.Single(item => item.LogicalName == field);
        var metadata = probe.ReadMetadata(table);
        var lookup = Assert.IsType<LookupAttributeMetadata>(
            Assert.Single(metadata.Attributes.Where(item => item.LogicalName == field)));
        Assert.Equal(entity.OwnershipType, metadata.OwnershipType.ToString());
        Assert.Equal(entity.Audit, metadata.IsAuditEnabled?.Value);
        Assert.NotEqual(Guid.Empty, lookup.MetadataId.GetValueOrDefault());
        Assert.True(expected.Required && lookup.IsValidForCreate == true);
        Assert.Equal(AttributeRequiredLevel.ApplicationRequired, lookup.RequiredLevel.Value);
        Assert.Equal(new[] { expected.Target }, lookup.Targets);
        if (entity.Audit) Assert.True(lookup.IsAuditEnabled?.Value == true);
        var relationship = Assert.Single(metadata.ManyToOneRelationships.Where(item =>
            item.ReferencingEntity == table && item.ReferencingAttribute == field));
        Assert.Equal(expected.Target, relationship.ReferencedEntity);
        Assert.Equal(CascadeType.Restrict, relationship.CascadeConfiguration.Delete);
        var test = PhaseReadbackFixtures.MissingScope(schema, table, probe.FindUnusedTenantCodes(1)[0]);
        probe.ExecuteSelfCleaning(test.Rows, test.Transaction,
            _ => throw new InvalidOperationException("SDK accepted the missing required scope lookup."),
            failure => IsRequiredScopeFault(failure, test.Observation, field), extendedPhaseFixture: true);
        output.WriteLine("Required {0}.{1}; rejected missing lookup at request {2}; exact IDs absent.", table, field, test.Observation);
    }, wp);

    /// <summary>只接受預定索引的具名必填查閱拒絕或正式教會守門，通用 InvalidArgument 不算。</summary>
    internal static bool IsRequiredScopeFault(Exception error, int index, string field) =>
        error is FaultException<OrganizationServiceFault> { Detail: ExecuteTransactionFault fault } &&
        fault.FaultedRequestIndex == index && (HasMissingScope(fault.Message, field) || HasMissingScope(fault.InnerFault?.Message, field));

    /// <summary>以固定欄名與缺值語意比對，或使用已發佈的教會查閱守門既有訊息。</summary>
    private static bool HasMissingScope(string? message, string field) =>
        message is not null &&
        (message.Contains(field, StringComparison.OrdinalIgnoreCase) &&
         (message.Contains("required", StringComparison.OrdinalIgnoreCase) || message.Contains("必填", StringComparison.Ordinal)) ||
         field == "new_tenantid" && message.Contains("A valid tenant reference is required and cannot be changed.", StringComparison.Ordinal));

    /// <summary>在第一方精確刪除之後，確認依原主鍵讀回的唯一子列仍屬另一方。</summary>
    private void VerifyCleanup(string wp, string table) => Gs2ReadbackTestBase.Run(Organization, probe =>
    {
        var test = PhaseReadbackFixtures.Cleanup(PhaseReadbackFixtures.Load(wp), table, probe.FindUnusedTenantCodes(2));
        var other = test.Rows.Last();
        probe.ExecuteSelfCleaning(test.Rows, test.Transaction, response =>
        {
            var replies = Assert.IsType<ExecuteTransactionResponse>(response).Responses;
            Assert.Equal(test.Transaction.Requests.Count, replies.Count);
            var readback = Assert.IsType<RetrieveMultipleResponse>(replies[test.Observation]).EntityCollection;
            Assert.False(readback.MoreRecords);
            var retained = Assert.Single(readback.Entities);
            Assert.Equal(other.LogicalName, retained.LogicalName);
            Assert.Equal(other.Id, retained.Id);
            Assert.Equal(other.GetAttributeValue<EntityReference>("new_tenantid"), retained.GetAttributeValue<EntityReference>("new_tenantid"));
        }, extendedPhaseFixture: true);
        output.WriteLine("Other tenant retained its exact {0} row until its own cleanup; all fixture IDs absent.", table);
    }, wp);
}
