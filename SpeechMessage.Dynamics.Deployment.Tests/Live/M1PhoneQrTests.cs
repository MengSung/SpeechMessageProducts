/*
檔案整體說明
目的與定位：驗證 M1 手機 QR 交付只用核定 LIFF／T01 與本輪 c002。
主要功能與流程：以合成 app、bot、邀請與租戶正式鍵核對精確目的地，注入錯 app、非 T01、錯 bot 或非正式識別。
使用邊界與維護：測試不寫圖檔、不讀真憑據、不開網路；所有值只屬本案。
*/
using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護測試站 QR 的路由與租戶邊界，不將參數拿來授權任何人。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1PhoneQrTests
{
    /// <summary>在 Windows 暫存根實際檢查新手機目錄及其圖檔不可繼承其他身分權限；重入及普通目錄不能當成本輪 owner。</summary>
    [Fact]
    public void WindowsDeliveryDirectory_HasOnlyItsOwnerAndSystem()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidOperationException();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var root = Directory.CreateTempSubdirectory("m1-phone-acl-");
        var path = Path.Combine(root.FullName, "private");
        var child = Path.Combine(path, "synthetic-qr.png");
        try
        {
            M1PhonePrivateDirectory.Create(path);
            Assert.Throws<InvalidDataException>(() => M1PhonePrivateDirectory.Create(path));
            Assert.Throws<InvalidDataException>(() => M1PhonePrivateDirectory.RequireCurrentOwner(root.FullName));
            M1PhonePrivateDirectory.RequireCurrentOwner(path);
            File.WriteAllText(child, "synthetic");
            var acl = new FileInfo(child).GetAccessControl(AccessControlSections.Access);
            foreach (var rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>())
                Assert.True(rule.IdentityReference == owner || rule.IdentityReference == system);
        }
        finally
        {
            File.Delete(child);
            if (Directory.Exists(path)) Directory.Delete(path);
            root.Delete();
        }
    }

    /// <summary>唯一受信來源是已核對登入 Channel 的 app、原 T01 bot 資訊與同輪 c002 的會員邀請。</summary>
    [Theory]
    [InlineData("pass")]
    [InlineData("bad-app")]
    [InlineData("wrong-login")]
    [InlineData("wrong-channel")]
    [InlineData("bad-basic")]
    [InlineData("bad-token")]
    [InlineData("empty-tenant")]
    public void DestinationsAreLimitedToTheFixedTestLane(string fault)
    {
        const string app = "2000000001-Synthetic_QA";
        const string token = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        var invite = new TestInviteResult(Guid.NewGuid(), fault == "bad-token" ? "../x" : token,
            DateTimeOffset.UtcNow.AddMinutes(29), fault == "wrong-channel" ? "2012804966" : "2012804957", "");
        var tenant = fault == "empty-tenant" ? Guid.Empty : new Guid("1b770ddb-7cea-4e16-bc0a-f6c8c42eef87");
        var login = fault == "wrong-login" ? "2000009999" : "2000000001";
        var basic = fault == "bad-basic" ? "@open/path" : "@c002-test";
        var configuredApp = fault == "bad-app" ? app + "/../escape" : app;

        if (fault == "pass")
        {
            var urls = M1PhoneQr.BuildDestinations(configuredApp, login, basic, invite, tenant);
            Assert.Equal("https://liff.line.me/2000000001-Synthetic_QA?liff.state=enroll#token=" + token, urls.Invite);
            Assert.Equal("https://line.me/R/ti/p/%40c002-test", urls.Friend);
            Assert.Equal("https://gs2-test.speechmessage.com.tw/liff/whoami.html?probe=1b770ddb-7cea-4e16-bc0a-f6c8c42eef87", urls.WhoAmI);
        }
        else Assert.Throws<InvalidDataException>(() => M1PhoneQr.BuildDestinations(configuredApp, login, basic, invite, tenant));
    }
}
