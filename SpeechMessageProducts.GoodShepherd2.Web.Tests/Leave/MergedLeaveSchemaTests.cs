/*
 * 檔案整體說明
 * 目的與定位：保護 G3-4 差勤合併寄件匣的 CR-A-016 發布契約，封鎖日及行事曆各自需要六個可稽核的選填欄。
 * 主要流程：以 SDK 中繼資料物件合成兩組欄位，先驗證完整集合，再逐欄注入缺漏、重複、關閉稽核、
 * 改為必填或型別漂移，另以長度及日期行為異動驗證拒絕路徑。所有異常都必須得到固定契約例外。
 * 使用邊界與維護：各案例獨立持有短生命週期的記憶體物件，結束即解除引用，沒有租約或背景工作。
 * 驗證限制：不連線、不建立資料列，只驗證這十二欄；無法證明組織已發布、交易成功或外部投遞完成。
 */
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>以獨立合成資料驗證兩類投遞均有各自完整的事件、內容、狀態、租約與重試時間。</summary>
public sealed class MergedLeaveSchemaTests
{
    /// <summary>兩組完整欄位即使排序不同也須通過，防止依 SDK 回傳位置判定欄位身分。</summary>
    [Fact]
    public void CompletePublishedFieldsAreAccepted()
    {
        D365LeaveSchema.RequireMergedOutbox(Fields().Reverse().ToArray());
    }

    /// <summary>每次只破壞一欄，以識別少驗任一支線或允許同名衝突的退化。</summary>
    [Fact]
    public void EachFieldMustBeUniqueOptionalAuditedAndCorrectlyTyped()
    {
        var fields = Fields();
        foreach (var field in fields)
        {
            Reject(fields.Where(item => item != field).ToArray());
            Reject([.. fields, field]);
            field.IsAuditEnabled = new BooleanManagedProperty(false);
            Reject(fields);
            field.IsAuditEnabled = new BooleanManagedProperty(true);
            field.RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired);
            Reject(fields);
            field.RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None);
            Reject(fields.Select(item => item == field ? Optional(new IntegerAttributeMetadata(), field.LogicalName!) : item).ToArray());
        }
    }

    /// <summary>欄型正確仍須拒絕截短內容、不同精度與時區語意，防止租約提早到期或無法重播。</summary>
    [Fact]
    public void LengthAndTimeSemanticsMustMatch()
    {
        foreach (var field in Fields())
        {
            var fields = Fields();
            var target = fields.Single(item => item.LogicalName == field.LogicalName);
            switch (target)
            {
                case StringAttributeMetadata text:
                    text.MaxLength--;
                    break;
                case MemoAttributeMetadata memo:
                    memo.MaxLength--;
                    break;
                case DateTimeAttributeMetadata time:
                    time.Format = DateTimeFormat.DateOnly;
                    Reject(fields);
                    time.Format = DateTimeFormat.DateAndTime;
                    time.DateTimeBehavior = DateTimeBehavior.TimeZoneIndependent;
                    break;
            }
            Reject(fields);
        }
    }

    private static void Reject(AttributeMetadata[] fields) =>
        Assert.Throws<LeavePersistenceContractException>(() => D365LeaveSchema.RequireMergedOutbox(fields));

    private static AttributeMetadata[] Fields() =>
    [
        .. Channel("new_blocked"),
        .. Channel("new_calendar")
    ];

    private static AttributeMetadata[] Channel(string prefix) =>
    [
        Optional(new StringAttributeMetadata { MaxLength = 36 }, prefix + "eventid"),
        Optional(new MemoAttributeMetadata { MaxLength = 4000 }, prefix + "payload"),
        Optional(new StringAttributeMetadata { MaxLength = 16 }, prefix + "deliverystate"),
        Optional(new StringAttributeMetadata { MaxLength = 36 }, prefix + "leaseid"),
        Optional(Timestamp(), prefix + "leaseuntil"),
        Optional(Timestamp(), prefix + "retryon")
    ];

    private static DateTimeAttributeMetadata Timestamp() => new()
    {
        Format = DateTimeFormat.DateAndTime,
        DateTimeBehavior = DateTimeBehavior.UserLocal
    };

    private static AttributeMetadata Optional(AttributeMetadata field, string name)
    {
        field.LogicalName = name;
        field.IsAuditEnabled = new BooleanManagedProperty(true);
        field.RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None);
        return field;
    }
}
