/*
檔案整體說明
目的與定位：保護 G3-3 排班草稿自有交易在重送及並行競爭時所使用的名額、候選人與同一教會邊界。
主要功能與流程：以區域合成草稿及權威讀回的版本純值組裝交易，注入重複 ID、錯教會、提前逾時與失效收據，
核對所有受影響資料列都使用原生 RowVersion，且遞補不覆寫原先順位或建立第二個名額。
資源生命週期：案例只建立記憶體中的 SDK 要求與不可變純值，方法返回後即可釋放。沒有連線、租約、背景工作或跨案共用狀態。
本檔僅證明交易內容與拒絕條件，正式權限、同交易收據及 F4 派送由各自的實機驗收判定。
*/
#nullable enable
using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>以固定三順位的排班驗證每筆交易的主鍵及原生版本都來自同一次讀回。</summary>
public sealed class D365ServiceRosterDraftTests
{
    /// <summary>同名的三位候選必須保有各自主鍵，重複會友或資料列則須在送出前拒絕。</summary>
    [Fact]
    public void CreatePreservesDistinctIdsAndRejectsDuplicateIdentity()
    {
        var draft = Draft();
        var rows = D365ServiceSlotStore.BuildDraftRows(draft, DateTime.UtcNow);
        Assert.Equal(8, rows.Length);
        Assert.Equal(8, rows.Select(row => row.Id).Distinct().Count());
        Assert.All(rows, row => Assert.Equal(draft.Code, row.GetAttributeValue<string>("new_name")));
        Assert.Throws<ArgumentException>(() => D365ServiceSlotStore.BuildDraftRows(
            draft with { ThirdContactId = draft.ContactId }, DateTime.UtcNow));
        Assert.Throws<ArgumentException>(() => D365ServiceSlotStore.BuildDraftRows(
            draft with { SecondCandidateId = draft.CandidateId }, DateTime.UtcNow));
    }

    /// <summary>到期當下僅允許跳過，婉拒與接受限到期前。檢查所有更新共用一個交易，且逐筆套用正確版本。</summary>
    [Theory]
    [InlineData(ServiceInvitationAction.Expire, 24, 3)]
    [InlineData(ServiceInvitationAction.Expire, 23, 0)]
    [InlineData(ServiceInvitationAction.Decline, 1, 3)]
    [InlineData(ServiceInvitationAction.Accept, 1, 2)]
    [InlineData(ServiceInvitationAction.Accept, 24, 0)]
    public void TransitionUsesExpectedVersions(ServiceInvitationAction action, int hours, int count)
    {
        var draft = Draft();
        var start = DateTimeOffset.UtcNow;
        var receipt = new ServiceRosterReceipt(draft, 11, 12, 13, 1, start, null, false);
        var transaction = D365ServiceSlotStore.BuildTransition(draft, receipt, action, start.AddHours(hours));
        Assert.Null(D365ServiceSlotStore.BuildTransition(draft with { ChurchId = Guid.NewGuid() },
            receipt, action, start.AddHours(hours)));
        Assert.Null(D365ServiceSlotStore.BuildTransition(draft, receipt with { AcceptedContactId = draft.ContactId },
            action, start.AddHours(hours)));
        if (count == 0)
        {
            Assert.Null(transaction);
            return;
        }
        Assert.NotNull(transaction);
        var updates = transaction.Requests.Cast<UpdateRequest>().ToArray();
        Assert.Equal(count, updates.Length);
        Assert.All(updates, update => Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior));
        string[] versions = ["11", "12", "13"];
        Assert.Equal(versions.Take(count), updates.Select(update => update.Target.RowVersion));
        Assert.Equal(new[] { draft.SlotId, draft.CandidateId, draft.SecondCandidateId }.Take(count),
            updates.Select(update => update.Target.Id));
        if (count == 2)
            Assert.Equal(draft.ContactId, updates[0].Target.GetAttributeValue<EntityReference>("new_confirmedcontactid").Id);
        else
            Assert.Equal(2, updates[0].Target.GetAttributeValue<int>("new_currentrank"));
    }

    /// <summary>每個案例獨立產生教會、職分、三位會友和八筆固定主鍵，避免跨案例重用任何候選。</summary>
    private static ServiceRosterDraft Draft() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        new DateOnly(2030, 5, 1), "Roster", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
}
