/*
檔案整體說明
目的與定位：F11 測試站每日工作前置的可服務目錄契約，只以合成資料驗證核定集合不會混入正式 Channel。
主要功能與流程：提供兩筆可服務的測試列與一筆不可服務的僅登錄列；注入狀態改變、未知列、重複鍵、重複正式主鍵、空主鍵及錯產品，斷言任何差異都在觸發前拒絕。
使用邊界與維護：測試呼叫純驗證器，不建立 D365、SQL 或 LINE client，不載入部署設定、密文或登入資訊；所有候選及錯誤在當案釋放，不代表測試站實機結果。
*/
using System;
using System.IO;
using Microsoft.Xrm.Sdk;
using ToolUtilityNameSpace.Channels;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>以真 SDK 資料形狀驗完整集合，不以名稱去重或從未知資料推定授權。</summary>
public sealed class F11DirectoryScopeTests
{
    /// <summary>唯有固定的兩筆營運中與一筆僅登錄被接納；回傳原記錄的正式主鍵，不重組或刪除。</summary>
    [Fact]
    public void ApprovedTestRows_ReturnTwoEligibleAndOneRegistered()
    {
        var rows = Candidate();
        var result = F11DirectoryScope.Validate(rows, moreRecords: false);
        Assert.Equal(2, result.Eligible);
        Assert.Equal(1, result.Registered);
    }

    /// <summary>正式 Channel 可服務、未知、重複、錯產品及殘缺資料皆拒絕；不作部分發布。</summary>
    [Theory]
    [InlineData("registered-became-operating")]
    [InlineData("unknown")]
    [InlineData("duplicate-key")]
    [InlineData("duplicate-id")]
    [InlineData("missing-id")]
    [InlineData("wrong-product")]
    [InlineData("missing-status")]
    [InlineData("extra-page")]
    public void InvalidDirectory_FailsClosed(string fault)
    {
        var rows = Candidate();
        switch (fault)
        {
            case "registered-became-operating": rows[2]["new_channelstatus"] = new OptionSetValue((int)DirectoryChannelStatus.Operating); break;
            case "unknown": rows[1]["new_channelid"] = "2000000000"; break;
            case "duplicate-key": rows[1]["new_channelid"] = rows[0]["new_channelid"]; break;
            case "duplicate-id": rows[1].Id = rows[0].Id; break;
            case "missing-id": rows[1].Id = Guid.Empty; break;
            case "wrong-product": rows[1]["new_product"] = "GoodButler"; break;
            case "missing-status": rows[1].Attributes.Remove("new_channelstatus"); break;
        }
        Assert.Throws<InvalidDataException>(() => F11DirectoryScope.Validate(rows, fault == "extra-page"));
    }

    /// <summary>每次產生新的合成正式主鍵；公開測試鍵僅代表核定集合，不攜帶憑證。</summary>
    private static Entity[] Candidate() =>
    [
        Row("2012804957", DirectoryChannelStatus.Operating),
        Row("2012804966", DirectoryChannelStatus.Operating),
        Row("1548216924", DirectoryChannelStatus.Registered)
    ];

    /// <summary>保留來源邏輯名稱及 choice 型別，故障注入只修改本案一列。</summary>
    private static Entity Row(string key, DirectoryChannelStatus status) => new("new_linechannel", Guid.NewGuid())
    {
        ["new_channelid"] = key, ["new_product"] = "GoodShepherd2",
        ["new_channelstatus"] = new OptionSetValue((int)status)
    };
}
