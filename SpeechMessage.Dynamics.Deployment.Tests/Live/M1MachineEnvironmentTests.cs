/*
檔案整體說明
目的與定位：以離線案例保護 M1 機器前置的固定兩組織、公開 Channel、產品專屬來源及租約核身契約。
主要功能與流程：使用記憶體組態及合成 SDK 回應注入跨產品公開鍵、帶使用者資料的端點、缺本產品憑據及錯組織回應。核對設定投影、拒絕時的零連線，以及失敗租約確實釋放。
使用邊界與維護：測試擁有組態及替身租約，離開個案即處置；沒有 User Secrets、網路、資料庫或推播操作。這些斷言不等同實機 SQL、健康或 LINE 身分結果。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>針對單輪前置的公開投影及租約邊界驗證拒絕行為，不選取任何實機測試。</summary>
public sealed class M1MachineEnvironmentTests
{
    private const string Shepherd = "Deployment:Organizations:goodshepherd20:";
    private const string Butler = "Deployment:Organizations:construction:";
    private const string T01 = "ThreeProducts:Line:T01:";
    private const string ButlerLine = "ThreeProducts:Line:GoodButler:";
    private const string ShepherdSql = "TestTenants:Products:GoodShepherd2:SchedulingConnectionString";
    private const string ButlerSql = "TestTenants:Products:GoodButler:SchedulingConnectionString";

    /// <summary>投影保留各自 SQL 與固定公開鍵，不讓其他組織、備用 Channel 或目錄金鑰進入 F12 組態。</summary>
    [Fact]
    public void CaptureSettings_OnlyCopiesTwoProductScopes()
    {
        using var deployment = Config(Deployment());
        using var handoff = Config(Handoff());
        using var settings = M1MachineEnvironment.CaptureSettings(deployment, handoff, CancellationToken.None);
        Assert.Equal("shepherd-sql", settings[ShepherdSql]);
        Assert.Equal("butler-sql", settings[ButlerSql]);
        Assert.Equal("2012804957", settings[T01 + "ChannelId"]);
        Assert.Equal("1578694838", settings[ButlerLine + "ChannelId"]);
        Assert.Null(settings["Deployment:Organizations:association:Password"]);
        Assert.Null(settings["ThreeProducts:Line:T02:ChannelAccessToken"]);
        Assert.Null(settings[Butler + "TokenKey"]);
        Assert.Null(settings[ButlerLine + "AdminUserId"]);
        Assert.Throws<InvalidOperationException>(() => settings[ButlerSql] = "another-sql");
    }

    /// <summary>移除本產品憑據、提供其他公開鍵或污染專屬端點，都須在實機探測之前拒絕。</summary>
    [Theory]
    [InlineData(Butler, "Password", null)]
    [InlineData(Butler, "OrganizationUrl", "https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc")]
    [InlineData(Butler, "OrganizationUrl", "https://user@construction.speechmessage.com.tw/XRMServices/2011/Organization.svc")]
    [InlineData(ButlerLine, "ChannelId", "2012804957")]
    [InlineData(ButlerLine, "ChannelId", "1578694839")]
    [InlineData(ButlerLine, "ChannelAccessToken", null)]
    [InlineData(ButlerLine, "ChannelAccessToken", "shepherd-token")]
    [InlineData(ButlerLine, "AdminUserId", null)]
    [InlineData(ButlerLine, "AdminUserId", "not-a-user-id")]
    public void CaptureSettings_WrongScopeOrMissingProductValue_Rejects(string prefix, string name, string? value)
    {
        var deploymentValues = Deployment();
        var handoffValues = Handoff();
        (prefix == Butler ? deploymentValues : handoffValues)[prefix + name] = value;
        using var deployment = Config(deploymentValues);
        using var handoff = Config(handoffValues);
        Assert.Throws<InvalidDataException>(() =>
            M1MachineEnvironment.CaptureSettings(deployment, handoff, CancellationToken.None));
    }

    /// <summary>核定的同鍵交接 SQL 可用；若只剩共用連線或另一產品的值，不能替代本產品。</summary>
    [Fact]
    public void CaptureSettings_OtherProductOrGlobalSqlCannotReplaceButler()
    {
        var handoffValues = Handoff();
        handoffValues.Remove(ButlerSql);
        handoffValues["TestTenants:SchedulingConnectionString"] = "global-sql";
        using var deployment = Config(Deployment());
        using var handoff = Config(handoffValues);
        Assert.Throws<InvalidDataException>(() =>
            M1MachineEnvironment.CaptureSettings(deployment, handoff, CancellationToken.None));
    }

    /// <summary>未知組織與錯大小寫不得進入底層連線；正確範圍回錯 WhoAmI 時，立即清理而不交出服務。</summary>
    [Fact]
    public void Connect_ForeignScopeOrIdentity_DoesNotPublishLease()
    {
        int connections = 0;
        int releases = 0;
        var connector = new M1MachineEnvironment.VerifiedConnector(
            _ =>
            {
                connections++;
                return new OrganizationLease(
                    M1CleanupBaselineTests.SyntheticReadProxy.Create<IOrganizationService>((_, args) => args?[0] switch
                    {
                        RetrieveCurrentOrganizationRequest => new RetrieveCurrentOrganizationResponse
                        {
                            Results = { ["Detail"] = new OrganizationDetail
                            {
                                UniqueName = "construction",
                                OrganizationId = Guid.Parse("9fec0fec-d8e7-f111-8cce-00155d007916")
                            } }
                        },
                        WhoAmIRequest => new WhoAmIResponse
                        {
                            Results = { ["OrganizationId"] = Guid.NewGuid(), ["UserId"] = Guid.NewGuid() }
                        },
                        _ => throw new NotSupportedException()
                    }),
                    () => releases++);
            }, () => { }, CancellationToken.None);
        Assert.Throws<InvalidDataException>(() => connector.Connect("association"));
        Assert.Throws<InvalidDataException>(() => connector.Connect("Construction"));
        Assert.Equal(0, connections);
        Assert.Throws<InvalidDataException>(() => connector.Connect("construction"));
        Assert.Equal(1, connections);
        Assert.Equal(1, releases);
    }

    /// <summary>用合成 LINE 回應注入跨產品或重複身分；錯誤回應一定沒有 profile 請求，正向只讀一次專屬手機。</summary>
    [Theory]
    [InlineData("""{"client_id":"1578694838"}""", true)]
    [InlineData("""{"client_id":"2012804957"}""", false)]
    [InlineData("""{"client_id":"1578694838","client_id":"1578694838"}""", false)]
    public async Task VerifyButlerPhone_OnlyKnownChannelCanReadProfile(string proof, bool allowed)
    {
        var phone = "U" + new string('2', 32);
        using var handler = new ProbeHandler(proof, phone);
        using var http = new HttpClient(handler, disposeHandler: false);
        var check = M1MachineEnvironment.VerifyButlerPhoneAsync(http, phone, "butler-token", CancellationToken.None);
        if (allowed)
            await check;
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => check);
        Assert.Equal(1, handler.IdentityCalls);
        Assert.Equal(allowed ? 1 : 0, handler.ProfileCalls);
    }

    /// <summary>離線替身只接受預期的 OAuth 與 profile 路徑，不建立任何網路資源；個案擁有並釋放。</summary>
    private sealed class ProbeHandler(string proof, string phone) : HttpMessageHandler
    {
        /// <summary>計數用來防止失敗後重試或跳過證明。</summary>
        internal int IdentityCalls { get; private set; }

        /// <summary>錯誤 Channel 身分時必須保留零用戶讀取。</summary>
        internal int ProfileCalls { get; private set; }

        /// <summary>檢查同一合成憑據用於兩次固定請求，並將回應所有權移交給被測方法。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                IdentityCalls++;
                Assert.Equal("https://api.line.me/v2/oauth/verify", request.RequestUri!.AbsoluteUri);
                Assert.Equal("access_token=butler-token", await request.Content!.ReadAsStringAsync(cancellationToken));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(proof) };
            }
            ProfileCalls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.line.me/v2/bot/profile/" + phone, request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("butler-token", request.Headers.Authorization?.Parameter);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    /// <summary>每案建立新記憶體來源，放入不應外洩的合成設定，用以驗證精確投影。</summary>
    private static Dictionary<string, string?> Deployment() => new(StringComparer.OrdinalIgnoreCase)
    {
        [Shepherd + "OrganizationUrl"] = "https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc",
        [Shepherd + "Username"] = "shepherd-user",
        [Shepherd + "Password"] = "shepherd-password",
        [Butler + "OrganizationUrl"] = "https://construction.speechmessage.com.tw/XRMServices/2011/Organization.svc",
        [Butler + "Username"] = "butler-user",
        [Butler + "Password"] = "butler-password",
        [Butler + "TokenKey"] = "not-f12-data",
        [ShepherdSql] = "shepherd-sql",
        ["Deployment:Organizations:association:Password"] = "foreign-password"
    };

    /// <summary>使用僅供形狀驗證的值，不會解析為實機密碼、手機或 SQL 連線。</summary>
    private static Dictionary<string, string?> Handoff() => new(StringComparer.OrdinalIgnoreCase)
    {
        [T01 + "ChannelId"] = "2012804957",
        [T01 + "ChannelAccessToken"] = "shepherd-token",
        [T01 + "AdminUserId"] = "U" + new string('1', 32),
        [ButlerLine + "ChannelId"] = "1578694838",
        [ButlerLine + "ChannelAccessToken"] = "butler-token",
        [ButlerLine + "AdminUserId"] = "U" + new string('2', 32),
        [ButlerSql] = "butler-sql",
        ["ThreeProducts:Line:T02:ChannelAccessToken"] = "foreign-token"
    };

    /// <summary>提供不讀磁碟、呼叫端可確定性釋放的合成組態根。</summary>
    private static ConfigurationRoot Config(Dictionary<string, string?> source) =>
        (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(source).Build();
}
