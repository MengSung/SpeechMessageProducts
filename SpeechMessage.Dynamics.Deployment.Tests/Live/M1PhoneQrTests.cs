/*
檔案整體說明
目的與定位：驗證 M1 手機 QR 交付只用核定 LIFF／T01 與本輪 c002。
主要功能與流程：以合成 app、bot、邀請與租戶正式鍵核對精確目的地，注入錯 app、非 T01、錯 bot 或非正式識別。
使用邊界與維護：只在隔離的合成 ACL 根寫圖檔與碼，故障後驗證整輪清理；不讀真憑據、不開網路，所有值只屬本案。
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

    /// <summary>以合成文字與本機圖測試私有交付及確定性清理；檔名不能帶碼，同輪重寫必拒絕。</summary>
    [Fact]
    public void PrivateCodeAndQrAreRemovedTogether()
    {
        if (!OperatingSystem.IsWindows()) return;
        var parent = Directory.CreateTempSubdirectory("m1-short-code-");
        var path = Path.Combine(parent.FullName, "private");
        const string code = "ABCDEFGH";
        var round = Guid.NewGuid();
        try
        {
            M1PhonePrivateDirectory.Create(path);
            using (var delivery = new M1PhoneQr(path))
            {
                var invite = new TestInviteResult(Guid.NewGuid(), code, DateTimeOffset.UtcNow.AddMinutes(25), "2012804957", "");
                var destination = M1PhoneQr.BuildDestinations("2000000001-Synthetic_QA", "2000000001", "@fixture", invite, Guid.NewGuid(), round);
                delivery.WriteInvite(destination, code);
                Assert.Equal(code + "\r\n", File.ReadAllText(Path.Combine(path, "invite-c002-code.txt")));
                Assert.True(File.Exists(Path.Combine(path, "invite-c002.png")));
                Assert.DoesNotContain(code, destination.Invite, StringComparison.Ordinal);
                Assert.Throws<IOException>(() => delivery.WriteInvite(destination, code));
            }
            Assert.False(Directory.Exists(path));
        }
        finally { parent.Delete(recursive: true); }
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
        const string token = "ABCDEFGH";
        var round = new Guid("14287eba-4bcc-41d2-bf39-e6ba80bd13dc");
        var invite = new TestInviteResult(Guid.NewGuid(), fault == "bad-token" ? "../x" : token,
            DateTimeOffset.UtcNow.AddMinutes(29), fault == "wrong-channel" ? "2012804966" : "2012804957", "");
        var tenant = fault == "empty-tenant" ? Guid.Empty : new Guid("1b770ddb-7cea-4e16-bc0a-f6c8c42eef87");
        var login = fault == "wrong-login" ? "2000009999" : "2000000001";
        var basic = fault == "bad-basic" ? "@open/path" : "@c002-test";
        var configuredApp = fault == "bad-app" ? app + "/../escape" : app;

        if (fault == "pass")
        {
            var urls = M1PhoneQr.BuildDestinations(configuredApp, login, basic, invite, tenant, round);
            Assert.Equal("https://liff.line.me/2000000001-Synthetic_QA/enroll?round=14287eba4bcc41d2bf39e6ba80bd13dc", urls.Invite);
            Assert.Empty(new Uri(urls.Invite).Fragment);
            Assert.DoesNotContain(token, urls.Invite, StringComparison.Ordinal);
            Assert.Equal("https://line.me/R/ti/p/%40c002-test", urls.Friend);
            Assert.Equal("https://liff.line.me/2000000001-Synthetic_QA/whoami?probe=1b770ddb-7cea-4e16-bc0a-f6c8c42eef87", urls.WhoAmI);
            Assert.Empty(new Uri(urls.WhoAmI).Fragment);
            Assert.DoesNotContain(token, urls.WhoAmI, StringComparison.Ordinal);
        }
        else Assert.Throws<InvalidDataException>(() => M1PhoneQr.BuildDestinations(configuredApp, login, basic, invite, tenant, round));
    }
}
