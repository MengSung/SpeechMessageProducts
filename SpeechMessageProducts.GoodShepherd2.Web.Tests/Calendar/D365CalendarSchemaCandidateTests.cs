/*
檔案整體說明
目的與定位：驗證 G3-1 D365 schema 候選只比較離線 metadata，並在正式來源版本、提醒批次保留或資料庫鍵不完整時 fail closed。
主要功能與流程：以合成的 Phase 11 結構重播現有欄位，再逐項加入候選欄位與 key；檢查封鎖日單欄鍵、來源 GUID String(36)、版次 String(19)、提醒鍵 String(150)、派送鍵 String(128)、發送紀錄鍵 String(100) 的長度及欄型，最後確認完整候選只回空缺項清單。
使用邊界與維護：測試不建立 D365 連線、不呼叫 LINE、不執行寫入，也不代表候選已獲核定或正式發布。欄位清單須與核定 G3-1 事件來源、RowVersion CAS 與 F4/F5 原批次對帳契約同步。
資源與驗證：所有資料為測試方法區域內的唯讀合成字典，無長生命週期 owner 或外部資源。決定性斷言確認未完成結構不能被誤判為可用，且完整結構需同時匹配欄位型別及 alternate-key 欄位組合。
*/
using System;
using System.Collections.Generic;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Calendar;

/// <summary>保護 D365 日曆候選的離線形狀檢核，避免缺少來源版本或派送保留欄鍵時誤認可寫。</summary>
public sealed class D365CalendarSchemaCandidateTests
{
    /// <summary>使用當前 Phase 11 已發布形狀時，明確指出三表及提醒派送所缺的權威持久欄位。</summary>
    [Fact]
    public void Candidate_CurrentPhase11ShapeFailsClosedWithExactMissingItems()
    {
        var missing = D365CalendarSchemaCandidate.FindMissing(CurrentPhase11Shape());

        Assert.Contains("new_calendarevent.new_sourcekind:attribute", missing);
        Assert.Contains("new_calendarevent.new_sourceid:attribute", missing);
        Assert.Contains("new_calendarevent.new_sourceversion:attribute", missing);
        Assert.Contains("new_calendarevent.new_contactid:attribute", missing);
        Assert.Contains("new_blockeddate.new_sourceversion:attribute", missing);
        Assert.Contains("new_reminderdispatch:entity", missing);
        Assert.DoesNotContain("new_eventreminder.new_dispatchkey:attribute", missing);
        Assert.DoesNotContain("new_eventreminder.new_dispatchpayload:attribute", missing);
        Assert.DoesNotContain("new_eventreminder.new_dispatchstatus:attribute", missing);
        Assert.DoesNotContain("new_eventreminder.new_ak_eventreminder:key", missing);
        Assert.DoesNotContain("new_calendarevent.new_ak_calendarevent:key", missing);
        Assert.DoesNotContain("new_calendarevent.new_ak_calendarevent:key-attributes", missing);
    }

    /// <summary>已具備欄位名稱仍不能通過錯誤型別或不同 alternate key 欄位組合。</summary>
    [Fact]
    public void Candidate_RejectsTypeAndAlternateKeyMismatch()
    {
        var shape = CompleteCandidateShape();
        var calendar = shape["new_calendarevent"];
        var altered = new Dictionary<string, D365CalendarEntityShape>(shape, StringComparer.Ordinal)
        {
            ["new_calendarevent"] = calendar with
            {
                Attributes = new Dictionary<string, string>(calendar.Attributes, StringComparer.Ordinal)
                {
                    ["new_sourceversion"] = "BigInt"
                },
                Keys = [new D365CalendarAlternateKeyShape("new_ak_calendarevent",
                    ["new_tenantid", "new_eventkey"], true)]
            }
        };

        var missing = D365CalendarSchemaCandidate.FindMissing(altered);

        Assert.Contains("new_calendarevent.new_sourceversion:type:String", missing);
        Assert.Contains("new_calendarevent.new_ak_calendarevent:key-attributes", missing);
    }

    /// <summary>來源 GUID 與來源版次除字串型別外，還必須符合標準 D 格式所需長度及固定 D19 版次寬度。</summary>
    [Fact]
    public void Candidate_RejectsNonCanonicalSourceIdentifierLengths()
    {
        var shape = CompleteCandidateShape();
        var calendar = shape["new_calendarevent"];
        var altered = new Dictionary<string, D365CalendarEntityShape>(shape, StringComparer.Ordinal)
        {
            ["new_calendarevent"] = calendar with
            {
                StringLengths = new Dictionary<string, int>(calendar.StringLengths!, StringComparer.Ordinal)
                {
                    ["new_sourceid"] = 35,
                    ["new_sourceversion"] = 18
                }
            }
        };

        var missing = D365CalendarSchemaCandidate.FindMissing(altered);

        Assert.Contains("new_calendarevent.new_sourceid:length:36", missing);
        Assert.Contains("new_calendarevent.new_sourceversion:length:19", missing);
    }

