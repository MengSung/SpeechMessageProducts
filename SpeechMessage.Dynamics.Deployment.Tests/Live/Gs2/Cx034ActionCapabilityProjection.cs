/*
檔案整體說明
目的與定位：將 CX-034 核定範圍的 OptionMetadata 及登錄身分轉成安全診斷證據。
主要流程：逐欄以穩定整數比對 F12 使用的公開參照值，只有同一份 OptionMetadata 的 1033
標籤也精確吻合時才標為已核對。保留未知整數與型態，不把未知翻譯、顯示順位或任意文字
當成語意依據。登錄識別只接受相同範圍、原文及非空正式 GUID，大小寫變體與歧義均另外標記。
使用邊界與維護：本檔無 SDK 呼叫、寫入、檔案、角色或權限配置內容。回傳只含診斷常數和
正式 ID、數值。單次呼叫建立有界投影，不保存 SDK 標籤或資料列；沒有快取、背景資源或憑證。
驗證：以合成 OptionMetadata 與登錄列注入錯型別、同值重複、翻譯漂移、別名和未探索值。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>純值證據轉換，判定欄形及識別的可證程度，不作部署判定。</summary>
internal static class Cx034ActionCapabilityProjection
{
    private const int ReferenceLanguage = 1033;
    private const int MaximumOptions = 32;

    /// <summary>欄位固定邏輯身分，呼叫端只對這四個項目發出 RetrieveAttribute。</summary>
    internal sealed record ChoiceField(string Entity, string Attribute);

    /// <summary>ReferenceMeaning 是公開參照語意，VerifiedMeaning 只有值和標籤皆對應才會填入。</summary>
    internal sealed record ChoiceValue(int Value, Guid? OptionId, string? ReferenceMeaning, string? VerifiedMeaning, string State);

    /// <summary>保留欄身分及完整有界選項摘要。未提供選項或權限故障時保存固定狀態。</summary>
    internal sealed record ChoiceEvidence(string Entity, string Attribute, Guid? AttributeId, string State,
        IReadOnlyList<ChoiceValue> Options, string? SdkFaultCode = null);

    /// <summary>精確身分證據，非唯一或大小寫不符時不輸出列 ID。</summary>
    internal sealed record RegistrationIdentity(int ObservedCount, string State, Guid? Id = null);

    /// <summary>每次回傳封閉欄位清單，呼叫端無法擴張至其他查詢。</summary>
    internal static IReadOnlyList<ChoiceField> Fields() =>
    [
        new("customapi", "bindingtype"), new("customapi", "allowedcustomprocessingsteptype"),
        new("customapirequestparameter", "type"), new("customapiresponseproperty", "type")
    ];

    /// <summary>只保留 9.1 探測用的固定錯誤分類和十六進位代碼，不攜帶 fault 本文。</summary>
    internal static ChoiceEvidence SdkFault(ChoiceField field, int code) =>
        new(field.Entity, field.Attribute, null, "SdkFault", [], FormattableString.Invariant($"{unchecked((uint)code):X8}"));

    /// <summary>核對同一屬性的發佈後選項，並標記未知值、沒有對照語言，以及未讀到的必要參照。</summary>
    internal static ChoiceEvidence Project(ChoiceField field, AttributeMetadata? metadata)
    {
        var reference = ReferenceOptions(field);
        if (metadata is not PicklistAttributeMetadata { MetadataId: { } attributeId, OptionSet.Options: { } options } ||
            attributeId == Guid.Empty || metadata.LogicalName != field.Attribute || metadata.EntityLogicalName != field.Entity)
            return new(field.Entity, field.Attribute, null, "MissingOrInvalidMetadata", []);
        if (options.Count is < 1 or > MaximumOptions ||
            options.Any(option => option?.Value is null) ||
            options.Select(option => option.Value).Distinct().Count() != options.Count)
            return new(field.Entity, field.Attribute, attributeId, "MissingDuplicateOrExcessOptionValues", []);

        var output = new List<ChoiceValue>(options.Count + reference.Length);
        var observed = new HashSet<int>();
        foreach (var option in options)
        {
            var value = option.Value!.Value;
            _ = observed.Add(value);
            var approved = reference.SingleOrDefault(entry => entry.Code == value);
            var id = option.MetadataId == Guid.Empty ? null : option.MetadataId;
            if (approved.Meaning is null)
            {
                output.Add(new(value, id, null, null, "UnknownValue"));
                continue;
            }
            var labels = option.Label?.LocalizedLabels;
            if (labels is null || labels.Count > 64)
            {
                output.Add(new(value, id, approved.Meaning, null, "ReferenceLabelUnavailable"));
                continue;
            }
            var english = labels.Where(label => label?.LanguageCode == ReferenceLanguage).ToArray();
            var matched = english is [{ Label: var label }] && string.Equals(label, approved.Label, StringComparison.Ordinal);
            var state = matched ? "VerifiedValueAndLabel" : english.Length == 0 ? "ReferenceLabelUnavailable" : "ReferenceLabelMismatch";
            output.Add(new(value, id, approved.Meaning, matched ? approved.Meaning : null, state));
        }
        foreach (var expected in reference.Where(entry => !observed.Contains(entry.Code)))
            output.Add(new(expected.Code, null, expected.Meaning, null, "NotObserved"));
        return new(field.Entity, field.Attribute, attributeId, "Observed", output.OrderBy(value => value.Value).ToArray());
    }

    /// <summary>
    /// 僅映射 F12 候選實際需要的公開參照名稱。數字或顯示名單獨吻合皆不足以核對伺服器形狀。
    /// </summary>
    /// <see href="https://learn.microsoft.com/power-apps/developer/data-platform/webapi/reference/customapi"/>
    /// <see href="https://learn.microsoft.com/power-apps/developer/data-platform/webapi/reference/customapirequestparameter"/>
    /// <see href="https://learn.microsoft.com/power-apps/developer/data-platform/webapi/reference/customapiresponseproperty"/>
    private static (int Code, string? Meaning, string Label)[] ReferenceOptions(ChoiceField field) => field switch
    {
        { Entity: "customapi", Attribute: "bindingtype" } => [(0, "Global", "Global")],
        { Entity: "customapi", Attribute: "allowedcustomprocessingsteptype" } => [(0, "None", "None")],
        { Entity: "customapirequestparameter" or "customapiresponseproperty", Attribute: "type" } =>
        [
            (0, "Boolean", "Boolean"), (1, "DateTime", "DateTime"), (5, "EntityReference", "EntityReference"),
            (7, "Integer", "Integer"), (10, "String", "String"), (12, "Guid", "Guid")
        ],
        _ => throw new InvalidOperationException("Unapproved CX-034 evidence field.")
    };

    /// <summary>用固定名稱和回應正式身分建立結果。額外、錯名或非唯一列只回固定狀態。</summary>
    internal static RegistrationIdentity Identity(EntityCollection rows, string entity, string nameField, string expectedName)
    {
        if (rows.MoreRecords || rows.Entities.Count > 1) return new(rows.Entities.Count, "Ambiguous");
        if (rows.Entities.Count == 0) return new(0, "NotFound");
        var row = rows.Entities[0];
        if (row.LogicalName != entity || row.Id == Guid.Empty || !row.Attributes.TryGetValue(nameField, out var value) || value is not string name)
            return new(1, "InvalidIdentity");
        if (!string.Equals(name, expectedName, StringComparison.Ordinal))
            return new(1, string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase) ? "NameCaseMismatch" : "OutOfScope");
        return new(1, "ExactIdentity", row.Id);
    }
}

/// <summary>驗證取證邊界，不建立連線或呼叫實機測試。</summary>
public sealed class Cx034ActionCapabilityProjectionTests
{
    /// <summary>六個 F12 型別同時核對數值與參照語系，其他選項和缺值如實標明。</summary>
    [Theory]
    [InlineData("customapirequestparameter")]
    [InlineData("customapiresponseproperty")]
    public void TypeValues_Are_Verified_By_Value_And_Exact_Reference_Label(string entity)
    {
        var field = new Cx034ActionCapabilityProjection.ChoiceField(entity, "type");
        var metadata = Metadata(field, (12, "Guid", 1033), (10, "String", 1033), (99, "合成未知內容", 1028),
            (0, "Boolean", 1033), (5, "EntityReference", 1033), (7, "Integer", 1033), (1, "DateTime", 1033));
        var result = Cx034ActionCapabilityProjection.Project(field, metadata);
        Assert.Equal("0,1,5,7,10,12,99", string.Join(',', result.Options.Select(option => option.Value)));
        Assert.Equal("Boolean,DateTime,EntityReference,Integer,String,Guid,",
            string.Join(',', result.Options.Select(option => option.VerifiedMeaning)));
        Assert.Equal("UnknownValue", result.Options[^1].State);
        Assert.DoesNotContain("合成未知內容", System.Text.Json.JsonSerializer.Serialize(result), StringComparison.Ordinal);
    }

    /// <summary>即使其他數字的標籤看似正確，無有效 1033 核對或數字不同仍為未知。</summary>
    [Theory]
    [InlineData("bindingtype", "Global")]
    [InlineData("allowedcustomprocessingsteptype", "None")]
    public void Option_Labels_Do_Not_Override_Value_Or_Reference_Language(string attribute, string approved)
    {
        var field = new Cx034ActionCapabilityProjection.ChoiceField("customapi", attribute);
        var checks = Cx034ActionCapabilityProjection.Project(field, Metadata(field, (0, approved, 1028), (1, approved, 1033)));
        Assert.Equal("ReferenceLabelUnavailable", checks.Options[0].State);
        Assert.Equal("UnknownValue", checks.Options[1].State);
        Assert.All(checks.Options, row => Assert.Null(row.VerifiedMeaning));
        Assert.Equal("ReferenceLabelMismatch", Assert.Single(Cx034ActionCapabilityProjection.Project(field,
            Metadata(field, (0, "changed", 1033))).Options).State);
        Assert.Equal("NotObserved", Cx034ActionCapabilityProjection.Project(field, Metadata(field, (1, approved, 1033))).Options[0].State);
    }

    /// <summary>重複整數和錯欄 Metadata 不形成部分成功證據。</summary>
    [Fact]
    public void Rejects_Duplicate_Option_Values_And_Foreign_Attribute()
    {
        var field = new Cx034ActionCapabilityProjection.ChoiceField("customapi", "bindingtype");
        Assert.Empty(Cx034ActionCapabilityProjection.Project(field, Metadata(field, (0, "Global", 1033), (0, "duplicate", 1033))).Options);
        Assert.Equal("MissingOrInvalidMetadata", Cx034ActionCapabilityProjection.Project(field,
            Metadata(field with { Attribute = "different" }, (0, "Global", 1033))).State);
    }

    /// <summary>同名精確正式列才曝光 ID，別名、大小寫漂移及歧義都保留固定狀態。</summary>
    [Fact]
    public void Only_Exact_Scoped_Registration_Id_Is_Reported()
    {
        var id = Guid.NewGuid();
        const string name = "new_F12ReserveAccount";
        Entity Row(string value) => new("sdkmessage", id) { ["name"] = value };
        Cx034ActionCapabilityProjection.RegistrationIdentity Project(params Entity[] rows) =>
            Cx034ActionCapabilityProjection.Identity(new(rows), "sdkmessage", "name", name);
        Assert.Equal(id, Project(Row(name)).Id);
        Assert.Equal("NameCaseMismatch", Project(Row("new_f12reserveaccount")).State);
        Assert.Null(Project(Row("new_f12reserveaccount")).Id);
        Assert.Equal("OutOfScope", Project(Row("new_foreign")).State);
        Assert.Null(Project(Row(name), Row(name)).Id);
    }

    /// <summary>合成完整取證，只准單欄 metadata 和白名單等值查詢，輸出不能包含權限名、外掛參照名或 fault 本文。</summary>
    [Fact]
    public void Capture_Uses_Only_Scoped_Reads_And_Projects_No_Sensitive_Text()
    {
        var directory = Directory.CreateTempSubdirectory("cx034-evidence-");
        try
        {
            var sdk = new EvidenceService();
            var verifier = new Gs2ReadbackTestBase(sdk, directory.FullName, default);
            var text = File.ReadAllText(verifier.CaptureF12RegistrationCapability());
            Assert.Equal(4, sdk.OptionsRead);
            Assert.Equal(14, sdk.NamedQueries);
            Assert.Equal(0, sdk.Writes);
            Assert.Contains("SdkFault", text, StringComparison.Ordinal);
            Assert.Contains("80040237", text, StringComparison.Ordinal);
            Assert.Contains(sdk.PluginTypeId.ToString("D"), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(EvidenceService.SyntheticPrivate, text, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>只答應與真取證相同的查詢欄、條件、讀回旗標和上限，其他 SDK 訊息一律失敗。</summary>
    private sealed class EvidenceService : SchemaMetadataTests.MetadataService
    {
        internal const string SyntheticPrivate = "synthetic-sensitive-test-value";
        private const string Canonical = "new_F12ReserveAccount";
        internal Guid PluginTypeId { get; } = Guid.NewGuid();
        internal int OptionsRead { get; private set; }
        internal int NamedQueries { get; private set; }

        /// <summary>強制四個固定已發布單欄請求，並注入包含敏感本文的具型別 SDK 錯誤。</summary>
        public override OrganizationResponse Execute(OrganizationRequest request)
        {
            var retrieve = Assert.IsType<RetrieveAttributeRequest>(request);
            Assert.False(retrieve.RetrieveAsIfPublished);
            var expected = Cx034ActionCapabilityProjection.Fields()[OptionsRead++];
            Assert.Equal(expected.Entity, retrieve.EntityLogicalName);
            Assert.Equal(expected.Attribute, retrieve.LogicalName);
            if (expected.Entity == "customapirequestparameter")
                throw new FaultException<OrganizationServiceFault>(
                    new() { ErrorCode = unchecked((int)0x80040237), Message = SyntheticPrivate }, SyntheticPrivate);
            return new RetrieveAttributeResponse
                { Results = { ["AttributeMetadata"] = Metadata(expected, (0, "合成對照", 1028)) } };
        }

        /// <summary>結構和權限的固定等值查詢之外不讀角色、使用者、外掛設定或業務資料。</summary>
        public override EntityCollection RetrieveMultiple(QueryBase request)
        {
            NamedQueries++;
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal(2, query.TopCount);
            Assert.False(query.ColumnSet.AllColumns);
            var condition = Assert.Single(query.Criteria.Conditions);
            var key = Assert.Single(condition.Values);
            Assert.Equal(ConditionOperator.Equal, condition.Operator);
            if (query.EntityName == "privilege")
            {
                Assert.Equal("name", condition.AttributeName);
                Assert.Equal(SyntheticPrivate, key);
                Assert.Equal("name", Assert.Single(query.ColumnSet.Columns));
                return new([new Entity("privilege", Guid.NewGuid()) { ["name"] = SyntheticPrivate }]);
            }
            if (query.EntityName == "plugintype")
            {
                Assert.Equal("plugintypeid", condition.AttributeName);
                Assert.Equal(PluginTypeId, key);
                Assert.Equal("plugintypeid", Assert.Single(query.ColumnSet.Columns));
                return new([new Entity("plugintype", PluginTypeId)]);
            }
            Assert.True(query.EntityName is "sdkmessage" or "customapi");
            Assert.Equal(query.EntityName == "sdkmessage" ? "name" : "uniquename", condition.AttributeName);
            var name = Assert.IsType<string>(key);
            Assert.Contains(name, F12ParentActionDeployment.NamesToInspect());
            if (query.EntityName == "sdkmessage")
            {
                Assert.Equal("name", Assert.Single(query.ColumnSet.Columns));
                return name == Canonical ? new([new Entity("sdkmessage", Guid.NewGuid()) { ["name"] = name }]) : new();
            }
            Assert.Equal("executeprivilegename,isfunction,plugintypeid,uniquename",
                string.Join(',', query.ColumnSet.Columns.Order(StringComparer.Ordinal)));
            return name == Canonical ? new([new Entity("customapi", Guid.NewGuid())
            {
                ["uniquename"] = name, ["isfunction"] = false, ["executeprivilegename"] = SyntheticPrivate,
                ["plugintypeid"] = new EntityReference("plugintype", PluginTypeId) { Name = SyntheticPrivate }
            }]) : new();
        }
    }

    /// <summary>在各測試獨占的合成 SDK 物件上建立正式屬性形狀，無服務或資料列寫入。</summary>
    private static PicklistAttributeMetadata Metadata(Cx034ActionCapabilityProjection.ChoiceField field,
        params (int Value, string Label, int Language)[] options)
    {
        var metadata = new PicklistAttributeMetadata { LogicalName = field.Attribute, MetadataId = Guid.NewGuid(), OptionSet = new() };
        SchemaMetadataTests.MetadataService.SetResponse(metadata, "EntityLogicalName", field.Entity);
        foreach (var (value, label, language) in options)
            metadata.OptionSet.Options.Add(new OptionMetadata(new Label(label, language), value));
        return metadata;
    }
}
