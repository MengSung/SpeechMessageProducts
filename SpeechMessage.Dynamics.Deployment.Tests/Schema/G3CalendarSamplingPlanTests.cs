/*
檔案整體說明
目的與定位：驗證行事曆八值欄取證只引用原 371 筆結構計畫內的兩筆物件。
主要流程：讀本機封存計畫與版控定義，注入更換操作、組織或 UI 外殼的反例。
測試的決定性斷言是只允許原建表和原建欄，且方案根涵蓋必須使用同輪正式表 ID。
使用邊界與維護：本檔純離線，不開啟 SDK、服務或背景工作。封存唯讀 stream 由部署工具在解析完成後關閉。
*/
using System;
using System.IO;
using System.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>保護 phase 11 行事曆取證及續作清冊，測試不持有可寫入 SDK 的接點。</summary>
public sealed class G3CalendarSamplingPlanTests
{
    /// <summary>任何合成的範圍或操作替換均拒絕，候選僅包含原核定的兩筆 Create。</summary>
    [Fact]
    public void Selects_Only_Approved_Calendar_Creations()
    {
        var original = Plan();
        var payable = G3CalendarSamplingPlan.SelectOperations(original);
        Assert.Equal(original.Operations[0], payable.Table);
        Assert.Equal(original.Operations[21], payable.Column);
        Assert.Throws<InvalidDataException>(() => G3CalendarSamplingPlan.SelectOperations(original with { Organization = "association" }));
        Assert.Throws<InvalidDataException>(() => G3CalendarSamplingPlan.SelectOperations(original with
        {
            Operations = original.Operations.Select((item, index) => index == 21 ? item with { Name = "new_starton" } : item).ToArray()
        }));
    }

    /// <summary>只建表狀態須留原欄，建欄完成後才省略該筆及已由同一根涵蓋的欄納入。</summary>
    [Theory]
    [InlineData(false, 368)]
    [InlineData(true, 366)]
    public void Reconciles_The_Exact_Remaining_Operations(bool columnCaptured, int count)
    {
        var original = Plan();
        var entityId = Guid.NewGuid();
        var root = new SchemaComponentState(Guid.NewGuid(), 1, entityId) { RootBehavior = 0 };
        var operations = G3CalendarSamplingPlan.ExpectedRemaining(original, entityId, root, columnCaptured);
        Assert.Equal(count, operations.Count);
        Assert.Equal(!columnCaptured, operations.Any(op => op is { Kind: "CreateAttribute", Entity: "new_calendarevent", Name: "new_eventtype" }));
        Assert.DoesNotContain(operations, op => op is { Kind: "IncludeAttribute", Entity: "new_calendarevent", Name: "new_name" });
        Assert.DoesNotContain(operations, op => op is { Kind: "IncludeEntity", Entity: "new_calendarevent" });
        Assert.Throws<InvalidDataException>(() => G3CalendarSamplingPlan.ExpectedRemaining(original, entityId, root with { RootBehavior = 2 }, columnCaptured));
        Assert.Throws<InvalidDataException>(() => G3CalendarSamplingPlan.ExpectedRemaining(original, entityId, root with { ObjectId = Guid.NewGuid() }, columnCaptured));
    }

    /// <summary>產生沒有正式 ID 的原案操作形狀，使用同大小清冊測試純續作範圍。</summary>
    private static SchemaPlan Plan()
    {
        SchemaOperation[] items = Enumerable.Range(0, 371).Select(index =>
            new SchemaOperation("CreateAttribute", "new_venue", "new_mock" + index, Guid.Empty)).ToArray();
        items[0] = new("CreateEntity", "new_calendarevent", "new_name", Guid.Empty);
        items[21] = new("CreateAttribute", "new_calendarevent", "new_eventtype", Guid.Empty);
        items[175] = new("IncludeEntity", "new_calendarevent", "new_calendarevent", Guid.Empty);
        items[176] = new("IncludeAttribute", "new_calendarevent", "new_name", Guid.Empty);
        items[178] = new("IncludeAttribute", "new_calendarevent", "new_eventtype", Guid.Empty);
        items[179] = new("IncludeAttribute", "new_calendarevent", "new_starton", Guid.Empty);
        var plan = new SchemaPlan
        {
            Organization = "goodshepherd20", OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916"),
            Operations = items
        };
        return plan with { Sha256 = SchemaFiles.HashValue(plan) };
    }
}
