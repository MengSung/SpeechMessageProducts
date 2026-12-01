/*
檔案整體說明
目的與定位：本檔以合成 Dataverse 資料列檢查 F7 實機的 c123 Logo 寫入與推播清理候選。正向案例須保留正式主鍵與版本，只發布合法的單欄 Update 或 Delete。
主要情境：負向案例對調租戶、移除測試旗標或版本，並注入其他回合的發送關聯值與尚待對帳的狀態。錯誤資料一律不能形成資料庫請求。
使用邊界與維護：各案例的 Entity 與公開 URL 僅屬本測試。沒有遠端連線或檔案，測試方法結束即釋放區域參照。實機還須透過固定測試組織回讀確認。
*/
using System;
using System.IO;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Assets;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>以合成狀態驗證 Logo 更新與發送紀錄的範圍檢查和版本約束。</summary>
public sealed class F7LogoLiveRowsTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Run = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Record = new("33333333-3333-3333-3333-333333333333");
    private static readonly string Sha = new('a', 64);

    /// <summary>c123 已確認且原欄位為空時，可按版本寫入本輪公開 Logo，並驗證獨立回讀。</summary>
    [Fact]
    public void Logo_MatchesManifestAndVersion()
    {
        var account = Account();
        var asset = Logo(Tenant);
        var write = F7LogoLiveRows.CreateLogoUpdate(account, Tenant, asset);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, write.ConcurrencyBehavior);
        Assert.Equal(Tenant, write.Target.Id);
        Assert.Equal("19", write.Target.RowVersion);
        Assert.Single(write.Target.Attributes);
        Assert.Equal(asset.Url.AbsoluteUri, write.Target.GetAttributeValue<string>("new_logourl"));
        account["new_logourl"] = write.Target["new_logourl"];
        F7LogoLiveRows.RequirePublishedAccount(account, Tenant, asset);
    }

    /// <summary>任一約束失敗都不應產生 Update 候選，包含偶然命中的其他業務租戶。</summary>
    [Theory]
    [InlineData("wrong-primary")]
    [InlineData("wrong-code")]
    [InlineData("not-test")]
    [InlineData("not-active")]
    [InlineData("version")]
    [InlineData("prior-logo")]
    [InlineData("other-logo")]
    public void Logo_RejectsOwnershipOrVersionConflict(string reason)
    {
        var account = Account();
        var asset = Logo(Tenant);
        switch (reason)
        {
            case "wrong-primary": account["accountid"] = Run; break;
            case "wrong-code": account["new_tenantcode"] = "c122"; break;
            case "not-test": account["new_istesttenant"] = new OptionSetValue(100000000); break;
            case "not-active": account["statecode"] = new OptionSetValue(1); break;
            case "version": account.RowVersion = "+19"; break;
            case "prior-logo": account["new_logourl"] = asset.Url.AbsoluteUri; break;
            case "other-logo": asset = Logo(Run); break;
        }
        Assert.Throws<InvalidDataException>(() => F7LogoLiveRows.CreateLogoUpdate(account, Tenant, asset));
    }

    /// <summary>撤除僅匹配本輪 Logo 及正式新版本，不得蓋掉其他流程更新的公開圖示。</summary>
    [Fact]
    public void LogoClear_MustMatchPublishedUrlAndFreshVersion()
    {
        var account = Account();
        var asset = Logo(Tenant);
        account["new_logourl"] = asset.Url.AbsoluteUri;
        account.RowVersion = "77";
        var clear = F7LogoLiveRows.CreateLogoClear(account, Tenant, asset);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, clear.ConcurrencyBehavior);
        Assert.Equal("77", clear.Target.RowVersion);
        Assert.Null(Assert.Single(clear.Target.Attributes).Value);
        account["new_logourl"] = Logo(Run).Url.AbsoluteUri;
        Assert.Throws<InvalidDataException>(() => F7LogoLiveRows.CreateLogoClear(account, Tenant, asset));
    }

    /// <summary>正式前置拒絕列只可在明確指定拒絕且 scope 相符時刪除。</summary>
    [Fact]
    public void SendRecord_ExplicitRejectedCleanupKeepsDefaultStrict()
    {
        var row = Sent();
        row["new_result"] = new OptionSetValue((int)SendRecordOutcome.Rejected);
        Assert.Throws<InvalidDataException>(() => F7LogoLiveRows.CreateSendDelete(row, Record, Tenant, Run));
        var delete = F7LogoLiveRows.CreateSendDelete(row, Record, Tenant, Run, SendRecordOutcome.Rejected);
        Assert.Equal(Record, delete.Target.Id);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, delete.ConcurrencyBehavior);
    }

    /// <summary>完整本輪發送證據才准按版本刪除單筆正式紀錄。</summary>
    [Fact]
    public void SendRecord_DeletesExactAcceptedEvent()
    {
        var delete = F7LogoLiveRows.CreateSendDelete(Sent(), Record, Tenant, Run);
        Assert.Equal(Record, delete.Target.Id);
        Assert.Equal("27", delete.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, delete.ConcurrencyBehavior);
    }

    /// <summary>實際接受、精確正式主鍵、發送關聯值與租戶皆為必需。</summary>
    [Theory]
    [InlineData("scope")]
    [InlineData("run")]
    [InlineData("uncertain")]
    [InlineData("missing-count")]
    [InlineData("version")]
    public void SendRecord_RejectsOtherOrUnconfirmedEvent(string reason)
    {
        var row = Sent();
        switch (reason)
        {
            case "scope": row["new_tenant"] = new EntityReference("account", Record); break;
            case "run": row["new_correlationid"] = "f7-live-" + Record.ToString("N"); break;
            case "uncertain": row["new_result"] = new OptionSetValue((int)SendRecordOutcome.Uncertain); break;
            case "missing-count": row.Attributes.Remove("new_messagecount"); break;
            case "version": row.RowVersion = null; break;
        }
        Assert.Throws<InvalidDataException>(() => F7LogoLiveRows.CreateSendDelete(row, Record, Tenant, Run));
    }

    /// <summary>每次回傳新的合成帳戶物件，避免案例互相改寫。</summary>
    private static Entity Account() => new("account", Tenant)
    {
        RowVersion = "19", ["accountid"] = Tenant, ["new_tenantcode"] = "c123", ["statecode"] = new OptionSetValue(0),
        ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001)
    };

    /// <summary>依官方公開路徑格式建立合成值，不讀磁碟與網路。</summary>
    private static PublicAsset Logo(Guid tenant) => new(
        new Uri($"https://gs2-test.speechmessage.com.tw/assets/GoodShepherd2/{tenant:N}/{Sha[..16]}-1234567890abcdef.png"), Sha);

    /// <summary>每案建立已接受的單收件人、單訊息發送紀錄。</summary>
    private static Entity Sent() => new("new_sendrecord", Record)
    {
        RowVersion = "27", ["new_sendrecordid"] = Record, ["new_tenant"] = new EntityReference("account", Tenant),
        ["new_product"] = "GoodShepherd2", ["new_channelkey"] = "2012804957", ["new_correlationid"] = "f7-live-" + Run.ToString("N"),
        ["new_result"] = new OptionSetValue((int)SendRecordOutcome.Accepted), ["new_recipientcount"] = 1, ["new_messagecount"] = 1
    };
}
