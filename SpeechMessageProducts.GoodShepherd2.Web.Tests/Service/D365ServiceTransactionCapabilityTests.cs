/*
檔案整體說明
目的與定位：驗證 G3-3 服事名額 D365 結構比較器不會把已發布表鍵誤當成完整交易能力。
主要功能與流程：以 2026-12-08 phase 11 已發布九表讀回中的 new_serviceslot、new_slotcandidate 欄位型別及 Active 鍵建立合成快照，
再注入缺失欄位、錯誤鍵、RowVersion 不支援、原事件／Channel 關聯未驗及 outbox 同交易未驗等狀況。
使用邊界與維護：測試只使用記憶體中的唯讀 metadata 值，不建立 Dataverse SDK、連線或資料列，不呼叫 LINE 或 F4。
通過只表示比較器的離線 fail-closed 規則正確，不代表 D365 寫入、交易外掛、排程或實機驗收完成。
資源與驗證：測試資料為方法區域內純值，無長生命週期狀態、外部資源或背景工作；決定性斷言核對缺項及唯一完整形狀通過。
*/
using System;
using System.Collections.Generic;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>保護服事排班資料端只在結構與交易能力均被明確證明後才可啟用。</summary>
public sealed class D365ServiceTransactionCapabilityTests
{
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

    /// <summary>所有結構與交易證據同時存在時比較器才回空；此為純離線形狀測試。</summary>
    [Fact]
    public void Candidate_CompleteSyntheticShapeHasNoMissingItems()
    {
        Assert.Empty(D365ServiceTransactionCapability.FindMissing(CompleteCandidateShape(), true, true));
    }

    /// <summary>重播線 C 已發布讀回中本包兩張關鍵表的欄型及鍵欄序。</summary>
    private static Dictionary<string, D365ServiceEntityShape> PublishedPhase11Shape() =>
        new(StringComparer.Ordinal)
        {
            ["new_serviceslot"] = Entity("new_serviceslot", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_tenantid"] = "Lookup", ["new_servicescheduleid"] = "Lookup",
                ["new_serviceroleid"] = "Lookup", ["new_seq"] = "Integer", ["new_slotstatus"] = "Picklist",
                ["new_currentrank"] = "Integer", ["new_confirmedcontactid"] = "Lookup", ["new_confirmedon"] = "DateTime"
            }, new D365ServiceKeyShape("new_ak_serviceslot",
                ["new_seq", "new_serviceroleid", "new_servicescheduleid"], true)),
            ["new_slotcandidate"] = Entity("new_slotcandidate", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_tenantid"] = "Lookup", ["new_serviceslotid"] = "Lookup", ["new_rank"] = "Integer",
                ["new_contactid"] = "Lookup", ["new_invitedon"] = "DateTime", ["new_repliedon"] = "DateTime",
                ["new_reply"] = "Picklist", ["new_declinereason"] = "String", ["new_remindcount"] = "Integer",
                ["new_skipreason"] = "String"
            }, new D365ServiceKeyShape("new_ak_slotcandidate", ["new_rank", "new_serviceslotid"], true))
        };

    /// <summary>建立符合離線候選的形狀，用以檢查結構通過時仍須另有兩項明確交易證據。</summary>
    private static Dictionary<string, D365ServiceEntityShape> CompleteCandidateShape() => PublishedPhase11Shape();

    /// <summary>建立唯讀合成實體，不持有 SDK 物件、資料列或外部資源。</summary>
    private static D365ServiceEntityShape Entity(string logicalName, IReadOnlyDictionary<string, string> attributes,
        params D365ServiceKeyShape[] keys) => new(logicalName, attributes, Array.AsReadOnly(keys), true);
}
