/*
檔案整體說明
目的與定位：保護 G3-1 寫入前的 D365 Published metadata 守門，防止未發布來源版次、本人範圍或提醒交易欄位時開始資料列 I/O。
主要功能與流程：以合成 IOrganizationService 回傳 Phase 11 三表與缺少的提醒批次實體，呼叫正式 capability gate；另以來源 GUID String(36)、版次 String(19)、封鎖日鍵必填、缺欄及非 Active alternate key 形狀確認拒絕原因穩定。SDK request 記錄器區分 metadata-only RetrieveEntity 與任何資料列查詢／寫入。
使用邊界與維護：測試使用 Moq 合成 SDK，不連 goodshepherd20、不呼叫 LINE、不執行 LiveGS2，也不代表 Published schema 已讀回。要擴充暫定欄鍵契約時，必須同步更新 gate、此合成 fixture 及 G3-1 變更單，避免只改測試讓不完整實體通過。
資源與驗證：每個測試擁有區域 mock 與 metadata fixture，無共享狀態或外部資源。關鍵斷言是所有四次實體與依邏輯名稱補查的鍵讀取都為 RetrieveAsIfPublished=false、缺少任何寫入能力時只回缺項且 Create／Update／RetrieveMultiple 呼叫數為零；取消測試確認不啟動後續 metadata 讀取。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Calendar;

/// <summary>確認 G3-1 只在完整 Published schema gate 後才允許資料列操作。</summary>
public sealed class D365CalendarWriteCapabilityTests
{
    /// <summary>Phase 11 缺少來源版次及提醒交易欄位時，只讀四份 metadata，絕不碰資料列。</summary>
    [Fact]
    public void FindMissing_Phase11ShapeStopsBeforeAnyDataRowRequest()
    {
        var service = CreateService();

        var missing = D365CalendarWriteCapability.FindMissing(service.Object, default);

        Assert.Contains("new_calendarevent.new_sourceversion:attribute", missing);
        Assert.Contains("new_calendarevent.new_contactid:attribute", missing);
        Assert.Contains("new_blockeddate.new_sourceversion:attribute", missing);
        Assert.DoesNotContain("new_eventreminder.new_dispatchkey:attribute", missing);
        Assert.DoesNotContain("new_eventreminder.new_dispatchpayload:attribute", missing);
        Assert.DoesNotContain("new_eventreminder.new_dispatchstatus:attribute", missing);
        Assert.Contains("new_reminderdispatch:entity", missing);
        var requests = service.Invocations.Where(invocation => invocation.Method.Name == nameof(IOrganizationService.Execute))
            .Select(invocation => Assert.IsAssignableFrom<OrganizationRequest>(invocation.Arguments[0])).ToArray();
        var entityReads = requests.OfType<RetrieveEntityRequest>().ToArray();
        var keyReads = requests.OfType<RetrieveEntityKeyRequest>().ToArray();
        Assert.Equal(4, entityReads.Length);
        Assert.Equal(3, keyReads.Length);
        Assert.Contains(keyReads, request => request.EntityLogicalName == "new_blockeddate" &&
            request.LogicalName == "new_ak_blockeddate");
        Assert.Contains("new_blockeddate.new_blockeddatekey:required", missing);
        Assert.DoesNotContain("new_blockeddate.new_ak_blockeddate:key-attributes", missing);
        Assert.Equal(entityReads.Length + keyReads.Length, requests.Length);
        Assert.All(entityReads, request => Assert.False(request.RetrieveAsIfPublished));
        Assert.All(keyReads, request => Assert.False(request.RetrieveAsIfPublished));
        Assert.Contains(keyReads, request => request.EntityLogicalName == "new_calendarevent" &&
            request.LogicalName == "new_ak_calendarevent");
        Assert.Contains(keyReads, request => request.EntityLogicalName == "new_eventreminder" &&
            request.LogicalName == "new_ak_eventreminder");
        Assert.DoesNotContain("new_calendarevent.new_ak_calendarevent:key", missing);
        Assert.DoesNotContain("new_eventreminder.new_ak_eventreminder:key", missing);
        Assert.DoesNotContain(service.Invocations, invocation => invocation.Method.Name is "Create" or "Update" or "RetrieveMultiple");
    }

    /// <summary>缺少 Active key 或把事件鍵欄序改為另一個候選時，gate 精確回報結構差異。</summary>
    [Fact]
    public void Candidate_RejectsWrongKeyOrderAndInactiveReminderKey()
    {
        var current = D365CalendarSchemaCandidateTestsShape.CreateComplete();
        var eventShape = current["new_calendarevent"];
        var reminderShape = current["new_eventreminder"];
        var altered = new Dictionary<string, D365CalendarEntityShape>(current, StringComparer.Ordinal)
        {
            ["new_calendarevent"] = eventShape with
            {
                Keys = [new D365CalendarAlternateKeyShape("new_ak_calendarevent", ["new_tenantid", "new_eventkey"], true)]
            },
            ["new_eventreminder"] = reminderShape with
            {
                Keys = [new D365CalendarAlternateKeyShape("new_ak_eventreminder", ["new_reminderkey"], false)]
            }
        };

        var missing = D365CalendarSchemaCandidate.FindMissing(altered);

        Assert.Contains("new_calendarevent.new_ak_calendarevent:key-attributes", missing);
        Assert.Contains("new_eventreminder.new_ak_eventreminder:key-not-active", missing);
    }

    /// <summary>Published SDK 的來源欄若仍為原生 GUID／BigInt 或錯誤 String 長度，寫入 gate 必須拒絕。</summary>
    [Fact]
    public void FindMissing_RejectsLegacyIdentifierTypesAndInvalidStringLengths()
    {
        var invalidLengths = D365CalendarWriteCapability.FindMissing(CreateService(sourceIdLength: 35,
            sourceVersionLength: 18).Object, default);
        Assert.Contains("new_calendarevent.new_sourceid:length:36", invalidLengths);
        Assert.Contains("new_calendarevent.new_sourceversion:length:19", invalidLengths);

        var legacyTypes = D365CalendarWriteCapability.FindMissing(CreateService(sourceIdAsGuid: true,
            sourceVersionAsBigInt: true).Object, default);
        Assert.Contains("new_calendarevent.new_sourceid:type:String", legacyTypes);
        Assert.Contains("new_calendarevent.new_sourceversion:type:String", legacyTypes);
    }

    /// <summary>已取消 token 在任何 SDK request 前終止，避免取消後仍占用 metadata lease。</summary>
    [Fact]
    public void FindMissing_PreCanceledTokenDoesNotStartSdkWork()
    {
        using var cancellation = new System.Threading.CancellationTokenSource();
        cancellation.Cancel();
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);

        Assert.Throws<OperationCanceledException>(() =>
            D365CalendarWriteCapability.FindMissing(service.Object, cancellation.Token));
        Assert.Empty(service.Invocations);
    }

    /// <summary>以合成 Phase 11 metadata 回應讀取實體，保留既有鍵但不虛構候選欄位。</summary>
    private static Mock<IOrganizationService> CreateService(int? sourceIdLength = null, int? sourceVersionLength = null,
        bool sourceIdAsGuid = false, bool sourceVersionAsBigInt = false)
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(value => value.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) =>
            {
                if (request is RetrieveEntityKeyRequest keyRead)
                {
                    var key = new EntityKeyMetadata
                    {
                        LogicalName = keyRead.LogicalName,
                        KeyAttributes = keyRead.EntityLogicalName switch
                        {
                            "new_calendarevent" => ["new_eventkey", "new_tenantid"],
                            "new_blockeddate" => ["new_blockeddatekey"],
                            _ => ["new_reminderkey"]
                        }
                    };
                    typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
                        .SetValue(key, EntityKeyIndexStatus.Active);
                    var keyResponse = new RetrieveEntityKeyResponse();
                    keyResponse.Results["EntityKeyMetadata"] = key;
                    return keyResponse;
                }
                var name = Assert.IsType<RetrieveEntityRequest>(request).LogicalName;
                var metadata = name == "new_reminderdispatch" ? null : CreatePhase11Metadata(name, sourceIdLength,
                    sourceVersionLength, sourceIdAsGuid, sourceVersionAsBigInt);
                var response = new RetrieveEntityResponse();
                if (metadata is not null)
                    response.Results["EntityMetadata"] = metadata;
                return response;
            });
        return service;
    }

    /// <summary>建立當前已發布樣本；提醒批次為缺席實體，其他列不含尚未發布的來源及 dispatch 欄位。</summary>
    private static EntityMetadata CreatePhase11Metadata(string name, int? sourceIdLength, int? sourceVersionLength,
        bool sourceIdAsGuid, bool sourceVersionAsBigInt)
    {
        var metadata = new EntityMetadata { LogicalName = name };
        var attributes = new List<AttributeMetadata>();
        var primaryId = name switch
        {
            "new_calendarevent" => "new_calendareventid",
            "new_blockeddate" => "new_blockeddateid",
            "new_eventreminder" => "new_eventreminderid",
            _ => "new_reminderdispatchid"
        };
        Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
        attributes.Add(new UniqueIdentifierAttributeMetadata { LogicalName = primaryId });
        attributes.Add(new StringAttributeMetadata { LogicalName = "new_name" });
        attributes.Add(new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] });
        if (name == "new_calendarevent")
        {
            attributes.Add(new PicklistAttributeMetadata { LogicalName = "new_eventtype" });
            attributes.Add(Date("new_starton", "UserLocal"));
            attributes.Add(Date("new_endon", "UserLocal"));
            attributes.Add(new PicklistAttributeMetadata { LogicalName = "new_audience" });
            attributes.Add(new LookupAttributeMetadata { LogicalName = "new_audiencelistid", Targets = ["list"] });
            attributes.Add(new PicklistAttributeMetadata { LogicalName = "new_ismandatory" });
            attributes.Add(new StringAttributeMetadata { LogicalName = "new_eventkey" });
            attributes.Add(new PicklistAttributeMetadata { LogicalName = "new_eventstatus" });
            if (sourceIdLength.HasValue || sourceVersionLength.HasValue || sourceIdAsGuid || sourceVersionAsBigInt)
            {
                attributes.Add(new PicklistAttributeMetadata { LogicalName = "new_sourcekind" });
                attributes.Add(sourceIdAsGuid
                    ? new UniqueIdentifierAttributeMetadata { LogicalName = "new_sourceid" }
                    : new StringAttributeMetadata { LogicalName = "new_sourceid", MaxLength = sourceIdLength ?? 36 });
                attributes.Add(sourceVersionAsBigInt
                    ? new BigIntAttributeMetadata { LogicalName = "new_sourceversion" }
                    : new StringAttributeMetadata { LogicalName = "new_sourceversion", MaxLength = sourceVersionLength ?? 19 });
                attributes.Add(new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] });
            }
        }
        else if (name == "new_blockeddate")
        {
            attributes.Add(new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] });
            attributes.Add(new StringAttributeMetadata
            {
                LogicalName = "new_blockeddatekey",
                MaxLength = 64,
                RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
            });
            attributes.Add(Date("new_startdate", "DateOnly"));
            attributes.Add(Date("new_enddate", "DateOnly"));
            attributes.Add(new StringAttributeMetadata { LogicalName = "new_reason" });
        }
        else if (name == "new_eventreminder")
        {
            attributes.Add(new LookupAttributeMetadata { LogicalName = "new_eventid", Targets = ["new_calendarevent"] });
            attributes.Add(new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] });
            attributes.Add(Date("new_remindon", "UserLocal"));
            attributes.Add(new StringAttributeMetadata { LogicalName = "new_reminderkey" });
            attributes.Add(new PicklistAttributeMetadata { LogicalName = "new_reminderstatus" });
            attributes.Add(new StringAttributeMetadata { LogicalName = "new_sendrecordkey" });
        }
        Set(metadata, nameof(EntityMetadata.Attributes), attributes.ToArray());
        Set(metadata, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
        Set(metadata, nameof(EntityMetadata.OwnershipType), OwnershipTypes.UserOwned);
        return metadata;
    }

    /// <summary>以 SDK metadata setter 建立合成 date behavior，不連線至 Dataverse。</summary>
    private static DateTimeAttributeMetadata Date(string name, string behavior) => new()
    {
        LogicalName = name,
        DateTimeBehavior = behavior == "DateOnly" ? DateTimeBehavior.DateOnly : DateTimeBehavior.UserLocal
    };

    /// <summary>設定 SDK 唯讀 metadata property 的合成測試值。</summary>
    private static void Set(EntityMetadata metadata, string property, object value) =>
        typeof(EntityMetadata).GetProperty(property)!.SetValue(metadata, value);

    /// <summary>測試需要完整候選形狀時建立精簡純值 fixture，無 SDK、租約或資料列。</summary>
    private static class D365CalendarSchemaCandidateTestsShape
    {
        internal static Dictionary<string, D365CalendarEntityShape> CreateComplete()
        {
            var attrs = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_tenantid"] = "Lookup", ["new_name"] = "String", ["new_eventtype"] = "Picklist",
                ["new_starton"] = "DateTime", ["new_endon"] = "DateTime", ["new_audience"] = "Picklist",
                ["new_audiencelistid"] = "Lookup", ["new_ismandatory"] = "Picklist", ["new_eventkey"] = "String",
                ["new_eventstatus"] = "Picklist", ["new_sourcekind"] = "Picklist", ["new_sourceid"] = "String",
                ["new_sourceversion"] = "String", ["new_contactid"] = "Lookup"
            };
            var eventEntity = Entity("new_calendarevent", attrs,
                new D365CalendarAlternateKeyShape("new_ak_calendarevent", ["new_eventkey", "new_tenantid"], true)) with
            {
                StringLengths = SourceStringLengths()
            };
            var blockedAttrs = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_tenantid"] = "Lookup", ["new_contactid"] = "Lookup", ["new_startdate"] = "DateTime",
                ["new_enddate"] = "DateTime", ["new_sourcekind"] = "Picklist", ["new_sourceid"] = "String",
                ["new_blockeddatekey"] = "String", ["new_sourceversion"] = "String", ["new_name"] = "String"
            };
            var reminderAttrs = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_tenantid"] = "Lookup", ["new_eventid"] = "Lookup", ["new_contactid"] = "Lookup",
                ["new_remindon"] = "DateTime", ["new_reminderkey"] = "String", ["new_reminderstatus"] = "Picklist",
                ["new_sendrecordkey"] = "String", ["new_dispatchkey"] = "String", ["new_dispatchstatus"] = "Picklist",
                ["new_dispatchpayload"] = "Memo", ["new_name"] = "String"
            };
            var dispatchAttrs = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["new_dispatchkey"] = "String", ["new_tenantid"] = "Lookup", ["new_contactid"] = "Lookup",
                ["new_throughon"] = "DateTime", ["new_payload"] = "Memo", ["new_status"] = "Picklist",
                ["new_sendrecordkey"] = "String"
            };
            return new(StringComparer.Ordinal)
            {
                ["new_calendarevent"] = eventEntity,
                ["new_blockeddate"] = Entity("new_blockeddate", blockedAttrs,
                    new D365CalendarAlternateKeyShape("new_ak_blockeddate", ["new_blockeddatekey"], true)) with
                {
                    StringLengths = SourceStringLengths()
                },
                ["new_eventreminder"] = Entity("new_eventreminder", reminderAttrs,
                    new D365CalendarAlternateKeyShape("new_ak_eventreminder", ["new_reminderkey"], true)),
                ["new_reminderdispatch"] = Entity("new_reminderdispatch", dispatchAttrs,
                    new D365CalendarAlternateKeyShape("new_ak_reminderdispatch", ["new_dispatchkey"], true))
            };
        }

        private static D365CalendarEntityShape Entity(string name, IReadOnlyDictionary<string, string> attrs,
            params D365CalendarAlternateKeyShape[] keys) => new(name, attrs, Array.AsReadOnly(keys), true);

        private static Dictionary<string, int> SourceStringLengths() => new(StringComparer.Ordinal)
        {
            ["new_sourceid"] = 36,
            ["new_sourceversion"] = 19,
            ["new_blockeddatekey"] = 64
        };
    }
}
