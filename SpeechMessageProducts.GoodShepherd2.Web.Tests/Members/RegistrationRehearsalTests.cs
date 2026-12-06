/*
檔案整體說明
目的與定位：在完整好牧人 2.0 Web Host 重演 M2 無邀請碼待審與甲身分攜乙代碼的隔離。
主要流程：未綁定的 LINE 主體以甲教會代碼取得票證，送出與兩筆既有 Contact 相同的姓名與電話。
重送同一票證後，按 SDK 寫入順序、草稿與 F9 雙向識別、兩筆候選及原作業識別確認只建立一案。
再從真正 HTTP 路由驗甲教會可見、乙教會同 Channel 無權跨讀，以及甲管理員撤權即拒絕。
同一主機驗乙可讀自己的真實路由，甲帶同一乙代碼與正式 ID 存取時回空本文 403。
紀錄乙的帳戶、會友列版本、配發與當前 SDK 寫入項，驗請求前後的正式身分及寫入內容相同。
使用邊界與維護：只有 Kestrel loopback 使用 TCP，LINE 驗證、SDK 資料、F8 判斷、F5 推播與 F4 排程均為單案替身。
SDK 替身只允許本案預期的四次寫入，透過列版次確認更新，並以分離快照回應查詢。所有資料僅保留至此案結束。
各 HTTP 請求自行持有授權與本文；Host 停止排空後檢查 listener 已關閉、SDK 租約全部歸還且沒有租約被淘汰。
撤權由測試即時切換，沒有使用外部資料庫、手機、憑證或背景排程；實機交易、通知與精確清理需另驗。
*/
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>驗證未邀請的註冊申請、F9 原案重送及管理清單都沿同一正式識別與教會隔離。</summary>
[Collection("F2Host")]
public sealed class RegistrationRehearsalTests
{
    private const string Product = "GoodShepherd2";
    private const string LoginChannel = "2012805991";
    private const string MessagingChannel = "2012804957";
    private const string Name = "王小明";
    private const string Phone = "0912-345-678";
    private const string Applicant = "U00000000000000000000000000000001";
    private const string AdminA = "U00000000000000000000000000000002";
    private const string AdminB = "U00000000000000000000000000000003";
    private const string QueueUrl = "/api/gs2/admin/registration-reviews";
    private static readonly Guid ChurchA = GoodShepherd2TestHost.ChurchA;
    private static readonly Guid ChurchB = GoodShepherd2TestHost.ChurchB;
    private static readonly string[] ExpectedWrites = ["create draft", "reserve approval", "create approval", "link approval"];

