/*
檔案整體說明
目的與定位：F9 實機清理的離線刪除計畫；確認同一測試租戶的兩審核單及一發送紀錄才可進同一筆條件交易。
主要功能與流程：用合成 SDK Entity 建立已回讀的三列候選，檢查精確主鍵、範圍及版本，也注入缺版本、異租戶、未知發送與錯事件等故障。
故障注入與斷言：無論衝突出在哪一列都不可發布部分刪除候選；三筆有效請求必須使用共同 ExecuteTransaction 並逐筆以 IfRowVersionMatches 鎖住指定列。
使用邊界與維護：本案不連任何組織，也不對測試或正式資料呼叫Delete；合成資料僅活至測試結束，不建立需清理的外部資源。
*/
using System;
using System.IO;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>刪除前的純值契約，不用草稿主鍵、姓名或發送HTTP結果代替正式列。</summary>
public sealed class F9ApprovalLiveCleanupTests
{
    /// <summary>完整同租戶候選發布三個精確主鍵及版本，不帶呼叫端的整個 Entity。</summary>
    [Fact]
    public void ConfirmsOwnedRows_EmitsSingleConditionalTransaction()
    {
        var f = new Rows();
        var request = F9ApprovalLiveCleanup.CreateRequest(f.Tenant, f.First, f.Second, f.Sent, f.Expected);
        Assert.True(request.ReturnResponses);
        Assert.Collection(request.Requests, first => Verify(first, f.Sent), second => Verify(second, f.Second), third => Verify(third, f.First));
    }

    /// <summary>任一缺欄、錯租戶、錯版本或不確定發送均拒絕整個刪除交易。</summary>
    [Theory]
    [InlineData("wrong-id")]
    [InlineData("duplicate-id")]
    [InlineData("wrong-tenant")]
    [InlineData("wrong-subject")]
    [InlineData("wrong-correlation")]
    [InlineData("wrong-product")]
    [InlineData("wrong-channel")]
    [InlineData("unknown-send")]
    [InlineData("no-version")]
    [InlineData("unsafe-version")]
    [InlineData("not-test")]
    [InlineData("wrong-code")]
    public void AmbiguousOwnership_NoDeleteCandidate(string fault)
    {
        var f = new Rows();
        switch (fault)
        {
            case "wrong-id": f.Sent.Id = Guid.NewGuid(); break;
            case "duplicate-id": f.Second.Id = f.First.Id; break;
            case "wrong-tenant": f.Second["new_tenantid"] = new EntityReference("account", Guid.NewGuid()); break;
            case "wrong-subject": f.First["new_subjectid"] = Guid.NewGuid().ToString("N"); break;
            case "wrong-correlation": f.Sent["new_correlationid"] = "other-run"; break;
            case "wrong-product": f.Sent["new_product"] = "GoodButler"; break;
            case "wrong-channel": f.Sent["new_channelkey"] = "2012804966"; break;
            case "unknown-send": f.Sent["new_result"] = new OptionSetValue((int)SendRecordOutcome.Uncertain); break;
            case "no-version": f.First.RowVersion = null; break;
            case "unsafe-version": f.First.RowVersion = "+6142"; break;
            case "not-test": f.Tenant["new_istesttenant"] = new OptionSetValue(100000000); break;
            case "wrong-code": f.Tenant["new_tenantcode"] = "c123"; break;
        }
        Assert.Throws<InvalidDataException>(() => F9ApprovalLiveCleanup.CreateRequest(f.Tenant, f.First, f.Second, f.Sent, f.Expected));
    }

    /// <summary>只核對 SDK 真條件刪除，不能把版本驗證僅留在呼叫前的本機判斷。</summary>
    private static void Verify(OrganizationRequest actual, Entity original)
    {
        var delete = Assert.IsType<DeleteRequest>(actual);
        Assert.Equal(original.Id, delete.Target.Id);
        Assert.Equal(original.LogicalName, delete.Target.LogicalName);
        Assert.Equal(original.RowVersion, delete.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, delete.ConcurrencyBehavior);
    }

    /// <summary>每案自有的完整合成 Entity 與獨立預期值，故障時不修改權威預期。</summary>
    private sealed class Rows
    {
        /// <summary>固定測試c122租戶，含直接查詢回應應帶的伺服器識別欄。</summary>
        internal Entity Tenant { get; }
        /// <summary>第一張卡正式決定列。</summary>
        internal Entity First { get; }
        /// <summary>第二張卡正式決定列。</summary>
        internal Entity Second { get; }
        /// <summary>第二張卡推播的已接受正式紀錄。</summary>
        internal Entity Sent { get; }
        /// <summary>清冊先前確認的單輪識別，不從受測回應反推。</summary>
        internal F9ApprovalLiveCleanup.Identity Expected { get; }
        /// <summary>建立一組相符候選；不同表與事件主鍵都互相獨立。</summary>
        internal Rows()
        {
            Guid tenant = Guid.NewGuid(), first = Guid.NewGuid(), second = Guid.NewGuid(), sent = Guid.NewGuid();
            Guid firstSubject = Guid.NewGuid(), secondSubject = Guid.NewGuid();
            Expected = new(tenant, first, second, sent, firstSubject, secondSubject, "2012804957", "f9-live-" + Guid.NewGuid().ToString("N"));
            Tenant = new Entity("account", tenant) { ["accountid"] = tenant, ["new_tenantcode"] = "c122",
                ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001), ["statecode"] = new OptionSetValue(0) };
            First = Approval(first, tenant, firstSubject, 100000001, "123");
            Second = Approval(second, tenant, secondSubject, 100000000, "456");
            Sent = new Entity("new_sendrecord", sent) { ["new_sendrecordid"] = sent, ["new_tenant"] = new EntityReference("account", tenant),
                ["new_product"] = "GoodShepherd2", ["new_channelkey"] = Expected.Channel, ["new_correlationid"] = Expected.Correlation,
                ["new_result"] = new OptionSetValue((int)SendRecordOutcome.Accepted), RowVersion = "789" };
        }

        /// <summary>合成精確事件表、lookup及版本，不能用任意名稱作為刪除依據。</summary>
        private static Entity Approval(Guid id, Guid tenant, Guid subject, int status, string version) => new("new_approval", id)
        {
            ["new_approvalid"] = id, ["new_tenantid"] = new EntityReference("account", tenant), ["new_type"] = "f9_live",
            ["new_subjectentity"] = "new_approval", ["new_subjectid"] = subject.ToString("N"),
            ["new_status"] = new OptionSetValue(status), RowVersion = version
        };
    }
}
