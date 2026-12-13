/*
檔案整體說明
目的與定位：驗證 G3-3 服事名額 D365 結構比較器不會把欄位名稱存在誤當成已發布契約相符。
主要功能與流程：以 2026-12-08 phase 11 已發布讀回及版控 phase 11 規格的兩張表建立合成 metadata 快照，
再注入主鍵、主名稱、擁有權、稽核、欄型、長度、必填層級、Lookup 目標、日期行為、Choice 值、鍵序與 RowVersion 漂移。
使用邊界與維護：測試只使用記憶體中的唯讀 metadata 值，不建立 Dataverse SDK、連線或資料列，不呼叫 LINE 或 F4。
通過只表示比較器的離線 fail-closed 規則正確，不代表 D365 寫入、交易外掛、排程或實機驗收完成。
資源與驗證：測試資料為方法區域內純值，無長生命週期狀態、外部資源或背景工作；決定性斷言核對缺項及唯一完整形狀通過。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>保護服事排班資料端只在結構與交易能力均被明確證明後才可啟用。</summary>
public sealed class D365ServiceTransactionCapabilityTests
{
    private static readonly IReadOnlyList<string> WrongLookupTargets = Array.AsReadOnly(new[] { "contact" });
    private static readonly IReadOnlyList<int> WrongChoiceOptions = Array.AsReadOnly(new[] { 100000000, 100000001 });

    /// <summary>目前已發布表鍵不足以證明原事件／Channel 關聯及同交易派送 outbox。</summary>
    [Fact]
    public void PublishedPhase11Shape_FailsClosedWithoutOperationAndTransactionEvidence()
    {
        var missing = D365ServiceTransactionCapability.FindMissing(PublishedPhase11Shape(), false, false);

        Assert.Equal(2, missing.Count);
        Assert.Contains("original-operation-channel-correlation:unverified", missing);
        Assert.Contains("slot-receipt-outbox-atomic-transaction:unverified", missing);
    }

    /// <summary>RowVersion 不支援、錯誤鍵欄序或停用索引均不得通過正式交易前置。</summary>
    [Fact]
    public void Candidate_RejectsConcurrencyAndAlternateKeyMismatch()
    {
        var shape = CompleteCandidateShape();
        var slot = shape["new_serviceslot"];
        shape["new_serviceslot"] = slot with
        {
            SupportsOptimisticConcurrency = false,
            Keys = [new D365ServiceKeyShape("new_ak_serviceslot",
                ["new_serviceroleid", "new_seq", "new_servicescheduleid"], false)]
        };

        var missing = D365ServiceTransactionCapability.FindMissing(shape, true, true);

        Assert.Contains("new_serviceslot:rowversion", missing);
        Assert.Contains("new_serviceslot.new_ak_serviceslot:key-attributes", missing);
        Assert.Contains("new_serviceslot.new_ak_serviceslot:key-not-active", missing);
    }

    /// <summary>Published 表的主鍵、主名稱、擁有權、稽核及欄位細節任何漂移都應阻止後續資料列操作。</summary>
    [Theory]
    [InlineData("primary-id", "new_serviceslot:primary-id")]
    [InlineData("primary-name", "new_serviceslot:primary-name")]
    [InlineData("ownership", "new_serviceslot:ownership")]
    [InlineData("entity-audit", "new_serviceslot:audit")]
    [InlineData("field-audit", "new_serviceslot.new_seq:audit")]
    [InlineData("string-length", "new_serviceslot.new_name:max-length:100")]
    [InlineData("required-level", "new_serviceslot.new_seq:required:ApplicationRequired")]
    [InlineData("lookup-target", "new_serviceslot.new_tenantid:lookup-target")]
    [InlineData("datetime-behavior", "new_serviceslot.new_confirmedon:datetime-format")]
    [InlineData("choice-values", "new_slotcandidate.new_reply:choice-options")]
    [InlineData("range", "new_slotcandidate.new_rank:range")]
    [InlineData("duplicate-key", "new_serviceslot.new_ak_serviceslot:key")]
    public void Candidate_RejectsPublishedMetadataDrift(string mismatch, string expectedBlocker)
    {
        var shape = CompleteCandidateShape();
        var slot = shape["new_serviceslot"];
        var candidate = shape["new_slotcandidate"];

        switch (mismatch)
        {
            case "primary-id": shape["new_serviceslot"] = slot with { PrimaryIdAttribute = "new_wrongid" }; break;
            case "primary-name": shape["new_serviceslot"] = slot with { PrimaryNameAttribute = "new_wrongname" }; break;
            case "ownership": shape["new_serviceslot"] = slot with { OwnershipType = OwnershipTypes.OrganizationOwned }; break;
            case "entity-audit": shape["new_serviceslot"] = slot with { IsAuditEnabled = false }; break;
            case "field-audit": shape["new_serviceslot"] = WithAttribute(slot, "new_seq",
                slot.Attributes["new_seq"] with { IsAuditEnabled = false }); break;
            case "string-length": shape["new_serviceslot"] = WithAttribute(slot, "new_name",
                slot.Attributes["new_name"] with { MaxLength = 99 }); break;
            case "required-level": shape["new_serviceslot"] = WithAttribute(slot, "new_seq",
                slot.Attributes["new_seq"] with { RequiredLevel = AttributeRequiredLevel.None }); break;
            case "lookup-target": shape["new_serviceslot"] = WithAttribute(slot, "new_tenantid",
                slot.Attributes["new_tenantid"] with { Targets = WrongLookupTargets }); break;
            case "datetime-behavior": shape["new_serviceslot"] = WithAttribute(slot, "new_confirmedon",
                slot.Attributes["new_confirmedon"] with { DateTimeBehavior = "DateOnly" }); break;
            case "choice-values": shape["new_slotcandidate"] = WithAttribute(candidate, "new_reply",
                candidate.Attributes["new_reply"] with { Options = WrongChoiceOptions }); break;
            case "range": shape["new_slotcandidate"] = WithAttribute(candidate, "new_rank",
                candidate.Attributes["new_rank"] with { Minimum = 0 }); break;
            case "duplicate-key": shape["new_serviceslot"] = slot with
            {
                Keys = Array.AsReadOnly(slot.Keys.Concat(new[] { slot.Keys[0] }).ToArray())
            }; break;
        }

        var missing = D365ServiceTransactionCapability.FindMissing(shape, true, true);

        Assert.Contains(expectedBlocker, missing);
    }

    /// <summary>所有結構與交易證據同時存在時比較器才回空；此為純離線形狀測試。</summary>
    [Fact]
    public void Candidate_CompleteSyntheticShapeHasNoMissingItems()
    {
        Assert.Empty(D365ServiceTransactionCapability.FindMissing(CompleteCandidateShape(), true, true));
    }

    /// <summary>重播線 C 已發布讀回中本包兩張關鍵表的欄型及鍵欄序。</summary>
    internal static Dictionary<string, D365ServiceEntityShape> PublishedPhase11Shape() =>
        new(StringComparer.Ordinal)
        {
            ["new_serviceslot"] = Entity("new_serviceslot", new Dictionary<string, D365ServiceAttributeShape>(StringComparer.Ordinal)
            {
                ["new_name"] = String(100, AttributeRequiredLevel.ApplicationRequired),
                ["new_tenantid"] = Lookup("account", AttributeRequiredLevel.ApplicationRequired),
                ["new_servicescheduleid"] = Lookup("new_serviceschedule", AttributeRequiredLevel.ApplicationRequired),
                ["new_serviceroleid"] = Lookup("new_servicerole", AttributeRequiredLevel.ApplicationRequired),
                ["new_seq"] = Field("Integer", AttributeRequiredLevel.ApplicationRequired),
                ["new_slotstatus"] = Choice(AttributeRequiredLevel.None, 100000000, 100000001, 100000002,
                    100000003, 100000004, 100000005, 100000006),
                ["new_currentrank"] = Field("Integer", AttributeRequiredLevel.None),
                ["new_confirmedcontactid"] = Lookup("contact", AttributeRequiredLevel.None),
                ["new_confirmedon"] = DateTime(AttributeRequiredLevel.None)
            }, new D365ServiceKeyShape("new_ak_serviceslot",
                ["new_seq", "new_serviceroleid", "new_servicescheduleid"], true)),
            ["new_slotcandidate"] = Entity("new_slotcandidate", new Dictionary<string, D365ServiceAttributeShape>(StringComparer.Ordinal)
            {
                ["new_name"] = String(100, AttributeRequiredLevel.ApplicationRequired),
                ["new_tenantid"] = Lookup("account", AttributeRequiredLevel.ApplicationRequired),
                ["new_serviceslotid"] = Lookup("new_serviceslot", AttributeRequiredLevel.ApplicationRequired),
                ["new_rank"] = Field("Integer", AttributeRequiredLevel.ApplicationRequired, 1, 3),
                ["new_contactid"] = Lookup("contact", AttributeRequiredLevel.ApplicationRequired),
                ["new_invitedon"] = DateTime(AttributeRequiredLevel.None),
                ["new_repliedon"] = DateTime(AttributeRequiredLevel.None),
                ["new_reply"] = Choice(AttributeRequiredLevel.None, 100000000, 100000001, 100000002, 100000003, 100000004),
                ["new_declinereason"] = String(200, AttributeRequiredLevel.None),
                ["new_remindcount"] = Field("Integer", AttributeRequiredLevel.None, 0, 2),
                ["new_skipreason"] = String(200, AttributeRequiredLevel.None)
            }, new D365ServiceKeyShape("new_ak_slotcandidate", ["new_rank", "new_serviceslotid"], true))
        };

    /// <summary>建立符合離線候選的形狀，用以檢查結構通過時仍須另有兩項明確交易證據。</summary>
    internal static Dictionary<string, D365ServiceEntityShape> CompleteCandidateShape() => PublishedPhase11Shape();

    /// <summary>建立唯讀合成實體，不持有 SDK 物件、資料列或外部資源。</summary>
    private static D365ServiceEntityShape Entity(string logicalName,
        IReadOnlyDictionary<string, D365ServiceAttributeShape> attributes, params D365ServiceKeyShape[] keys) =>
        new(logicalName, $"{logicalName}id", "new_name", OwnershipTypes.UserOwned, true, attributes,
            Array.AsReadOnly(keys), true);

    /// <summary>建立一份欄位集合副本，模擬單一已發布屬性漂移而不共用可變 fixture。</summary>
    private static D365ServiceEntityShape WithAttribute(D365ServiceEntityShape entity, string name,
        D365ServiceAttributeShape value)
    {
        var attributes = new Dictionary<string, D365ServiceAttributeShape>(entity.Attributes, StringComparer.Ordinal)
        {
            [name] = value
        };
        return entity with { Attributes = attributes };
    }

    private static D365ServiceAttributeShape Field(string type, AttributeRequiredLevel required,
        int? minimum = null, int? maximum = null) =>
        new(type, null, required, Array.Empty<string>(), null, null, Array.Empty<int>(), minimum, maximum, true);
    private static D365ServiceAttributeShape String(int length, AttributeRequiredLevel required) =>
        new("String", length, required, Array.Empty<string>(), null, null, Array.Empty<int>(), null, null, true);
    private static D365ServiceAttributeShape Lookup(string target, AttributeRequiredLevel required) =>
        new("Lookup", null, required, Array.AsReadOnly(new[] { target }), null, null, Array.Empty<int>(), null, null, true);
    private static D365ServiceAttributeShape DateTime(AttributeRequiredLevel required) =>
        new("DateTime", null, required, Array.Empty<string>(), "UserLocal", "DateAndTime", Array.Empty<int>(), null, null, true);
    private static D365ServiceAttributeShape Choice(AttributeRequiredLevel required, params int[] options) =>
        new("Picklist", null, required, Array.Empty<string>(), null, null,
            Array.AsReadOnly(options.OrderBy(value => value).ToArray()), null, null, true);
}
