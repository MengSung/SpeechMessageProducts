/*
檔案整體說明
目的與定位：驗證 CX-007 本機單張探測沒有預設入口，且管理員工作檔只接受原作業、正式
Channel 與短期 UTC 到期值。測試建立合成組態與固定時鐘輸入，不使用作業檔、真實網站、
測試 SQL、F3 或 LINE。
主要功能與流程：確認正常本機組合不註冊探測服務，並注入額外範圍欄、重複鍵、異常識別與
超期工作、工作站鎖交接內容偏差及容量帳權限缺項。只有正確的固定形狀才交付可比對的純值，實機的 ACL、同站身分與鎖另須取證。
使用邊界與維護：組態與 JSON 只留在單案，完畢確定歸還，不建立網路或背景工作。
*/
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>鎖定單輪探測啟用條件及操作輸入。此套測試只用合成識別與本機主機組合。</summary>
public sealed class T01SiteProbeTests
{
    /// <summary>沒有固定維運控制檔的本機主機不註冊任何 CX-007 背景工作。</summary>
    [Fact]
    public void Composition_DefaultDoesNotRegisterSiteProbe()
    {
        var host = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        using var configuration = host.Configuration;
        configuration.Sources.Clear();
        LaneBComposition.AddLaneB(host);
        Assert.DoesNotContain(host.Services, service => service.ImplementationType == typeof(T01SiteProbe));
    }

    /// <summary>失敗時只公布固定帳表操作，未知旗標不能被解讀為完整的站內 SQL 權限。</summary>
    [Theory]
    [InlineData(63, "")]
    [InlineData(62, "C012.SchemaVersion2")]
    [InlineData(59, "C012.Channel.Insert")]
    [InlineData(31, "C012.Swap.Select")]
    [InlineData(64, "C012.PermissionProjection")]
    public void CapacityPreflight_ReportsExactMissingOperations(int mask, string missing)
    {
        var result = T01SiteProbe.ReadMissingCapacityPermissions(mask);
        if (missing.Length == 0)
            Assert.Empty(result);
        else
            Assert.Equal(missing, Assert.Single(result));
    }

    /// <summary>只接受必要三欄與 UTC 十五至三十分鐘，拒絕任何放寬已核定範圍的欄位。</summary>
    [Theory]
    [InlineData("match")]
    [InlineData("wrong-scope")]
    [InlineData("duplicate")]
    [InlineData("expired")]
    [InlineData("too-far")]
    [InlineData("local-offset")]
    [InlineData("empty-operation")]
    [InlineData("non-string-channel")]
    public void Authorization_OnlyReturnsBoundedOperation(string scenario)
    {
        var now = new DateTimeOffset(2026, 12, 5, 3, 0, 0, TimeSpan.Zero);
        var expiry = scenario switch
        {
            "expired" => now.AddMinutes(-1),
            "too-far" => now.AddMinutes(31),
            "local-offset" => now.AddMinutes(20).ToOffset(TimeSpan.FromHours(8)),
            _ => now.AddMinutes(20)
        };
        var operation = scenario == "empty-operation" ? Guid.Empty : Guid.NewGuid();
        var channel = Guid.NewGuid();
        var ticket = new Dictionary<string, object>
        {
            ["OperationId"] = operation,
            ["ChannelId"] = scenario == "non-string-channel" ? 1 : channel,
            ["ExpiresUtc"] = expiry,
            ["AuthoritySha256"] = new string('A', 64)
        };
        if (scenario == "wrong-scope")
            ticket["ChurchCode"] = "g202";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(ticket);
        if (scenario == "duplicate")
            bytes = System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(bytes)[..^1] +
                $",\"ChannelId\":\"{channel:D}\"}}");

        if (scenario == "match")
            Assert.Equal(new T01SiteProbe.ProbeRequest(operation, channel, expiry, new string('A', 64)), T01SiteProbe.ParseRequest(bytes, now));
        else
            Assert.Throws<InvalidOperationException>(() => T01SiteProbe.ParseRequest(bytes, now));
    }

    /// <summary>
    /// 使用固定時鐘及合成的兩份管理員檔。驗證缺檔、另一輪、VM 同名鎖、錯順序、
    /// 逾期、逾十五分鐘及與啟用檔雜湊不一致均拒絕，沒有供應商呼叫。
    /// </summary>
    [Theory]
    [InlineData("match")]
    [InlineData("missing")]
    [InlineData("different-operation")]
    [InlineData("wrong-machine")]
    [InlineData("wrong-order")]
    [InlineData("expired")]
    [InlineData("future")]
    [InlineData("over-budget")]
    [InlineData("different-digest")]
    public void Authority_RequiresSameOperatorWindow(string scenario)
    {
        var now = new DateTimeOffset(2026, 12, 5, 3, 0, 0, TimeSpan.Zero);
        var operation = Guid.NewGuid();
        var locks = new[] { "test-env-d365.lock", "test-env-sql.lock", "test-env-line.lock" };
        if (scenario == "wrong-order")
            Array.Reverse(locks);
        var start = scenario == "future" ? now.AddMinutes(1) : now.AddMinutes(-1);
        var expiry = scenario switch
        {
            "expired" => now,
            "over-budget" => start.AddMinutes(16),
            _ => now.AddMinutes(12)
        };
        byte[] bytes = scenario == "missing" ? [] : JsonSerializer.SerializeToUtf8Bytes(new
        {
            OperationId = scenario == "different-operation" ? Guid.NewGuid() : operation,
            Machine = scenario == "wrong-machine" ? "D365APP01" : "LENOVO-LEGION",
            StartedUtc = start,
            ExpiresUtc = expiry,
            Locks = locks
        });
        var hash = scenario == "different-digest" ? new string('A', 64) : Convert.ToHexString(SHA256.HashData(bytes));
        var request = new T01SiteProbe.ProbeRequest(operation, Guid.NewGuid(), now.AddMinutes(20), hash);

        if (scenario == "match")
            Assert.Equal(expiry, T01SiteProbe.ValidateAuthority(bytes, request, now));
        else
            Assert.Throws<InvalidOperationException>(() => T01SiteProbe.ValidateAuthority(bytes, request, now));
    }

}