    /// <summary>注入兩筆同名同電話會友與一次撤權，核對申請、重送、待審清單與跨教會讀回的決定性結果。</summary>
    [Fact]
    public async Task WithoutInvite_SameNameAndPhoneKeepsOnePendingCaseInItsChurch()
    {
        var data = new DataverseFixture();
        var access = new RehearsalAccess(data);
        var push = new RehearsalPush();
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        scheduler.Setup(value => value.ScheduleRecurringAsync(It.IsAny<JobKey>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<JobScope>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<JobKey, string, string, JobScope, string, CancellationToken>((key, _, _, scope, _, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Assert.Equal("member-draft-expiry", key.Name);
                Assert.Equal(data.Organization, scope.OrganizationId);
            })
            .Returns(Task.CompletedTask);

        using var verifierClient = new HttpClient(new VerificationTransport());
        using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(new LiffIdTokenVerifier(verifierClient, new ChurchClock()));
            services.AddSingleton(data.Manager);
            // 限時票證解密會讀系統 UTC，簽發端也使用同一時基，避免固定測試日期造成過期。
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton(new SchedulingOptions(Product, data.Organization,
                "Server=unopened.example;Database=synthetic;Integrated Security=true;Encrypt=true"));
            services.AddSingleton(scheduler.Object);
            services.AddSingleton<IMenuBuildCapacity>(_ => throw new InvalidOperationException("本案例不執行宮格工作。"));
            services.AddSingleton<IAccessPolicy>(access);
            services.AddSingleton<ILinePushGateway>(push);
            services.AddSingleton<IApprovalActorResolver>(access);
            services.AddSingleton<IApprovalService>(provider => new DataverseApprovalService(data.Acquire, access,
                provider.GetRequiredService<ExceptionDiagnostics>(), Product, data.Organization,
                provider.GetRequiredService<TimeProvider>()));
        });

        await host.InitializeAsync();
        try
        {
            using var initialIdentity = await host.GetAsync("/api/liff/whoami", true, "applicant");
            Assert.Equal(HttpStatusCode.Forbidden, initialIdentity.StatusCode);
            using var ticketResponse = await PostAsync(host, "/api/gs2/register/ticket", new { churchCode = "g201" });
            Assert.Equal(HttpStatusCode.OK, ticketResponse.StatusCode);
            var ticket = (await ticketResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticket").GetString();
            Assert.False(string.IsNullOrEmpty(ticket));

            using var first = await PostAsync(host, "/api/gs2/register/draft", new { name = Name, phone = Phone }, ticket);
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            Assert.Empty(await first.Content.ReadAsStringAsync());

            var originalDraft = Assert.IsType<Entity>(data.Draft);
            var originalApproval = Assert.IsType<Entity>(data.Approval);
            VerifyOriginalCase(data, originalDraft, originalApproval);
            using var replay = await PostAsync(host, "/api/gs2/register/draft", new { name = Name, phone = Phone }, ticket);
            Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
            Assert.Empty(await replay.Content.ReadAsStringAsync());
            Assert.Equal(originalDraft.Id, data.Draft!.Id);
            Assert.Equal(originalDraft.RowVersion, data.Draft.RowVersion);
            Assert.Equal(originalDraft["new_payload"], data.Draft["new_payload"]);
            Assert.Equal(originalApproval.Id, data.Approval!.Id);
            Assert.Equal(originalApproval.RowVersion, data.Approval.RowVersion);

            using var applicantAfterReplay = await host.GetAsync("/api/liff/whoami", true, "applicant");
            Assert.Equal(HttpStatusCode.Forbidden, applicantAfterReplay.StatusCode);
            using var adminQueue = await host.GetAsync(QueueUrl, true, "admin-a");
            Assert.Equal(HttpStatusCode.OK, adminQueue.StatusCode);
            var body = await adminQueue.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(body);
            var item = Assert.Single(document.RootElement.EnumerateArray());
            Assert.Equal(originalDraft.Id, item.GetProperty("id").GetGuid());
            Assert.Equal(Name, item.GetProperty("name").GetString());
            Assert.Equal("678", item.GetProperty("phoneSuffix").GetString());
            Assert.False(item.GetProperty("needsReconciliation").GetBoolean());
            Assert.DoesNotContain(Phone, body, StringComparison.Ordinal);
            Assert.DoesNotContain("0912345678", body, StringComparison.Ordinal);
            Assert.DoesNotContain(Applicant, body, StringComparison.Ordinal);
            Assert.DoesNotContain(originalApproval.GetAttributeValue<string>("new_tokenhash"), body, StringComparison.Ordinal);
            Assert.All(data.Candidates, id => Assert.DoesNotContain(id.ToString(), body, StringComparison.OrdinalIgnoreCase));

            using var foreignQueue = await host.GetAsync($"{QueueUrl}?churchId={ChurchA:D}", true, "admin-b");
            Assert.Equal(HttpStatusCode.OK, foreignQueue.StatusCode);
            Assert.Empty((await foreignQueue.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
            using var foreignSelection = await host.GetAsync($"{QueueUrl}/{originalApproval.Id:D}/selection", true, "admin-b");
            Assert.Equal(HttpStatusCode.Forbidden, foreignSelection.StatusCode);
            Assert.Empty(await foreignSelection.Content.ReadAsStringAsync());

            await VerifyChurchCodeIsolationAsync(host, data);

            access.RevokeAdminA();
            using var revokedQueue = await host.GetAsync(QueueUrl, true, "admin-a");
            Assert.Equal(HttpStatusCode.Forbidden, revokedQueue.StatusCode);
            Assert.Empty(await revokedQueue.Content.ReadAsStringAsync());
            Assert.Equal(new[] { ChurchA, ChurchB }, data.QueueReads.ToArray());
            Assert.Equal(ExpectedWrites, data.Writes.ToArray());
            Assert.Equal($"member-registration-review:{originalApproval.Id:N}", Assert.Single(push.Events));
        }
        finally
        {
            await host.DisposeAsync();
        }

        Assert.True(host.HostStopped);
        Assert.True(host.PortReleased);
        Assert.True(data.Acquires > 0);
        Assert.Equal(data.Acquires, data.Releases);
        Assert.Equal(0, data.Faults);
        Assert.Single(scheduler.Invocations);
    }

    /// <summary>在同一輪用當次甲、乙已綁身分核對 F6。乙代碼與路由目標都取自當次合成權威列。</summary>
    private static async Task VerifyChurchCodeIsolationAsync(GoodShepherd2TestHost host, DataverseFixture data)
    {
        var (accountBefore, contactBefore) = data.ReadChurchB();
        Assert.Equal(ChurchB, accountBefore.Id);
        Assert.Equal(data.ContactB, contactBefore.Id);
        Assert.NotEmpty(accountBefore.RowVersion!);
        Assert.NotEmpty(contactBefore.RowVersion!);
        var code = accountBefore.GetAttributeValue<string>("new_tenantcode");
        Assert.Equal("g202", code);
        var path = $"/api/liff/tenant/{accountBefore.Id:D}/ping?church_code={Uri.EscapeDataString(code)}";

        using var identityA = await host.GetAsync("/api/liff/whoami", true, "admin-a");
        using var identityB = await host.GetAsync("/api/liff/whoami", true, "admin-b");
        Assert.Equal(HttpStatusCode.OK, identityA.StatusCode);
        Assert.Equal(HttpStatusCode.OK, identityB.StatusCode);
        Assert.Equal(ChurchA, (await identityA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenantId").GetGuid());
        Assert.Equal(accountBefore.Id, (await identityB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenantId").GetGuid());
        using var allowed = await host.GetAsync(path, true, "admin-b");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);

        var writesBefore = data.Writes.ToArray();
        Assert.Equal(ExpectedWrites, writesBefore);
        using var denied = await host.GetAsync(path, true, "admin-a");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Empty(await denied.Content.ReadAsByteArrayAsync());
        Assert.Null(denied.Headers.Location);
        Assert.False(denied.Headers.Contains("Set-Cookie"));

        var (accountAfter, contactAfter) = data.ReadChurchB();
        Assert.Equal(accountBefore.Id, accountAfter.Id);
        Assert.Equal(accountBefore.RowVersion, accountAfter.RowVersion);
        Assert.Equal(code, accountAfter.GetAttributeValue<string>("new_tenantcode"));
        Assert.Equal(accountBefore.GetAttributeValue<EntityReference>("new_channelslot").Id,
            accountAfter.GetAttributeValue<EntityReference>("new_channelslot").Id);
        Assert.Equal(contactBefore.Id, contactAfter.Id);
        Assert.Equal(contactBefore.RowVersion, contactAfter.RowVersion);
        Assert.Equal(accountBefore.Id, contactAfter.GetAttributeValue<EntityReference>("parentcustomerid").Id);
        Assert.Equal(writesBefore, data.Writes.ToArray());
        Assert.Equal(data.Acquires, data.Releases);
    }

    /// <summary>以同一申請人送出單次請求；票證屬該次表單作業，回應由測試呼叫端清理。</summary>
    private static async Task<HttpResponseMessage> PostAsync(GoodShepherd2TestHost host, string path,
        object form, string? ticket = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(form) };
        request.Headers.Authorization = new("Bearer", "applicant");
        if (ticket is not null)
            request.Headers.Add("X-Registration-Ticket", ticket);
        return await host.SendAsync(request);
    }

    /// <summary>驗原草稿沒有提早綁定，兩筆同名會友各保留正式 ID，同教會 F9 仍在待審並持有摘要。</summary>
    private static void VerifyOriginalCase(DataverseFixture data, Entity draft, Entity approval)
    {
        Assert.False(draft.Contains("new_contactid"));
        Assert.False(draft.Contains("new_inviteid"));
        Assert.Equal(Applicant, draft.GetAttributeValue<string>("new_lineuserid"));
        Assert.Equal(ChurchA, draft.GetAttributeValue<EntityReference>("new_tenantid").Id);
        Assert.Equal(approval.Id, draft.GetAttributeValue<EntityReference>("new_approvalid").Id);
        Assert.Equal(ChurchA, approval.GetAttributeValue<EntityReference>("new_tenantid").Id);
        Assert.Equal("new_memberdraft", approval.GetAttributeValue<string>("new_subjectentity"));
        Assert.Equal(draft.Id.ToString("N"), approval.GetAttributeValue<string>("new_subjectid"));
        Assert.Equal(100000000, approval.GetAttributeValue<OptionSetValue>("new_status").Value);
        Assert.False(approval.Contains("new_decidedat"));
        Assert.False(approval.Contains("new_decidedby"));
        Assert.Matches("^[0-9a-fA-F]{64}$", approval.GetAttributeValue<string>("new_tokenhash"));

        using var payload = JsonDocument.Parse(draft.GetAttributeValue<string>("new_payload"));
        var root = payload.RootElement;
        Assert.NotEqual(Guid.Empty, root.GetProperty("OperationId").GetGuid());
        Assert.Equal(data.Channel, root.GetProperty("ChannelId").GetGuid());
        Assert.Equal(data.Candidates.Order(), root.GetProperty("CandidateContactIds").EnumerateArray().Select(id => id.GetGuid()));
    }

    /// <summary>將三個合成 token 映射至獨立 LINE 主體，查核真實 verifier 的目的與 audience，避免外部網路。</summary>
    private sealed class VerificationTransport : HttpMessageHandler
    {
        /// <summary>在同一次請求中驗證固定目的與欄位，以新回應移交給產品 verifier。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://api.line.me/oauth2/v2.1/verify", request.RequestUri?.AbsoluteUri);
            var fields = (await request.Content!.ReadAsStringAsync(cancellationToken)).Split('&');
            Assert.Contains($"client_id={LoginChannel}", fields);
            var token = Assert.Single(fields, value => value.StartsWith("id_token=", StringComparison.Ordinal));
            var subject = token switch
            {
                "id_token=applicant" => Applicant,
                "id_token=admin-a" => AdminA,
                "id_token=admin-b" => AdminB,
                _ => throw new InvalidOperationException("非本案例的 LIFF 身分。")
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { aud = LoginChannel, sub = subject, exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() })
            };
        }
    }

    /// <summary>保留個案自己的 F8 撤權旗標，每次依正式教會及 Contact 重算，也提供推播收件人的合成解析。</summary>
    private sealed class RehearsalAccess(DataverseFixture data) : IAccessPolicy, IApprovalActorResolver
    {
        private int revoked;

        /// <summary>模擬甲教會在下一次請求前撤回原管理員的審核權限。</summary>
        internal void RevokeAdminA() => Interlocked.Exchange(ref revoked, 1);

        /// <summary>只允許本案兩個管理員在各自教會以教會級權限辦理待審，並即時套用合成撤權。</summary>
        public Task<AccessDecision> AuthorizeAsync(Actor actor, string feature, AccessOperation operation, DataScope target,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(RegistrationReviewHandler.Feature, feature);
            Assert.Equal(AccessOperation.Update, operation);
            Assert.Equal(Product, actor.Product);
            Assert.Null(target.OwnerContactId);
            Assert.Null(target.GroupNodeId);
            var allowed = target.TenantId == actor.TenantId &&
                ((actor.TenantId == ChurchA && actor.ContactId == data.ContactA && Volatile.Read(ref revoked) == 0) ||
                 (actor.TenantId == ChurchB && actor.ContactId == data.ContactB));
            return Task.FromResult(new AccessDecision(allowed, allowed ? ScopeLevel.Tenant : null, allowed ? "allowed" : "denied"));
        }

        /// <summary>只解析原案在甲教會的卡片收件人，Admin B 由真正 F6 清單入口另行解析。</summary>
        public Task<Actor?> ResolveAsync(Guid approvalId, string verifiedChannelKey, string sourceLineUserId,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(data.Approval!.Id, approvalId);
            Assert.Equal(MessagingChannel, verifiedChannelKey);
            Assert.Equal(AdminA, sourceLineUserId);
            return Task.FromResult<Actor?>(new Actor(data.ContactA, ChurchA, Product));
        }
    }

    /// <summary>只接收本案例送出的待審卡，僅記事件鍵，卡片內容不留存也不送往 LINE。</summary>
    private sealed class RehearsalPush : ILinePushGateway
    {
        /// <summary>供最終斷言的原案推播事件，重送不得增加。</summary>
        internal ConcurrentQueue<string> Events { get; } = new();

        /// <summary>確認唯一管理員、同租戶與合成 Channel，立即給出合成接受結果。</summary>
        public Task<LinePushGatewayResult> SendAsync(PushScope scope, IReadOnlyList<string> recipientUserIds,
            IReadOnlyList<ISendMessage> messages, MessageCategory category, string correlationId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(Product, scope.Product);
            Assert.Equal(ChurchA, scope.TenantId);
            Assert.Equal(MessagingChannel, scope.ChannelKey);
            Assert.Equal(AdminA, Assert.Single(recipientUserIds));
            Assert.IsType<FlexMessage>(Assert.Single(messages));
            Assert.Equal(MessageCategory.Transactional, category);
            Events.Enqueue(correlationId);
            var result = Activator.CreateInstance(typeof(LinePushGatewayResult),
                BindingFlags.Instance | BindingFlags.NonPublic, binder: null,
                args: [1, false, PushRejectedReason.None, Array.Empty<SendBatchSummary>()], culture: null);
            return Task.FromResult(Assert.IsType<LinePushGatewayResult>(result));
        }
    }

    /// <summary>合成 SDK 邊界以兩筆 Contact 開始，資料列只在本案記憶體中出版，並嚴查允許的寫入與版次。</summary>
    private sealed class DataverseFixture
    {
        private const string DraftTable = "new_memberdraft";
        private const string ApprovalTable = "new_approval";
        private readonly Mock<IOrganizationService> sdk = new(MockBehavior.Strict);
        private readonly object entities = new();
        private readonly Guid sdkUser = Guid.NewGuid();
        private readonly Guid businessUnit = Guid.NewGuid();
        private readonly Guid slotA = Guid.NewGuid();
        private readonly Guid slotB = Guid.NewGuid();
        private readonly Entity accountB;
        private readonly Entity contactB;
        private Entity? draft;
        private Entity? approval;
        private int acquires;
        private int releases;
        private int faults;

        /// <summary>固定於此回合的合成 goodshepherd20 組織識別，WhoAmI 與排程設定共用。</summary>
        internal Guid Organization { get; } = Guid.NewGuid();

        /// <summary>兩間教會共用同一合成 Messaging Channel 正式主鍵。</summary>
        internal Guid Channel { get; } = Guid.NewGuid();

        /// <summary>甲教會管理員的正式 Contact 識別。</summary>
        internal Guid ContactA { get; } = Guid.NewGuid();

        /// <summary>乙教會管理員的正式 Contact 識別，與甲隔離。</summary>
        internal Guid ContactB { get; } = Guid.NewGuid();

        /// <summary>名稱與電話相同但具有不同穩定 ID 的既有正式 Contact。</summary>
        internal IReadOnlyList<Guid> Candidates { get; } = [Guid.NewGuid(), Guid.NewGuid()];

        /// <summary>Web Port 借用的合成組織管理器，所有租約均由當次作業處置。</summary>
        internal IDataverseConnectionManager Manager { get; }

        /// <summary>草稿現況的分離快照，避免 HTTP 處理端與斷言讀取共享可變 Entity。</summary>
        internal Entity? Draft { get { lock (entities) return draft is null ? null : Snapshot(draft); } }

        /// <summary>F9 現況的分離快照，供核對原案識別及未決狀態。</summary>
        internal Entity? Approval { get { lock (entities) return approval is null ? null : Snapshot(approval); } }

        /// <summary>本次有成功回傳給產品的租約數，停止後須與歸還數吻合。</summary>
        internal int Acquires => Volatile.Read(ref acquires);

        /// <summary>已由唯一擁有者歸還的合成租約數。</summary>
        internal int Releases => Volatile.Read(ref releases);

        /// <summary>被產品標記故障的租約數，正常與拒絕操作皆應維持零。</summary>
        internal int Faults => Volatile.Read(ref faults);

        /// <summary>只在 SDK 確認實際寫入後登錄順序，用以證明重送與清單查詢零寫入。</summary>
        internal ConcurrentQueue<string> Writes { get; } = new();

        /// <summary>記錄每次清單查詢的伺服器教會條件，用以查出撤權後仍查資料的錯誤。</summary>
        internal ConcurrentQueue<Guid> QueueReads { get; } = new();

        /// <summary>攔截此案例允許的 SDK 查詢與交易，其他呼叫用 strict mock 立即拒絕。</summary>
        internal DataverseFixture()
        {
            accountB = BuildAccount(ChurchB);
            accountB.RowVersion = "23";
            contactB = Administrator(ChurchB, ContactB, AdminB);
            contactB.RowVersion = "31";

            sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(Execute);
            sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(
                query => ReadMany(Assert.IsType<QueryExpression>(query)));
            sdk.Setup(service => service.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((table, id, columns) =>
                {
                    if (table == "account")
                    {
                        Assert.Equal(ChurchA, id);
                        return Project(Account(id), columns);
                    }
                    Assert.Contains(table, new[] { DraftTable, ApprovalTable });
                    var row = Assert.IsType<Entity>(table == DraftTable ? Draft : Approval);
                    Assert.Equal(row.Id, id);
                    return Project(row, columns);
                });
            sdk.Setup(service => service.Create(It.IsAny<Entity>())).Returns<Entity>(row =>
            {
                Assert.Equal(ApprovalTable, row.LogicalName);
                lock (entities)
                {
                    Assert.Null(approval);
                    Assert.NotNull(draft);
                    approval = Saved(row);
                    Writes.Enqueue("create approval");
                    return approval.Id;
                }
            });

            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns<CancellationToken>(Acquire);
            Manager = manager.Object;
        }

        /// <summary>直接從 SDK 替身擁有的持久列讀取乙帳戶及會友的分離快照，保留正式識別與版本。</summary>
        internal (Entity Account, Entity Contact) ReadChurchB() => (Snapshot(accountB), Snapshot(contactB));

        /// <summary>兩個產品入口皆借用當次獨占的合成 SDK 租約，取消在建立租約之前檢查。</summary>
        internal Lease Acquire(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref acquires);
            return new Lease(sdk.Object, () => Interlocked.Increment(ref releases),
                () => Interlocked.Increment(ref faults));
        }

        /// <summary>只允許組織身分、正式鍵 metadata、原草稿建立與 CAS，其他訊息立即使驗收失敗。</summary>
        private OrganizationResponse Execute(OrganizationRequest request)
        {
            switch (request)
            {
                case WhoAmIRequest:
                    return new WhoAmIResponse
                    {
                        Results = new ParameterCollection
                        {
                            ["OrganizationId"] = Organization,
                            ["UserId"] = sdkUser,
                            ["BusinessUnitId"] = businessUnit
                        }
                    };
                case RetrieveEntityRequest metadata:
                    Assert.False(metadata.RetrieveAsIfPublished);
                    return Capabilities(metadata.LogicalName);
                case CreateRequest create:
                    Assert.Equal(DraftTable, create.Target.LogicalName);
                    lock (entities)
                    {
                        Assert.Null(draft);
                        draft = Saved(create.Target);
                        Writes.Enqueue("create draft");
                        return new CreateResponse { Results = new ParameterCollection { ["id"] = draft.Id } };
                    }
                case UpdateRequest update:
                    Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                    lock (entities)
                    {
                        var original = Assert.IsType<Entity>(draft);
                        Assert.Equal(DraftTable, update.Target.LogicalName);
                        Assert.Equal(original.Id, update.Target.Id);
                        Assert.Equal(original.RowVersion, update.Target.RowVersion);
                        var field = Assert.Single(update.Target.Attributes);
                        var changed = Snapshot(original);
                        changed[field.Key] = CopyValue(field.Value);
                        changed.RowVersion = (int.Parse(original.RowVersion!, CultureInfo.InvariantCulture) + 1)
                            .ToString(CultureInfo.InvariantCulture);
                        if (field.Key == "new_payload")
                        {
                            Assert.Null(approval);
                            Writes.Enqueue("reserve approval");
                        }
                        else
                        {
                            Assert.Equal("new_approvalid", field.Key);
                            Assert.Equal(Assert.IsType<Entity>(approval).Id, Assert.IsType<EntityReference>(field.Value).Id);
                            Writes.Enqueue("link approval");
                        }

                        draft = changed;
                        return new UpdateResponse();
                    }
                default:
                    throw new InvalidOperationException($"此彩排不應執行 {request.RequestName}。");
            }
        }

        /// <summary>為正式產品的鍵與 CAS 啟動探測提供精確的合成 metadata，兩張表各自獨立。</summary>
        private static RetrieveEntityResponse Capabilities(string table)
        {
            Assert.Contains(table, new[] { DraftTable, ApprovalTable });
            var key = table == DraftTable
                ? new EntityKeyMetadata { LogicalName = "new_ak_memberdraft", KeyAttributes = ["new_tenantid", "new_lineuserid"] }
                : new EntityKeyMetadata
                {
                    LogicalName = "new_ak_approval_event",
                    KeyAttributes = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"]
                };
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
            var metadata = new EntityMetadata { LogicalName = table, OwnershipType = OwnershipTypes.UserOwned };
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, true);
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
            return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
        }

        /// <summary>執行申請與管理清單各自的固定查詢，聯結投影從本案實際保存的 F9 建立。</summary>
        private EntityCollection ReadMany(QueryExpression query)
        {
            switch (query.EntityName)
            {
                case "account":
                    var condition = Assert.Single(query.Criteria.Conditions);
                    var church = condition.AttributeName switch
                    {
                        "accountid" => Assert.IsType<Guid>(Assert.Single(condition.Values)),
                        "new_tenantcode" when Equals(Assert.Single(condition.Values), "g201") => ChurchA,
                        _ => throw new InvalidOperationException("沒有核定此合成教會。")
                    };
                    Assert.Contains(church, new[] { ChurchA, ChurchB });
                    return new EntityCollection([Account(church)]);
                case "contact":
                    return ReadContacts(query);
                case DraftTable:
                    return ReadDrafts(query);
                case ApprovalTable:
                    var row = Approval;
                    var conditions = query.Criteria.Conditions;
                    if (conditions.Count == 1)
                    {
                        var id = RequireCondition<Guid>(query, "new_approvalid");
                        return row?.Id == id ? new EntityCollection([Project(row, query.ColumnSet)]) : new EntityCollection();
                    }
                    Assert.Equal(4, conditions.Count);
                    Assert.Equal(ChurchA, RequireCondition<Guid>(query, "new_tenantid"));
                    Assert.Equal(DraftTable, RequireCondition<string>(query, "new_subjectentity"));
                    Assert.Equal("memberregistration", RequireCondition<string>(query, "new_type"));
                    Assert.Equal(Draft!.Id.ToString("N"), RequireCondition<string>(query, "new_subjectid"));
                    return row is null ? new EntityCollection() : new EntityCollection([Project(row, query.ColumnSet)]);
                default:
                    throw new InvalidOperationException($"此彩排不應查詢 {query.EntityName}。");
            }
        }

        /// <summary>區分正式 F6 解析、同名候選及 F5 名冊，對未綁定主體返回空集合。</summary>
        private EntityCollection ReadContacts(QueryExpression query)
        {
            if (query.Criteria.Conditions.Count == 1)
            {
                return RequireCondition<string>(query, "new_lineid") switch
                {
                    Applicant => new EntityCollection(),
                    AdminA => new EntityCollection([Administrator(ChurchA, ContactA, AdminA)]),
                    AdminB => new EntityCollection([Snapshot(contactB)]),
                    _ => throw new InvalidOperationException("沒有核定此合成 Contact。")
                };
            }

            Assert.Equal(ChurchA, RequireCondition<Guid>(query, "parentcustomerid"));
            Assert.Equal(0, RequireCondition<int>(query, "statecode"));
            if (query.Criteria.Conditions.Any(condition => condition.AttributeName == "fullname"))
            {
                Assert.Equal(Name, RequireCondition<string>(query, "fullname"));
                Assert.DoesNotContain("new_lineid", query.ColumnSet.Columns);
                return new EntityCollection(Candidates.Select(id => new Entity("contact", id)
                {
                    ["parentcustomerid"] = new EntityReference("account", ChurchA),
                    ["statecode"] = new OptionSetValue(0),
                    ["fullname"] = Name,
                    ["mobilephone"] = Phone
                }).ToList());
            }

            Assert.Equal(ConditionOperator.NotNull, query.Criteria.Conditions.Single(item => item.AttributeName == "new_lineid").Operator);
            Assert.Equal("new_roleassignment", Assert.Single(query.LinkEntities).LinkToEntityName);
            return new EntityCollection([Project(Administrator(ChurchA, ContactA, AdminA), query.ColumnSet)]);
        }

        /// <summary>按來自查詢的伺服器教會條件過濾。清單實際讀取已建立的草稿與 F9，申請重送按原業務鍵查草稿。</summary>
        private EntityCollection ReadDrafts(QueryExpression query)
        {
            var tenant = RequireCondition<Guid>(query, "new_tenantid");
            var row = Draft;
            if (query.LinkEntities.Count == 0)
            {
                Assert.Equal(ChurchA, tenant);
                Assert.Equal(Applicant, RequireCondition<string>(query, "new_lineuserid"));
                return row is null ? new EntityCollection() : new EntityCollection([Project(row, query.ColumnSet)]);
            }

            QueueReads.Enqueue(tenant);
            var link = Assert.Single(query.LinkEntities);
            Assert.Equal(JoinOperator.LeftOuter, link.JoinOperator);
            Assert.Equal(ApprovalTable, link.LinkToEntityName);
            var linkTenant = Assert.Single(link.LinkCriteria.Conditions);
            Assert.Equal("new_tenantid", linkTenant.AttributeName);
            Assert.Equal(ConditionOperator.Equal, linkTenant.Operator);
            Assert.Equal(tenant, Assert.IsType<Guid>(Assert.Single(linkTenant.Values)));
            if (row is null || row.GetAttributeValue<EntityReference>("new_tenantid").Id != tenant)
                return new EntityCollection();

            var projected = Project(row, query.ColumnSet);
            var linked = Assert.IsType<Entity>(Approval);
            Assert.Equal(linked.Id, projected.GetAttributeValue<EntityReference>("new_approvalid").Id);
            foreach (var column in link.Columns.Columns)
                AddAlias(projected, link.EntityAlias, ApprovalTable, column, CopyValue(linked[column]));
            return new EntityCollection([projected]);
        }

        /// <summary>讀正式教會投影。乙從同一持久替身列讀出，讓其識別及列版本可獨立前後對照。</summary>
        private Entity Account(Guid church) => church == ChurchB ? Snapshot(accountB) : BuildAccount(church);

        /// <summary>兩教會各有獨立 slot 與反向擁有者，使用同一合成測試 Channel。</summary>
        private Entity BuildAccount(Guid church)
        {
            var slot = church == ChurchA ? slotA : slotB;
            var row = new Entity("account", church)
            {
                ["accountid"] = church,
                ["name"] = church == ChurchA ? "合成甲教會" : "合成乙教會",
                ["new_tenantcode"] = church == ChurchA ? "g201" : "g202",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0),
                ["new_product"] = Product,
                ["new_lifecyclestatus"] = new OptionSetValue(100000003),
                ["new_channelslot"] = new EntityReference("new_channelslot", slot)
            };
            AddAlias(row, "slot", "new_channelslot", "new_channelslotid", slot);
            AddAlias(row, "slot", "new_channelslot", "new_tenant", new EntityReference("account", church));
            AddAlias(row, "slot", "new_channelslot", "new_slotstatus", new OptionSetValue(100000001));
            AddAlias(row, "slot", "new_channelslot", "statecode", new OptionSetValue(0));
            AddAlias(row, "slot", "new_channelslot", "new_channel", new EntityReference("new_linechannel", Channel));
            AddAlias(row, "channel", "new_linechannel", "new_linechannelid", Channel);
            AddAlias(row, "channel", "new_linechannel", "new_channelid", MessagingChannel);
            AddAlias(row, "channel", "new_linechannel", "new_product", Product);
            AddAlias(row, "channel", "new_linechannel", "new_channeltype", new OptionSetValue(100000001));
            AddAlias(row, "channel", "new_linechannel", "new_channelstatus", new OptionSetValue(100000002));
            AddAlias(row, "channel", "new_linechannel", "statecode", new OptionSetValue(0));
            return row;
        }

        /// <summary>產生一筆供真實 F6 resolver 讀回的 Contact 與教會配發投影。</summary>
        private Entity Administrator(Guid church, Guid contact, string lineUser)
        {
            var account = Account(church);
            var row = new Entity("contact", contact)
            {
                ["contactid"] = contact,
                ["parentcustomerid"] = new EntityReference("account", church),
                ["statecode"] = new OptionSetValue(0),
                ["new_lineid"] = lineUser
            };
            foreach (var field in new[] { "accountid", "name", "new_istenant", "new_channelslot" })
                AddAlias(row, "tenant", "account", field, account[field]);
            foreach (var field in account.Attributes.Where(field => field.Value is AliasedValue))
                row[field.Key] = field.Value;
            return row;
        }

        /// <summary>設定 SDK 聯結投影的來源表與欄位，保留真實產品的來源驗證路徑。</summary>
        private static void AddAlias(Entity row, string alias, string table, string field, object value) =>
            row[$"{alias}.{field}"] = new AliasedValue(table, field, value);

        /// <summary>要求該條件為唯一精確比對，不能缺欄或以任意條件代替同租戶界線。</summary>
        private static T RequireCondition<T>(QueryExpression query, string field)
        {
            var condition = Assert.Single(query.Criteria.Conditions, item => item.AttributeName == field);
            Assert.Equal(ConditionOperator.Equal, condition.Operator);
            return Assert.IsType<T>(Assert.Single(condition.Values));
        }

        /// <summary>模擬 SDK 建立成功後由伺服器設定主鍵欄、狀態與初始列版本。</summary>
        private static Entity Saved(Entity target)
        {
            Assert.NotEqual(Guid.Empty, target.Id);
            var row = Snapshot(target);
            row.RowVersion = "1";
            row["statecode"] = new OptionSetValue(0);
            row[target.LogicalName + "id"] = target.Id;
            return row;
        }

        /// <summary>完整保留純值資料形狀供測試斷言，建立分離的列與可變欄位。</summary>
        private static Entity Snapshot(Entity row) => Project(row, new ColumnSet(true));

        /// <summary>和 SDK 一樣按選擇欄位出版新列，完整 RowVersion 供應條件更新，避免讀取端改動儲存列。</summary>
        private static Entity Project(Entity row, ColumnSet columns)
        {
            var result = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
            foreach (var attribute in row.Attributes)
                if (columns.AllColumns || columns.Columns.Contains(attribute.Key))
                    result[attribute.Key] = CopyValue(attribute.Value);
            return result;
        }

        /// <summary>分離查閱、選項及聯結欄位，防止讀取端間接修改乙的持久替身列。</summary>
        private static object CopyValue(object value) => value switch
        {
            EntityReference lookup => new EntityReference(lookup.LogicalName, lookup.Id),
            OptionSetValue choice => new OptionSetValue(choice.Value),
            AliasedValue alias => new AliasedValue(alias.EntityLogicalName, alias.AttributeLogicalName, CopyValue(alias.Value)),
            _ => value
        };

        /// <summary>F6 與 F9 可分別借用的單次合成租約，沒有真實連線，僅計數以驗證所有權。</summary>
        internal sealed class Lease(IOrganizationService service, Action release, Action fault) : IClientLease, IApprovalDataverseLease
        {
            private int disposed;

            /// <summary>只在本作業租約有效時借用 SDK；失效後立即拒絕。</summary>
            public IOrganizationService Service => Volatile.Read(ref disposed) == 0
                ? service : throw new ObjectDisposedException(nameof(Lease));

            /// <summary>記錄不預期的連線故障，每案最後斷言零次。</summary>
            public void MarkFaulted() => fault();

            /// <summary>驗證唯一租約擁有者只歸還一次。</summary>
            public void Dispose()
            {
                Assert.Equal(0, Interlocked.Exchange(ref disposed, 1));
                release();
            }
        }
    }
}