    /// <summary>未啟用的 alternate key 或 RowVersion 能力不能作為正式交易前置。</summary>
    [Fact]
    public void Candidate_RejectsInactiveKeyAndMissingRowVersion()
    {
        var shape = CompleteCandidateShape();
        var calendar = shape["new_calendarevent"];
        var altered = new Dictionary<string, D365CalendarEntityShape>(shape, StringComparer.Ordinal)
        {
            ["new_calendarevent"] = calendar with
            {
                Keys = [new D365CalendarAlternateKeyShape("new_ak_calendarevent",
                    ["new_eventkey", "new_tenantid"], false)],
                SupportsOptimisticConcurrency = false
            }
        };

        var missing = D365CalendarSchemaCandidate.FindMissing(altered);

        Assert.Contains("new_calendarevent.new_ak_calendarevent:key-not-active", missing);
        Assert.Contains("new_calendarevent:rowversion", missing);
    }

    /// <summary>派送與提醒的資料庫鍵及原 F5 發送紀錄鍵必須符合 Published 最大長度，避免資料列寫入時截斷或拒絕。</summary>
    [Fact]
    public void Candidate_RejectsReminderDispatchStringLengthDrift()
    {
        var shape = CompleteCandidateShape();
        var reminder = shape["new_eventreminder"];
        var dispatch = shape["new_reminderdispatch"];
        shape["new_eventreminder"] = reminder with
        {
            StringLengths = new Dictionary<string, int>(reminder.StringLengths!, StringComparer.Ordinal)
            {
                ["new_reminderkey"] = 149
            }
        };
        shape["new_reminderdispatch"] = dispatch with
        {
            StringLengths = new Dictionary<string, int>(dispatch.StringLengths!, StringComparer.Ordinal)
            {
                ["new_dispatchkey"] = 127,
                ["new_sendrecordkey"] = 99
            }
        };

        var missing = D365CalendarSchemaCandidate.FindMissing(shape);

        Assert.Contains("new_eventreminder.new_reminderkey:length:150", missing);
        Assert.Contains("new_reminderdispatch.new_dispatchkey:length:128", missing);
        Assert.Contains("new_reminderdispatch.new_sendrecordkey:length:100", missing);
    }

    /// <summary>即使原生主鍵可用，封鎖日替代鍵未啟用、欄位錯誤或長度漂移都須拒絕。</summary>
    [Fact]
    public void BlockedDate_RequiresExactActiveKeyAndLength()
    {
        var shape = CompleteCandidateShape();
        var blocked = shape["new_blockeddate"];
        shape["new_blockeddate"] = blocked with
        {
            Keys = [new D365CalendarAlternateKeyShape("new_ak_blockeddate", ["new_sourceid"], false)],
            StringLengths = new Dictionary<string, int>(blocked.StringLengths!) { ["new_blockeddatekey"] = 65 }
        };

        var missing = D365CalendarSchemaCandidate.FindProjectionGaps(shape);
        Assert.Contains("new_blockeddate.new_blockeddatekey:length:64", missing);
        Assert.Contains("new_blockeddate.new_ak_blockeddate:key-not-active", missing);
        Assert.Contains("new_blockeddate.new_ak_blockeddate:key-attributes", missing);
    }

    /// <summary>候選具備所有欄位及既有／新增鍵時才回空，該結果僅代表 shape match。</summary>
    [Fact]
    public void Candidate_CompleteSyntheticShapeHasNoMissingItems()
    {
        Assert.Empty(D365CalendarSchemaCandidate.FindMissing(CompleteCandidateShape()));
    }

