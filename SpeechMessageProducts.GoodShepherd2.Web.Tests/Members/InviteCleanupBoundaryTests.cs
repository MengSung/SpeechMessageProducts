/*
檔案整體說明
目的與定位：G1-7 在離線環境驗證邀請並行測試的清理邊界，避免把其他教會、主體或事件的列當成本輪資料。
主要功能與流程：合成兩個 SDK 實體，逐案替換正式鍵或事件，正常案須識別勝方，異常案須在產生刪除要求前拒絕。
使用邊界與維護：只建立本機暫存目錄與合成資料，不取正式測試鎖。第二把鎖衝突時驗證第一把已釋放，
並由原持有者關閉第二把。目錄由案例在 finally 釋放，無 SDK 連線、背景工作或跨測試狀態。
*/
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>在無外部資料與連線的環境中驗證正式清理前置判定與鎖持有期。</summary>
public sealed class InviteCleanupBoundaryTests
{
    /// <summary>先證明原案有效，再逐一注入識別漂移，確認同一對資料列不能因顯示內容相同而通過。</summary>
    [Theory]
    [InlineData("tenant")]
    [InlineData("channel")]
    [InlineData("subject")]
    [InlineData("winner")]
    [InlineData("loser")]
    [InlineData("failureId")]
    [InlineData("inviteId")]
    [InlineData("contact")]
    [InlineData("hash")]
    public void VerifyRows_RejectsForeignRows(string change)
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var run = new RegistrationDraftLiveTests.InviteRun(scope, Guid.NewGuid(), "digest", Guid.NewGuid(), Guid.NewGuid());
        var invite = new Entity("new_memberinvite", run.Id)
        {
            ["new_tenantid"] = new EntityReference("account", scope.ChurchId),
            ["new_channelid"] = new EntityReference("new_linechannel", scope.ChannelId),
            ["new_purpose"] = new OptionSetValue(100000002),
            ["new_codehash"] = "hash",
            ["new_usedon"] = DateTime.UtcNow,
            ["new_redeemoperationid"] = run.First.ToString("D"),
            ["new_redeemersubjectdigest"] = run.Digest,
            ["statecode"] = new OptionSetValue(0)
        };
        var failure = new Entity("new_inviteredeemfailure", run.FailureId)
        {
            ["new_channelid"] = new EntityReference("new_linechannel", scope.ChannelId),
            ["new_subjectdigest"] = run.Digest,
            ["new_failedattempts"] = 1,
            ["new_recentattempts"] = JsonSerializer.Serialize(new[] { new { OperationId = run.Second } }),
            ["statecode"] = new OptionSetValue(0)
        };
        Assert.Equal(run.First, run.VerifyRows(invite, failure, "hash"));
        switch (change)
        {
            case "tenant": invite["new_tenantid"] = new EntityReference("account", Guid.NewGuid()); break;
            case "channel": failure["new_channelid"] = new EntityReference("new_linechannel", Guid.NewGuid()); break;
            case "subject": failure["new_subjectdigest"] = "other"; break;
            case "winner": invite["new_redeemoperationid"] = Guid.NewGuid().ToString("D"); break;
            case "loser": failure["new_recentattempts"] = "[]"; break;
            case "failureId": failure.Id = Guid.NewGuid(); break;
            case "inviteId": invite.Id = Guid.NewGuid(); break;
            case "contact": invite["new_contactid"] = new EntityReference("contact", Guid.NewGuid()); break;
            case "hash": invite["new_codehash"] = "other"; break;
        }
        Assert.Throws<InvalidOperationException>(() => run.VerifyRows(invite, failure, "hash"));
    }

    /// <summary>用獨立檔案模擬別線持有 LINE，確認取得失敗不會覆寫對方，也不遺留自己的 D365 鎖。</summary>
    [Fact]
    public void AcquireLock_ConflictReleasesOnlyCurrentOwner()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var locks = root.CreateSubdirectory("locks");
            using (var other = RegistrationDraftLiveTests.AcquireLock(root.FullName, "line"))
            {
                Assert.Throws<IOException>(() =>
                {
                    using var first = RegistrationDraftLiveTests.AcquireLock(root.FullName, "d365");
                    using var second = RegistrationDraftLiveTests.AcquireLock(root.FullName, "line");
                });
                Assert.False(File.Exists(Path.Combine(locks.FullName, "d365")));
                Assert.True(other.CanWrite);
            }
            Assert.Empty(locks.GetFiles());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
