/*
檔案整體說明
目的與定位：M1 四個測試租戶建立前的唯讀組合入口，核對好牧人 T01 與好管家測試池後，才將同輪依賴交給 F12、基線讀回和推播組合。
主要功能與流程：借用 M1 三鎖，從部署與交接的固定鍵投影組態；以兩個獨立 SDK 租約核主機、正式名稱、組織鍵及配對 Channel 憑據，關閉後驗雙產品 SQL、公開測試站健康及各自 LINE 控制面與手機。
使用邊界與維護：公開鍵與組織鍵固定於 F3 驗收基線，不使用別名猜測身分、不借用他產品憑據。只在外層已鎖定的單回合借用；呼叫端先排空 SDK、LINE 及下游運作，再釋放本環境，最後解鎖。
資源與驗證：組態快照及兩份 LINE client 僅本環境擁有；失敗時反序回收，不保留已驗 SDK 控制租約。同步 SDK 返回後重查取消，不遺棄連線；LINE 與健康使用有界 HTTP。憑據只留回合記憶體，解碼金鑰即用即清，處置後清除設定參照，不承諾抹除不可變字串。合成案例不會執行實機前置。
*/
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.Security;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Live;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>僅在本輪全部前置成功後交付兩個固定測試範圍；不執行租戶建立、推播或任何清理寫入。</summary>
internal sealed class M1MachineEnvironment : IDisposable
{
    // F3 配發與回復驗收的公開身分：c101–c120 與 b101 寫前基線；不從交接別名推算。
    private static readonly Scope ShepherdScope = new("goodshepherd20", "GoodShepherd2", "goodshepherd20.speechmessage.com.tw",
        new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), "2012804957", "T01");
    private static readonly Scope ButlerScope = new("construction", "GoodButler", "construction.speechmessage.com.tw",
        new Guid("9fec0fec-d8e7-f111-8cce-00155d007916"), "1578694838", "GoodButler");
    private const string TestSite = "https://gs2-test.speechmessage.com.tw";
    private const string OrganizationServicePath = "/XRMServices/2011/Organization.svc";
    private static readonly SearchValues<char> PhoneHex = SearchValues.Create("0123456789abcdef");
    private readonly F5PushLiveLockLease window;
    private OwnedState? owned;

    /// <summary>借用原白名單供 F12 執行核定檢查；本身不是任意組織的連線授權。</summary>
    internal OrganizationCatalog Catalog { get; }
    /// <summary>只分派兩個核定名稱，每次獨立核身；呼叫端唯一擁有取得的 lease。</summary>
    internal IOrganizationConnector Connector { get; }
    /// <summary>借用原 SQL 前置及 F12 共用的唯讀局部快照，禁止保存到回合之外。</summary>
    internal IConfiguration Settings => RequireActive().Settings;
    /// <summary>好牧人核定測試目錄值，不包含服務、使用者或憑據。</summary>
    internal OrganizationDefinition Shepherd { get; }
    /// <summary>好管家核定測試目錄值，不包含服務、使用者或憑據。</summary>
    internal OrganizationDefinition Butler { get; }
    /// <summary>由獨立好牧人控制租約證明的固定正式鍵。</summary>
    internal Guid ShepherdId { get; } = ShepherdScope.Id;
    /// <summary>由獨立好管家控制租約證明的固定正式鍵。</summary>
    internal Guid ButlerId { get; } = ButlerScope.Id;
    /// <summary>與正確產品列及 LINE token 同時核對的 T01 公開鍵。</summary>
    internal string ShepherdChannel { get; } = ShepherdScope.Channel;
    /// <summary>與好管家 F3 驗收基線相同，並由兩個控制面讀回驗證的公開鍵。</summary>
    internal string ButlerChannel { get; } = ButlerScope.Channel;
    /// <summary>已透過 T01 查得的測試手機 LINE 識別，只供本輪記憶體使用，不得輸出。</summary>
    internal string ShepherdPhone => RequireActive().ShepherdPhone;
    /// <summary>已透過好管家 Channel 查得的測試手機 LINE 識別，不從其他產品推斷。</summary>
    internal string ButlerPhone => RequireActive().ButlerPhone;
    /// <summary>供讀回基線借用的 T01 LINE SDK；排空後由本環境唯一處置。</summary>
    internal ILineMessagingClient ShepherdLine => RequireActive().ShepherdLine.Client;
    /// <summary>供讀回基線借用的好管家 LINE SDK；不可跨產品借用或自行處置。</summary>
    internal ILineMessagingClient ButlerLine => RequireActive().ButlerLine.Client;

    /// <summary>只接受兩邊完整證明後移交的資源；正常連線之後仍須逐次驗身分。</summary>
    private M1MachineEnvironment(F5PushLiveLockLease window, OrganizationCatalog catalog, OrganizationDefinition shepherd,
        OrganizationDefinition butler, OwnedState state, IOrganizationConnector source, CancellationToken ct)
    {
        this.window = window;
        Catalog = catalog;
        Shepherd = shepherd;
        Butler = butler;
        owned = state;
        Connector = new VerifiedConnector(source.Connect, () => _ = RequireActive(), ct);
    }

    /// <summary>
    /// 借用實機 M1 三鎖及共用診斷。所有前置均為唯讀；兩組核證、雙 SQL、測試站 health、
    /// LINE Channel 及手機全數通過才發布。失敗不回傳部分快照且不使用其他接線路徑。
    /// </summary>
    internal static async Task<M1MachineEnvironment> OpenAsync(F5PushLiveLockLease window,
        ExceptionDiagnostics diagnostics, CancellationToken lifetime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(diagnostics);
        window.RequireActiveM1();
        lifetime.ThrowIfCancellationRequested();
        ct.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        deadline.CancelAfter(TimeSpan.FromSeconds(110));
        var preflight = deadline.Token;
        ConfigurationRoot? settings = null;
        LineMessagingClientLease? shepherdLine = null;
        LineMessagingClientLease? butlerLine = null;
        try
        {
            var catalog = OrganizationCatalog.Load(DeploymentCli.FindRepositoryRoot());
            var shepherd = RequireTarget(catalog, ShepherdScope);
            var butler = RequireTarget(catalog, ButlerScope);
            string shepherdPhone, butlerPhone, shepherdKey, butlerKey;
            using (var deployment = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly))
            using (var handoff = (ConfigurationRoot)new ConfigurationBuilder()
                .AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build())
            {
                settings = CaptureSettings(deployment, handoff, preflight);
                shepherdPhone = ReadPhone(handoff, ShepherdScope);
                butlerPhone = ReadPhone(handoff, ButlerScope);
                shepherdKey = Required(deployment, ShepherdScope.DeploymentPrefix + "TokenKey", 88);
                butlerKey = Required(deployment, ButlerScope.DeploymentPrefix + "TokenKey", 88);
            }
            if (shepherdKey == butlerKey) throw Rejected("shared-key");
            byte[]? firstKey = null;
            byte[]? secondKey = null;
            var shepherdToken = ReadToken(settings, ShepherdScope);
            var butlerToken = ReadToken(settings, ButlerScope);
            var source = new UserSecretsOrganizationConnector(settings, static (address, user, password) =>
                new OnPremiseClient(address, user, password) { Timeout = TimeSpan.FromSeconds(30) }, catalog);
            try
            {
                firstKey = DecodeKey(shepherdKey);
                secondKey = DecodeKey(butlerKey);
                // 每組控制租約各自驗身分與該產品的加密承載值，完成便釋放，不給之後 F12 重用。
                VerifyDataverseChannel(source, ShepherdScope, firstKey, shepherdToken, preflight);
                VerifyDataverseChannel(source, ButlerScope, secondKey, butlerToken, preflight);
            }
            finally
            {
                if (secondKey is not null) CryptographicOperations.ZeroMemory(secondKey);
                if (firstKey is not null) CryptographicOperations.ZeroMemory(firstKey);
            }

            await M1GoodButlerSqlPreflight.VerifyPairAsync(settings, ShepherdScope.Id, ButlerScope.Id, probe: null, preflight);
            await RequireHealthAsync(preflight);
            using (var http = NewProbeClient())
                await F5PushLiveTests.VerifyHandoffPhoneAsync(http, ShepherdScope.Channel, shepherdPhone, shepherdToken, preflight);
            using (var http = NewProbeClient())
                await VerifyButlerPhoneAsync(http, butlerPhone, butlerToken, preflight);

            preflight.ThrowIfCancellationRequested();
            window.RequireActiveM1();
            shepherdLine = new LineMessagingClientLease(shepherdToken);
            butlerLine = new LineMessagingClientLease(butlerToken);
            var state = new OwnedState(settings, shepherdPhone, butlerPhone, shepherdKey, butlerKey, shepherdLine, butlerLine);
            return new M1MachineEnvironment(window, catalog, shepherd, butler, state, source, lifetime);
        }
        catch (Exception failure)
        {
            Exception? cleanup = null;
            try { Release(butlerLine, shepherdLine, settings); }
            catch (Exception disposing) { cleanup = disposing; }
            var reported = cleanup is null ? failure : new AggregateException("M1 environment and cleanup failed.", failure, cleanup);
            if (cleanup is not null || failure is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                try { _ = diagnostics.Report(reported, "Live3P.M1.MachineEnvironment", notify: false); }
                catch (Exception) { Console.Error.WriteLine("[M1MachineEnvironment] DiagnosticReportingFailed"); }
            }
            if (cleanup is not null) throw reported;
            throw;
        }
    }

    /// <summary>
    /// 僅向同步組合委派借出所選已驗產品的 token 與暫時 64-byte 金鑰。委派須同步複製必要值到
    /// 具明確生命週期的 Gateway 依賴，不能將輸入金鑰、憑據或非同步工作回傳；陣列離開時一定清零。
    /// </summary>
    internal TResult UseChannelCredentials<TResult>(string product, Func<string, byte[], TResult> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var state = RequireActive();
        var scope = product switch
        {
            "GoodShepherd2" => ShepherdScope,
            "GoodButler" => ButlerScope,
            _ => throw Rejected("product")
        };
        var key = DecodeKey(scope == ShepherdScope ? state.ShepherdKey : state.ButlerKey);
        try { return compose(ReadToken(state.Settings, scope), key); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>先禁止再借用，並以固定反序關閉 LINE 與設定；呼叫端先排空取得的租約及 LINE 操作。</summary>
    public void Dispose()
    {
        var state = Interlocked.Exchange(ref owned, null);
        if (state is not null) Release(state.ButlerLine, state.ShepherdLine, state.Settings);
    }

    /// <summary>產生 F12 及 paired SQL 共用的最小設定；只允許同產品同鍵的 SQL 交接來源，沒有共用秘密後備。</summary>
    internal static ConfigurationRoot CaptureSettings(IConfiguration deployment, IConfiguration handoff, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var scope in new[] { ShepherdScope, ButlerScope })
        {
            var prefix = scope.DeploymentPrefix;
            var url = Required(deployment, prefix + "OrganizationUrl", 512);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
                uri.Scheme != Uri.UriSchemeHttps || uri.IdnHost != scope.Host || !uri.IsDefaultPort ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                !string.Equals(uri.AbsolutePath, OrganizationServicePath, StringComparison.OrdinalIgnoreCase))
                throw Rejected("endpoint");
            values.Add(prefix + "OrganizationUrl", url);
            values.Add(prefix + "Username", Required(deployment, prefix + "Username", 512));
            values.Add(prefix + "Password", Required(deployment, prefix + "Password", 8192));
            var sql = deployment[scope.SqlKey] ?? handoff[scope.SqlKey];
            if (string.IsNullOrWhiteSpace(sql) || sql.Length > 8192) throw Rejected("sql-settings");
            values.Add(scope.SqlKey, sql);
            if (handoff[scope.LinePrefix + "ChannelId"] != scope.Channel) throw Rejected("channel-settings");
            values.Add(scope.LinePrefix + "ChannelId", scope.Channel);
            values.Add(scope.LinePrefix + "ChannelAccessToken", ReadToken(handoff, scope));
            _ = ReadPhone(handoff, scope);
        }
        if (values[ShepherdScope.LinePrefix + "ChannelAccessToken"] == values[ButlerScope.LinePrefix + "ChannelAccessToken"])
            throw Rejected("shared-token");
        ct.ThrowIfCancellationRequested();
        return new ConfigurationRoot([new FixedProvider(values)]);
    }

    /// <summary>對照固定目錄名稱、test 類別與核定主機，不允許冰凍後由一般組態改寫組織分類。</summary>
    private static OrganizationDefinition RequireTarget(OrganizationCatalog catalog, Scope scope)
    {
        var target = catalog.GetTest(scope.Organization);
        return target.Name == scope.Organization && target.Kind == "test" && target.Host == "https://" + scope.Host
            ? target : throw Rejected("catalog");
    }

    /// <summary>從獨立唯讀控制租約核對唯一產品列；只解密該筆測試 token，明文僅用於同輪全等比較。</summary>
    private static void VerifyDataverseChannel(IOrganizationConnector source, Scope scope, byte[] key, string token, CancellationToken ct)
    {
        using var lease = ConnectVerified(source.Connect, scope, ct);
        var service = new ReadOnlyOrganizationService(lease.Service);
        var query = new QueryExpression("new_linechannel")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_channelid", "new_product", "new_channeltype", "new_channelstatus",
                "new_accesstokenencrypted")
        };
        query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, scope.Channel);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count != 1) throw Rejected("channel-cardinality");
        var row = result.Entities[0];
        if (row.LogicalName != "new_linechannel" || row.Id == Guid.Empty ||
            row.GetAttributeValue<string>("new_channelid") != scope.Channel ||
            row.GetAttributeValue<string>("new_product") != scope.Product ||
            row.GetAttributeValue<OptionSetValue>("new_channeltype")?.Value != 100000001 ||
            row.GetAttributeValue<OptionSetValue>("new_channelstatus")?.Value != 100000001 ||
            row.GetAttributeValue<string>("new_accesstokenencrypted") is not { Length: >= 1 and <= 4000 } envelope ||
            ChannelTokenProtector.Unprotect(envelope, key) != token)
            throw Rejected("channel-directory");
    }

    /// <summary>同一租約上先後讀正式組織及呼叫身分；不一致時關閉租約且保留原故障。</summary>
    private static OrganizationLease ConnectVerified(Func<string, OrganizationLease> connect, Scope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var lease = connect(scope.Organization);
        try
        {
            var service = new ReadOnlyOrganizationService(lease.Service);
            ct.ThrowIfCancellationRequested();
            var current = service.Execute(new RetrieveCurrentOrganizationRequest());
            ct.ThrowIfCancellationRequested();
            if (current is not RetrieveCurrentOrganizationResponse { Detail: { } detail } ||
                detail.UniqueName != scope.Organization || detail.OrganizationId != scope.Id)
                throw Rejected("organization");
            var who = service.Execute(new WhoAmIRequest());
            ct.ThrowIfCancellationRequested();
            if (who is not WhoAmIResponse identity || identity.OrganizationId != scope.Id || identity.UserId == Guid.Empty)
                throw Rejected("whoami");
            return lease;
        }
        catch (Exception failure)
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException("M1 organization verification and cleanup failed.", failure, cleanup); }
            throw;
        }
    }

    /// <summary>在固定公開測試站逐一查 liveness 與 readiness，僅接受 200；不轉址、不讀本文或傳送憑據。</summary>
    private static async Task RequireHealthAsync(CancellationToken ct)
    {
        using var http = NewProbeClient();
        foreach (var path in new[] { "/health/live", "/health/ready" })
        {
            using var response = await http.GetAsync(TestSite + path, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode != HttpStatusCode.OK) throw Rejected("test-site-health");
        }
    }

    /// <summary>
    /// F5/T01 helper 不接受好管家。以相同 OAuth 證明檢查 client_id 恰一筆且等於核定好管家 ID，
    /// 然後才用同一 token 確認已交接的測試手機；不是 200 不視為已加好友。
    /// </summary>
    internal static async Task VerifyButlerPhoneAsync(HttpClient http, string phone, string token, CancellationToken ct)
    {
        if (!ValidPhone(phone)) throw Rejected("phone");
        ValidateToken(token);
        using (var verify = new HttpRequestMessage(HttpMethod.Post, "https://api.line.me/v2/oauth/verify")
        {
            Content = new FormUrlEncodedContent([new("access_token", token)])
        })
        using (var identity = await http.SendAsync(verify, ct))
        {
            if (identity.StatusCode != HttpStatusCode.OK) throw Rejected("butler-token");
            using var json = JsonDocument.Parse(await identity.Content.ReadAsByteArrayAsync(ct));
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw Rejected("butler-token");
            var seen = false;
            foreach (var property in json.RootElement.EnumerateObject())
            {
                if (!property.NameEquals("client_id")) continue;
                if (seen || property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() != ButlerScope.Channel)
                    throw Rejected("butler-token");
                seen = true;
            }
            if (!seen) throw Rejected("butler-token");
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.line.me/v2/bot/profile/" + phone);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK) throw Rejected("butler-friend");
    }

    /// <summary>一個探測流程一條短命傳輸，禁止共用 cookie、轉址及預設用戶憑據。</summary>
    private static HttpClient NewProbeClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        Credentials = null,
        MaxConnectionsPerServer = 1,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        MaxResponseHeadersLength = 16
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 64 * 1024
    };

    /// <summary>借用入口一致確認仍在同一 M1 窗口，禁止釋放後再取得存放的秘密與 client。</summary>
    private OwnedState RequireActive()
    {
        var state = Volatile.Read(ref owned) ?? throw new ObjectDisposedException(nameof(M1MachineEnvironment));
        window.RequireActiveM1();
        return state;
    }

    /// <summary>即使部分 Dispose 失敗仍遍歷反序三個 owner，且通報保留各個真實錯誤。</summary>
    private static void Release(LineMessagingClientLease? butler, LineMessagingClientLease? shepherd, ConfigurationRoot? settings)
    {
        List<Exception>? failures = null;
        foreach (var owner in new IDisposable?[] { butler, shepherd, settings })
        {
            try { owner?.Dispose(); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        if (failures is not null) throw new AggregateException("M1 environment cleanup failed.", failures);
    }

    /// <summary>只讀本產品 handoff 手機身分，不載入其他產品的鍵或公開人名。</summary>
    private static string ReadPhone(IConfiguration configuration, Scope scope) =>
        configuration[scope.LinePrefix + "AdminUserId"] is { } value && ValidPhone(value) ? value : throw Rejected("phone");

    /// <summary>保證 LINE profile 路徑只接收 canonical U 加 32 碼十六進位小寫。</summary>
    private static bool ValidPhone(string value) =>
        value is { Length: 33 } && value[0] == 'U' && value.AsSpan(1).IndexOfAnyExcept(PhoneHex) < 0;

    /// <summary>只以既定的 scope 找憑據；長度與標頭安全檢查不印出秘密。</summary>
    private static string ReadToken(IConfiguration configuration, Scope scope)
    {
        var value = Required(configuration, scope.LinePrefix + "ChannelAccessToken", 2048);
        ValidateToken(value);
        return value;
    }

    /// <summary>共用 F5 token 輸入規格，拒絕不安全的標頭值及過長憑據。</summary>
    private static void ValidateToken(string value)
    {
        if (value.Length is < 1 or > 2048) throw Rejected("token");
        try { _ = new LineChannelCredential(value); }
        catch (ArgumentException) { throw Rejected("token"); }
    }

    /// <summary>只接受 canonical 64-byte Base64；格式錯誤時清掉任何已解碼位元組才拒絕。</summary>
    private static byte[] DecodeKey(string encoded)
    {
        var key = new byte[64];
        if (encoded.Length == 88 && Convert.TryFromBase64String(encoded, key, out var length) &&
            length == key.Length && string.Equals(Convert.ToBase64String(key), encoded, StringComparison.Ordinal))
            return key;
        CryptographicOperations.ZeroMemory(key);
        throw Rejected("token-key");
    }

    /// <summary>讀取單一有界必要值，沒有預設值、未知 provider 或錯誤回顯。</summary>
    private static string Required(IConfiguration provider, string key, int maximum) =>
        provider[key] is { } value && value.Length <= maximum && !string.IsNullOrWhiteSpace(value)
            ? value : throw Rejected("required-setting");

    /// <summary>只回報本類別定義的安全步驟代號，不含原始回應、URL、使用者或憑據。</summary>
    private static InvalidDataException Rejected(string phase) => new("M1 machine preflight refused: " + phase + ".");

    /// <summary>純值固定範圍；部署及交接前綴僅用來取所在範圍的設定，不是身分證明。</summary>
    private sealed record Scope(string Organization, string Product, string Host, Guid Id, string Channel, string Alias)
    {
        /// <summary>只允許此核定組織的部署來源。</summary>
        internal string DeploymentPrefix => "Deployment:Organizations:" + Organization + ":";
        /// <summary>只允許此核定公開鍵配對的交接來源。</summary>
        internal string LinePrefix => "ThreeProducts:Line:" + Alias + ":";
        /// <summary>固定產品清理路徑，不允許全域連線後備。</summary>
        internal string SqlKey => "TestTenants:Products:" + Product + ":SchedulingConnectionString";
    }

    /// <summary>只於同輪借用的設定、手機、金鑰及 LINE owner；環境排空處置後解除整個參考。</summary>
    private sealed class OwnedState(ConfigurationRoot settings, string shepherdPhone, string butlerPhone, string shepherdKey,
        string butlerKey, LineMessagingClientLease shepherdLine, LineMessagingClientLease butlerLine)
    {
        /// <summary>F12 及連線每次都借用同一唯讀投影。</summary>
        internal ConfigurationRoot Settings { get; } = settings;
        /// <summary>只在同輪 T01 的 F12 或推播使用。</summary>
        internal string ShepherdPhone { get; } = shepherdPhone;
        /// <summary>只在同輪好管家的 F12 或推播使用。</summary>
        internal string ButlerPhone { get; } = butlerPhone;
        /// <summary>只為同輪 T01 Gateway 短暫解碼。</summary>
        internal string ShepherdKey { get; } = shepherdKey;
        /// <summary>只為同輪好管家 Gateway 短暫解碼。</summary>
        internal string ButlerKey { get; } = butlerKey;
        /// <summary>好牧人基線的獨占 LINE SDK owner。</summary>
        internal LineMessagingClientLease ShepherdLine { get; } = shepherdLine;
        /// <summary>好管家基線的獨占 LINE SDK owner。</summary>
        internal LineMessagingClientLease ButlerLine { get; } = butlerLine;
    }

    /// <summary>投影 provider 擁有單回合資料；F12 與 SQL 間設定不可變，關閉後原資料參照解除。</summary>
    private sealed class FixedProvider : ConfigurationProvider, IDisposable
    {
        /// <summary>接管本方法已驗證的唯一字典，根組態成為 provider 的處置 owner。</summary>
        internal FixedProvider(Dictionary<string, string?> values) => Data = values;
        /// <summary>拒絕寫入，避免已驗證的 SQL／LINE 值在前置與 F12 間改變。</summary>
        public override void Set(string key, string? value) => throw new InvalidOperationException("M1 settings are read-only.");
        /// <summary>排空後解除全部設定參照，不聲稱可抹除已借給呼叫端的字串。</summary>
        public void Dispose() => Data.Clear();
    }

    /// <summary>固定名稱分派與每次租約核身；不保存 SDK client 或把失敗租約交給下游。</summary>
    internal sealed class VerifiedConnector(Func<string, OrganizationLease> connect, Action requireActive,
        CancellationToken ct) : IOrganizationConnector
    {
        /// <summary>先核窗口及精確名稱才建立獨占連線，成功後移轉租約給 caller。</summary>
        public OrganizationLease Connect(string organization)
        {
            requireActive();
            var scope = organization switch
            {
                "goodshepherd20" => ShepherdScope,
                "construction" => ButlerScope,
                _ => throw Rejected("connector-scope")
            };
            return ConnectVerified(connect, scope, ct);
        }
    }
}