    /// <summary>按 goodshepherd20 已發布 SDK 讀回建立的 Phase 11 合成欄位與鍵，不包含尚未核定欄位。</summary>
    private static Dictionary<string, D365CalendarEntityShape> CurrentPhase11Shape() =>
        new Dictionary<string, D365CalendarEntityShape>(StringComparer.Ordinal)
        {
            ["new_calendarevent"] = Entity("new_calendarevent", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_tenantid"] = "Lookup", ["new_name"] = "String", ["new_eventtype"] = "Picklist",
                ["new_starton"] = "DateTime", ["new_endon"] = "DateTime", ["new_audience"] = "Picklist",
                ["new_audiencelistid"] = "Lookup", ["new_ismandatory"] = "Picklist", ["new_eventkey"] = "String",
                ["new_eventstatus"] = "Picklist"
            }, new D365CalendarAlternateKeyShape("new_ak_calendarevent", ["new_eventkey", "new_tenantid"], true)),
            ["new_blockeddate"] = Entity("new_blockeddate", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_tenantid"] = "Lookup", ["new_contactid"] = "Lookup", ["new_startdate"] = "DateTime",
                ["new_enddate"] = "DateTime"
            }),
            ["new_eventreminder"] = Entity("new_eventreminder", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_tenantid"] = "Lookup", ["new_eventid"] = "Lookup", ["new_contactid"] = "Lookup",
                ["new_remindon"] = "DateTime", ["new_reminderkey"] = "String", ["new_reminderstatus"] = "Picklist",
                ["new_sendrecordkey"] = "String"
            }, new D365CalendarAlternateKeyShape("new_ak_eventreminder", ["new_reminderkey"], true))
        };

    /// <summary>建構包含全部候選欄位及指定 key 的合成 metadata，沒有 SDK 或資料端副作用。</summary>
    private static Dictionary<string, D365CalendarEntityShape> CompleteCandidateShape() =>
        new Dictionary<string, D365CalendarEntityShape>(StringComparer.Ordinal)
        {
            ["new_calendarevent"] = Entity("new_calendarevent", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_tenantid"] = "Lookup", ["new_name"] = "String", ["new_eventtype"] = "Picklist",
                ["new_starton"] = "DateTime", ["new_endon"] = "DateTime", ["new_audience"] = "Picklist",
                ["new_audiencelistid"] = "Lookup", ["new_ismandatory"] = "Picklist", ["new_eventkey"] = "String",
                ["new_eventstatus"] = "Picklist", ["new_sourcekind"] = "Picklist", ["new_sourceid"] = "String",
                ["new_sourceversion"] = "String", ["new_contactid"] = "Lookup"
            }, new D365CalendarAlternateKeyShape("new_ak_calendarevent", ["new_eventkey", "new_tenantid"], true)) with
            {
                StringLengths = SourceStringLengths()
            },
            ["new_blockeddate"] = Entity("new_blockeddate", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_tenantid"] = "Lookup", ["new_contactid"] = "Lookup", ["new_startdate"] = "DateTime",
                ["new_enddate"] = "DateTime", ["new_sourcekind"] = "Picklist", ["new_sourceid"] = "String",
                ["new_sourceversion"] = "String", ["new_blockeddatekey"] = "String"
            }, new D365CalendarAlternateKeyShape("new_ak_blockeddate", ["new_blockeddatekey"], true)) with
            {
                StringLengths = SourceStringLengths()
            },
            ["new_eventreminder"] = Entity("new_eventreminder", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_tenantid"] = "Lookup", ["new_eventid"] = "Lookup", ["new_contactid"] = "Lookup",
                ["new_remindon"] = "DateTime", ["new_reminderkey"] = "String", ["new_reminderstatus"] = "Picklist",
                ["new_sendrecordkey"] = "String"
            }, new D365CalendarAlternateKeyShape("new_ak_eventreminder", ["new_reminderkey"], true)) with
            {
                StringLengths = new Dictionary<string, int>(StringComparer.Ordinal)
                {
                    ["new_reminderkey"] = 150,
                    ["new_sendrecordkey"] = 100
                }
            },
            ["new_reminderdispatch"] = Entity("new_reminderdispatch", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_dispatchkey"] = "String", ["new_tenantid"] = "Lookup", ["new_contactid"] = "Lookup",
                ["new_throughon"] = "DateTime", ["new_payload"] = "Memo", ["new_status"] = "Picklist",
                ["new_sendrecordkey"] = "String"
            }, new D365CalendarAlternateKeyShape("new_ak_reminderdispatch", ["new_dispatchkey"], true)) with
            {
                StringLengths = new Dictionary<string, int>(StringComparer.Ordinal)
                {
                    ["new_dispatchkey"] = 128,
                    ["new_sendrecordkey"] = 100
                }
            }
        };

    /// <summary>建立離線 metadata 形狀，不持有 SDK 實體或可變資料來源。</summary>
    private static D365CalendarEntityShape Entity(string logicalName, IReadOnlyDictionary<string, string> attributes,
        params D365CalendarAlternateKeyShape[] keys) => new(logicalName, attributes, Array.AsReadOnly(keys), true);

    /// <summary>候選來源欄位以標準 D GUID 與固定 D19 版次保存。</summary>
    private static Dictionary<string, int> SourceStringLengths() => new(StringComparer.Ordinal)
    {
        ["new_sourceid"] = 36,
        ["new_sourceversion"] = 19,
        ["new_blockeddatekey"] = 64
    };
}
