/*
檔案整體說明
草稿重讀注入同一欄位有兩個值的合成歷史資料，確認原作業重送與管理清單都拒絕歧義，且不寫入。
目的與定位：驗證 G1-7 待審草稿在已驗組織的 SDK 邊界內，使用教會及主體唯一鍵建立及讀回。
主要功能與流程：以合成 metadata 及 SDK 建立一筆草稿，注入寫入已完成但回覆逾時的故障，
再用原作業核對唯一正式 ID。F9 建案保留測試另驗列版本、已關聯與回覆遺失後不再授權建立。另驗異作業、異教會與錯誤部署資料在 SDK 寫入前拒絕，
以及送審候選讀回隔離、截斷拒絕與同名正式識別保留。HTTP 案例借合成 LIFF 傳輸驗證正式 audience，
以狀態碼、無 Location／回應資料及 SDK 寫入次數確認票證與表單邊界。C-048 核發測試另驗同 Channel、
異 audience 和配發查詢中身分到期。送審時注入兩次配發讀取間的教會停用或轉屬，分別比對原票證範圍、拒絕空回應、零交易及租約回收。另以合成 F9、F8 與 F5 驗證提交後回覆遺失、發送前撤權及原案續辦，並核對零收件人時已保留原草稿和原 F9 雙向關聯，重送不增建且不發送。換綁提醒驗證只有同教會已綁定者收到純文字，發送結果未明仍保留原審核。待審清單驗證同名正式主鍵、截斷拒絕及教會與 Channel 隔離。注入缺失、跨教會、錯原案或已決的 F9 聯結，
核對待對帳、拒絕與排除退回或過期，並證明原單核准但草稿仍在審核中時保留對帳。查詢不擷取卡片憑證或建立資料。
使用邊界與維護：每案持有自己的 SDK 替身及暫存列。沒有網路、背景工作或真實個資，SDK
租約歸還於 Host 接續案例以合成 WhoAmI 與 Channel 配發測試，真實鍵讀回及並行交易於停寫解除後另驗。
*/
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using System.ServiceModel;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Approvals;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>鎖定同一筆草稿的持久識別、期限與未知提交的讀回。</summary>
public sealed class D365RegistrationDraftStoreTests
{
    private const string Subject = "U0123456789abcdef0123456789abcdef";
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);

    /// <summary>C-048 只有固定 LINE audience 與同 Channel 配發可核發票證。亂填代碼及異 Channel 無法取得教會資料。</summary>
    [Theory]
    [InlineData("valid", 200)]
    [InlineData("wrong-audience", 401)]
    [InlineData("missing", 403)]
    [InlineData("foreign-channel", 403)]
    [InlineData("expired", 403)]
    public async Task Ticket_IssuesOnlyForVerifiedChurchAllocation(string scenario, int expectedStatus)
    {
        var organization = Guid.NewGuid();
        var expectedScope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var sdk = Setup();
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        var clock = new FixedClock { Current = DateTimeOffset.UtcNow };
        var expires = clock.Current.AddMinutes(5);
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("account", query.EntityName);
            Assert.Equal("g201", Assert.Single(query.Criteria.Conditions.Single(x => x.AttributeName == "new_tenantcode").Values));
            if (scenario == "missing") return new EntityCollection();
            var account = Allocation(expectedScope, "valid");
            account["new_tenantcode"] = "g201";
            account["new_lifecyclestatus"] = new OptionSetValue(100000002);
            if (scenario == "foreign-channel")
                account["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", "9876");
            if (scenario == "expired")
                clock.Current = expires.AddSeconds(1);
            return new EntityCollection([account]);
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(lease.Object);
        var options = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var liff = new LiffOptions("12345", "1234", "");
        var tickets = new RegistrationSubmissionTickets(new EphemeralDataProtectionProvider(), organization, liff, clock);
        using var transport = new VerificationTransport(liff.LoginChannelId,
            scenario == "wrong-audience" ? "9999" : liff.LoginChannelId, Subject, expires);
        using var client = new HttpClient(transport, disposeHandler: false);
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer synthetic-token";
        context.Request.ContentType = "application/json";
        using var body = new MemoryStream(Encoding.UTF8.GetBytes("""{"churchCode":"g201"}"""));
        context.Request.Body = body;

        var result = await RegisterEndpoints.IssueTicketAsync(context, new LiffIdTokenVerifier(client, new ChurchClock()),
            liff, tickets, new MenuJobChannelAuthority(manager.Object, options, liff));

        Assert.Equal(expectedStatus, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        if (expectedStatus == 200)
        {
            var payload = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
            var ticket = Assert.IsType<string>(payload!.GetType().GetProperty("ticket")!.GetValue(payload));
            var operation = tickets.Read(new LiffIdentity(Subject, null, expires), ticket);
            Assert.Equal(expectedScope, operation!.Scope);
            Assert.Null(tickets.Read(new LiffIdentity("U" + new string('a', 32), null, expires), ticket));
        }
        else
            Assert.False(result is IValueHttpResult);
        lease.Verify(x => x.Dispose(), scenario == "wrong-audience" ? Times.Never() : Times.Once());
        sdk.Verify(x => x.Execute(It.IsAny<CreateRequest>()), Times.Never());
    }

    /// <summary>驗證 Host 送審由本教會候選讀回到原草稿保存，截斷或異教會時拒絕，所有租約均歸還。</summary>
    [Theory]
    [InlineData("match")]
    [InlineData("empty")]
    [InlineData("foreign")]
    [InlineData("duplicate")]
    [InlineData("truncated")]
    [InlineData("foreign-channel")]
    [InlineData("reassigned-after-read")]
    [InlineData("suspended-after-read")]
    [InlineData("other-product-after-read")]
    [InlineData("wrong-ticket-owner")]
    [InlineData("anonymous")]
    [InlineData("wrong-audience")]
    [InlineData("missing-ticket")]
    [InlineData("claimed-tenant")]
    [InlineData("duplicate-field")]
    [InlineData("bad-phone")]
    [InlineData("oversized")]
    public async Task Submit_ReadsAuthoritativeCandidatesBeforeSaving(string scenario)
    {
        var pending = Review();
        var organization = Guid.NewGuid();
        var sdk = Setup();
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var activeLease = false;
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var draftId = Guid.Empty;
        var allocationReads = 0;
        var expected = scenario == "match" ? ids.Order().ToArray() : [];
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose()).Callback(() => activeLease = false);
        manager.Setup(x => x.Acquire(default)).Returns(() =>
        {
            Assert.False(activeLease);
            activeLease = true;
            return lease.Object;
        });
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
        {
            Assert.True(activeLease);
            var query = Assert.IsType<QueryExpression>(request);
            if (query.EntityName == "account")
            {
                allocationReads++;
                var observed = allocationReads == 2 && scenario == "reassigned-after-read" ? "foreign-channel" : scenario;
                var account = Allocation(pending.Scope, observed);
                if (allocationReads == 2 && scenario == "suspended-after-read")
                    account["new_lifecyclestatus"] = new OptionSetValue(100000004);
                if (allocationReads == 2 && scenario == "other-product-after-read")
                    account["new_product"] = "OtherProduct";
                return new EntityCollection([account]);
            }
            if (query.EntityName == "new_memberdraft")
                return new EntityCollection();
            Assert.Equal("contact", query.EntityName);
            Assert.Equal(CandidateMatcher.MaximumRecords, query.PageInfo.Count);
            Assert.Equal("contactid", Assert.Single(query.Orders).AttributeName);
            Assert.Equal(pending.Scope.ChurchId, Assert.Single(query.Criteria.Conditions.Single(x => x.AttributeName == "parentcustomerid").Values));
            Assert.Equal(pending.Name, Assert.Single(query.Criteria.Conditions.Single(x => x.AttributeName == "fullname").Values));
            Assert.DoesNotContain("new_lineid", query.ColumnSet.Columns);
            return new EntityCollection(scenario switch
            {
                "empty" => [],
                "duplicate" => [Contact(ids[0]), Contact(ids[0])],
                _ => [Contact(ids[0]), Contact(ids[1])]
            }) { MoreRecords = scenario == "truncated" };
        });
        sdk.Setup(x => x.Execute(It.IsAny<CreateRequest>())).Returns<OrganizationRequest>(request =>
        {
            Assert.True(activeLease);
            var draft = Assert.IsType<CreateRequest>(request).Target;
            draftId = draft.Id;
            Assert.Equal("new_memberdraft", draft.LogicalName);
            Assert.False(draft.Contains("new_contactid"));
            using var payload = System.Text.Json.JsonDocument.Parse(draft.GetAttributeValue<string>("new_payload"));
            Assert.Equal(expected, payload.RootElement.GetProperty("CandidateContactIds").EnumerateArray().Select(x => x.GetGuid()));
            return new CreateResponse { Results = new ParameterCollection { ["id"] = draft.Id } };
        });
        var options = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var liff = new LiffOptions("12345", "1234", "");
        var clock = new FixedClock { Current = DateTimeOffset.UtcNow };
        var submission = new RegistrationDraftSubmission(options, new MenuJobChannelAuthority(manager.Object, options, liff), clock);
        var identity = new LiffIdentity(pending.LineUserId, null, clock.Current.AddMinutes(1));
        var tickets = new RegistrationSubmissionTickets(new EphemeralDataProtectionProvider(), organization, liff, clock);
        var ticket = tickets.Issue(pending.Scope, identity);
        using var transport = new VerificationTransport(liff.LoginChannelId,
            scenario == "wrong-audience" ? "9999" : liff.LoginChannelId,
            scenario == "wrong-ticket-owner" ? "U0123456789abcdef0123456789abcdee" : identity.UserId,
            clock.Current.AddMinutes(5));
        using var client = new HttpClient(transport, disposeHandler: false);
        var context = new DefaultHttpContext();
        if (scenario != "anonymous")
            context.Request.Headers.Authorization = "Bearer synthetic-token";
        if (scenario != "missing-ticket")
            context.Request.Headers["X-Registration-Ticket"] = ticket;
        context.Request.ContentType = "application/json";
        var form = scenario switch
        {
            "claimed-tenant" => """{"name":"王小明","phone":"0912-345-678","churchId":"other"}""",
            "duplicate-field" => """{"name":"王小明","name":"王小明","phone":"0912-345-678"}""",
            "bad-phone" => """{"name":"王小明","phone":"invalid"}""",
            "oversized" => new string('a', 2049),
            _ => """{"name":" 王小明 ","phone":"0912-345-678"}"""
        };
        using var body = new MemoryStream(Encoding.UTF8.GetBytes(form));
        context.Request.Body = body;
        if (scenario == "oversized")
            context.Request.ContentLength = body.Length;
        Task<IResult> Submit() => RegisterEndpoints.SubmitAsync(context, new LiffIdTokenVerifier(client, new ChurchClock()),
            liff, tickets, submission);

        var expectedStatus = scenario switch
        {
            "match" or "empty" => 202,
            "anonymous" or "wrong-audience" => 401,
            "wrong-ticket-owner" or "missing-ticket" or "foreign-channel" or "reassigned-after-read" or
                "suspended-after-read" or "other-product-after-read" => 403,
            "claimed-tenant" or "duplicate-field" or "bad-phone" => 400,
            "oversized" => 413,
            _ => 0
        };
        if (expectedStatus == 0)
            await Assert.ThrowsAsync<InvalidOperationException>(() => Submit());
        else
        {
            var result = await Submit();
            Assert.Equal(expectedStatus, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
            Assert.False(result is IValueHttpResult);
        }
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal(expectedStatus == 202, draftId != Guid.Empty);
        Assert.Equal(scenario == "anonymous" ? 0 : 1, transport.Calls);
        var borrows = scenario switch
        {
            "match" or "empty" or "reassigned-after-read" or "suspended-after-read" or "other-product-after-read" => 2,
            "foreign" or "duplicate" or "truncated" or "foreign-channel" => 1,
            _ => 0
        };
        Assert.False(activeLease);
        lease.Verify(x => x.Dispose(), Times.Exactly(borrows));
        sdk.Verify(x => x.Execute(It.IsAny<CreateRequest>()), scenario is "match" or "empty" ? Times.Once() : Times.Never());

        Entity Contact(Guid id) => new("contact", id)
        {
            ["parentcustomerid"] = new EntityReference("account", scenario == "foreign" ? Guid.NewGuid() : pending.Scope.ChurchId),
            ["statecode"] = new OptionSetValue(0),
            ["fullname"] = "王小明",
            ["mobilephone"] = "0912-345-678"
        };
    }

    /// <summary>本案例專屬的 LIFF 傳輸替身，只接受官方目的及固定 Login Channel，無背景資源。</summary>
    private sealed class VerificationTransport(string loginChannel, string audience, string subject, DateTimeOffset expires) : HttpMessageHandler
    {
        /// <summary>當次合成驗證呼叫數，拒絕匿名時必須為零。</summary>
        internal int Calls { get; private set; }

        /// <summary>驗證送往官方的請求範圍，回傳合成的獨立回應供驗證器處置。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("https://api.line.me/oauth2/v2.1/verify", request.RequestUri?.AbsoluteUri);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Contains("client_id=" + loginChannel, await request.Content!.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { aud = audience, sub = subject, exp = expires.ToUnixTimeSeconds() })
            };
        }
    }

    /// <summary>只有已核身且 Channel 配發相符時，才在同一 WhoAmI 租約執行草稿建立。</summary>
    [Theory]
    [InlineData("matched")]
    [InlineData("foreign-organization")]
    [InlineData("foreign-channel")]
    [InlineData("wrong-slot-owner")]
    [InlineData("foreign-subject")]
    [InlineData("foreign-scope")]
    [InlineData("expired-identity")]
    [InlineData("expires-during-allocation")]
    public void HostSubmission_WritesOnlyUnderOneVerifiedLease(string scenario)
    {
        var review = Review();
        var originalScope = review.Scope;
        var organization = Guid.NewGuid();
        var sdk = Setup();
        var lifecycle = new List<string>();
        var clock = new FixedClock();
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(() =>
        {
            lifecycle.Add("organization");
            return new WhoAmIResponse
            {
                Results = new ParameterCollection
                {
                    ["OrganizationId"] = scenario == "foreign-organization" ? Guid.NewGuid() : organization,
                    ["UserId"] = Guid.NewGuid(),
                    ["BusinessUnitId"] = Guid.NewGuid()
                }
            };
        });
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.DoesNotContain("dispose", lifecycle);
            if (query.EntityName == "account")
            {
                lifecycle.Add("allocation");
                Assert.Equal(originalScope.ChurchId, Assert.Single(Assert.Single(query.Criteria.Conditions).Values));
                if (scenario == "expires-during-allocation")
                    clock.Current = Now.AddMinutes(1);
                return new EntityCollection([Allocation(originalScope, scenario)]);
            }
            lifecycle.Add("draft");
            Assert.Equal("new_memberdraft", query.EntityName);
            return new EntityCollection();
        });
        sdk.Setup(x => x.Execute(It.IsAny<CreateRequest>())).Returns<OrganizationRequest>(request =>
        {
            Assert.Equal(["organization", "allocation", "draft"], lifecycle);
            lifecycle.Add("create");
            return new CreateResponse { Results = new ParameterCollection { ["id"] = Assert.IsType<CreateRequest>(request).Target.Id } };
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted()).Callback(() => lifecycle.Add("fault"));
        lease.Setup(x => x.Dispose()).Callback(() => lifecycle.Add("dispose"));
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(lease.Object);
        var options = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new MenuJobChannelAuthority(manager.Object, options, new LiffOptions("12345", "1234", ""));
        var submission = new RegistrationDraftSubmission(options, authority, clock);
        var identity = new LiffIdentity(scenario == "foreign-subject" ? "U0123456789abcdef0123456789abcdee" : Subject,
            null, scenario == "expired-identity" ? Now : Now.AddMinutes(1));
        if (scenario == "foreign-scope")
            review = review with { Scope = review.Scope with { ChurchId = Guid.NewGuid() } };

        if (scenario == "foreign-organization")
        {
            Assert.Throws<InvalidOperationException>(() => submission.SavePending(originalScope, identity, review, default));
            Assert.Equal(["organization", "fault", "dispose"], lifecycle);
        }
        else
        {
            var receipt = submission.SavePending(originalScope, identity, review, default);
            if (scenario == "matched")
                Assert.NotEqual(Guid.Empty, Assert.IsType<RegistrationDraftReceipt>(receipt).DraftId);
            else
                Assert.Null(receipt);
            Assert.Equal(scenario switch
            {
                "matched" => ["organization", "allocation", "draft", "create", "dispose"],
                "foreign-channel" or "wrong-slot-owner" or "expires-during-allocation" => ["organization", "allocation", "dispose"],
                _ => []
            }, lifecycle);
        }
        sdk.Verify(x => x.Execute(It.IsAny<CreateRequest>()), scenario == "matched" ? Times.Once() : Times.Never());
    }

    /// <summary>建立已配發投影，必要時故意替換 Channel 或反向教會。</summary>
    private static Entity Allocation(InviteScope scope, string scenario)
    {
        var slot = Guid.NewGuid();
        var channel = scenario == "foreign-channel" ? Guid.NewGuid() : scope.ChannelId;
        var owner = scenario == "wrong-slot-owner" ? Guid.NewGuid() : scope.ChurchId;
        return new Entity("account", scope.ChurchId)
        {
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0),
            ["new_product"] = "GoodShepherd2",
            ["new_lifecyclestatus"] = new OptionSetValue(100000003),
            ["new_channelslot"] = new EntityReference("new_channelslot", slot),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
            ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", owner)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channel)),
            ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", channel),
            ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", "1234"),
            ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", "GoodShepherd2"),
            ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
            ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus", new OptionSetValue(100000002)),
            ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0))
        };
    }

    /// <summary>個案擁有的時鐘，可在同步配發查詢時推進時間，沒有計時器或其他資源。</summary>
    private sealed class FixedClock : TimeProvider
    {
        /// <summary>當前合成 UTC 時點，預設是各個案例的起點。</summary>
        public DateTimeOffset Current { get; set; } = Now;

        /// <summary>傳回本案例當前的權威時間。</summary>
        public override DateTimeOffset GetUtcNow() => Current;
    }

    /// <summary>原作業讀回時保留同一個正式主鍵，並拒絕同一主體的另一作業或不同 Channel。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_ConfirmedOrUnknownCommit_CanReadTheOriginalDraft(bool lostReply)
    {
        var review = Review();
        var sdk = Setup();
        Entity? saved = null;
        var observed = new TimeoutException("模擬已寫入，回覆逾時。");
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal(2, query.TopCount);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                Assert.Single(condition.Values).Equals(review.Scope.ChurchId));
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_lineuserid" &&
                Assert.Single(condition.Values).Equals(Subject));
            return new EntityCollection(saved is null ? [] : [saved]);
        });
        sdk.Setup(x => x.Execute(It.IsAny<CreateRequest>())).Returns<OrganizationRequest>(request =>
        {
            saved = Assert.IsType<CreateRequest>(request).Target;
            Assert.Equal("new_memberdraft", saved.LogicalName);
            Assert.NotEqual(Guid.Empty, saved.Id);
            Assert.Equal(review.Scope.ChurchId, saved.GetAttributeValue<EntityReference>("new_tenantid").Id);
            Assert.Equal(Subject, saved.GetAttributeValue<string>("new_lineuserid"));
            Assert.Equal(Now.AddDays(30).UtcDateTime, saved.GetAttributeValue<DateTime>("new_expireson"));
            Assert.Equal(100000001, saved.GetAttributeValue<OptionSetValue>("new_draftstatus").Value);
            Assert.False(saved.Contains("new_contactid"));
            Assert.False(saved.Contains("new_approvalid"));
            saved["statecode"] = new OptionSetValue(0);
            if (lostReply)
                throw observed;
            return new CreateResponse { Results = new ParameterCollection { ["id"] = saved.Id } };
        });

        if (lostReply)
            Assert.Same(observed, Assert.Throws<TimeoutException>(() =>
                D365RegistrationDraftStore.SavePending(sdk.Object, review, Now, default)));
        else
            Assert.NotEqual(Guid.Empty, D365RegistrationDraftStore.SavePending(sdk.Object, review, Now, default));
        var id = D365RegistrationDraftStore.SavePending(sdk.Object, review, Now.AddMinutes(1), default);
        Assert.Equal(saved!.Id, id);
        Assert.Equal(id, D365RegistrationDraftStore.SavePending(sdk.Object,
            review with { CandidateContactIds = [Guid.NewGuid()] }, Now, default));
        Assert.Throws<InvalidOperationException>(() => D365RegistrationDraftStore.SavePending(sdk.Object,
            review, Now.AddDays(30), default));
        Assert.Throws<InvalidOperationException>(() => D365RegistrationDraftStore.SavePending(sdk.Object,
            review with { OperationId = Guid.NewGuid() }, Now, default));
        Assert.Throws<InvalidOperationException>(() => D365RegistrationDraftStore.SavePending(sdk.Object,
            review with { Scope = review.Scope with { ChannelId = Guid.NewGuid() } }, Now, default));
        Assert.Throws<InvalidOperationException>(() => D365RegistrationDraftStore.SavePending(sdk.Object,
            review with { Phone = "0987654321" }, Now, default));
        sdk.Verify(x => x.Execute(It.IsAny<CreateRequest>()), Times.Once());
    }

    /// <summary>
    /// 以嚴格合成 SDK 回傳同一教會及主體的歷史草稿。重複 Channel 或作業欄位使原案無法唯一確認，
    /// 即使最後一個欄位值符合請求，也不能讀回主鍵或再寫。其中有效原案驗證版本 1 的相容性。
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("ChannelId")]
    [InlineData("OperationId")]
    public void SavePending_DraftIdentityFieldsMustBeUnambiguous(string? duplicatedField)
    {
        var review = Review();
        var sdk = Setup();
        var valid = System.Text.Json.JsonSerializer.Serialize(new
        {
            Version = 1, review.Scope.ChannelId, review.OperationId, review.Name, review.Phone, review.CandidateContactIds
        });
        var duplicate = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, Guid>
        {
            [duplicatedField ?? "Unused"] = Guid.NewGuid()
        });
        var row = new Entity("new_memberdraft", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", review.Scope.ChurchId),
            ["new_lineuserid"] = Subject,
            ["new_payload"] = duplicatedField is null ? valid : duplicate[..^1] + "," + valid[1..],
            ["statecode"] = new OptionSetValue(0),
            ["new_draftstatus"] = new OptionSetValue(100000001),
            ["new_expireson"] = Now.AddDays(30).UtcDateTime
        };
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns(new EntityCollection([row]));

        if (duplicatedField is null)
            Assert.Equal(row.Id, D365RegistrationDraftStore.SavePending(sdk.Object, review, Now, default));
        else
            Assert.Throws<InvalidOperationException>(() =>
                D365RegistrationDraftStore.SavePending(sdk.Object, review, Now, default));
        sdk.Verify(service => service.Execute(It.IsAny<CreateRequest>()), Times.Never());
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Never());
    }

    /// <summary>空教會、非 Active 唯一鍵及 SDK 回傳異教會草稿時不准建立資料列。</summary>
    [Theory]
    [InlineData("empty-church")]
    [InlineData("pending-key")]
    [InlineData("foreign-draft")]
    public void InvalidAuthority_IsRejectedBeforeWriting(string scenario)
    {
        var review = Review();
        var sdk = Setup(scenario == "pending-key" ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns(new EntityCollection(
        [
            new Entity("new_memberdraft", Guid.NewGuid())
            {
                ["new_tenantid"] = new EntityReference("account", Guid.NewGuid()),
                ["new_lineuserid"] = Subject,
                ["statecode"] = new OptionSetValue(0)
            }
        ]));
        if (scenario == "empty-church")
            Assert.Throws<ArgumentException>(() => D365RegistrationDraftStore.SavePending(sdk.Object,
                review with { Scope = review.Scope with { ChurchId = Guid.Empty } }, Now, default));
        else
            Assert.Throws<InvalidOperationException>(() => D365RegistrationDraftStore.SavePending(sdk.Object, review, Now, default));
        sdk.Verify(x => x.Execute(It.IsAny<CreateRequest>()), Times.Never());
    }

    /// <summary>
    /// 在首次查無草稿後注入另一請求先提交的競爭。唯一鍵拒絕後只讀一次，
    /// 同作業回原主鍵，異作業拒絕，缺列保留原故障，所有情境都不再建立。
    /// </summary>
    [Theory]
    [InlineData(unchecked((int)0x80060892), "same-operation")]
    [InlineData(unchecked((int)0x80040237), "same-operation")]
    [InlineData(unchecked((int)0x80060892), "different-operation")]
    [InlineData(unchecked((int)0x80060892), "missing-winner")]
    [InlineData(unchecked((int)0x80040216), "other-fault")]
    public void Save_ConcurrentCreate_OnlyRecoversTheOriginalOperation(int errorCode, string scenario)
    {
        var review = Review();
        var sdk = Setup();
        Entity? committed = null;
        var fault = new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = errorCode });
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>()))
            .Returns(() => new EntityCollection(committed is null ? [] : [committed]));
        sdk.Setup(x => x.Execute(It.IsAny<CreateRequest>())).Returns<OrganizationRequest>(request =>
        {
            if (scenario is "same-operation" or "different-operation")
            {
                var target = Assert.IsType<CreateRequest>(request).Target;
                committed = new Entity(target.LogicalName, Guid.NewGuid());
                foreach (var attribute in target.Attributes)
                    committed[attribute.Key] = attribute.Value;
                committed["statecode"] = new OptionSetValue(0);
                if (scenario == "different-operation")
                {
                    var newOperation = Guid.NewGuid().ToString();
                    committed["new_payload"] = target.GetAttributeValue<string>("new_payload")
                        .Replace(review.OperationId.ToString(), newOperation, StringComparison.OrdinalIgnoreCase);
                }
            }
            throw fault;
        });

        if (scenario == "same-operation")
        {
            var actual = D365RegistrationDraftStore.SavePending(sdk.Object, review, Now, default);
            Assert.Equal(committed!.Id, actual);
        }
        else if (scenario == "different-operation")
            Assert.Throws<InvalidOperationException>(() => D365RegistrationDraftStore.SavePending(sdk.Object, review, Now, default));
        else
            Assert.Same(fault, Assert.Throws<FaultException<OrganizationServiceFault>>(() =>
                D365RegistrationDraftStore.SavePending(sdk.Object, review, Now, default)));

        sdk.Verify(x => x.RetrieveMultiple(It.IsAny<QueryExpression>()),
            scenario == "other-fault" ? Times.Once() : Times.Exactly(2));
        sdk.Verify(x => x.Execute(It.IsAny<CreateRequest>()), Times.Once());
    }

    /// <summary>只供案例使用的已授權待審純值。</summary>
    private static PendingRegistration Review() => new(new InviteScope(Guid.NewGuid(), Guid.NewGuid()), Subject,
        Guid.NewGuid(), "王小明", "0912345678", [Guid.NewGuid()]);

    /// <summary>
    /// 從持久草稿及正式 F9 投影關聯原事件。注入跨教會、異主體、過期、列版本衝突、
    /// 未知提交及先前已關聯。以決定性 SDK 呼叫計數證明只有可確認的關聯才返回，且不覆寫。
    /// </summary>
    [Theory]
    [InlineData("fresh")]
    [InlineData("existing")]
    [InlineData("foreign-approval")]
    [InlineData("wrong-subject")]
    [InlineData("wrong-feature")]
    [InlineData("expired")]
    [InlineData("other-link")]
    [InlineData("missing-version")]
    [InlineData("stale-version")]
    [InlineData("lost-reply")]
    [InlineData("channel-reassigned")]
    [InlineData("identity-expired")]
    [InlineData("recover-by-key")]
    [InlineData("key-missing")]
    [InlineData("key-duplicate")]
    [InlineData("key-inactive")]
    [InlineData("key-missing-but-linked")]
    public void Link_RequiresTheAuthoritativeEventAndDraftVersion(string scenario)
    {
        var review = Review();
        var sdk = Setup();
        var draft = new Entity("new_memberdraft", Guid.NewGuid())
        {
            RowVersion = scenario == "missing-version" ? null : "123",
            ["new_tenantid"] = new EntityReference("account", review.Scope.ChurchId),
            ["new_lineuserid"] = review.LineUserId,
            ["new_payload"] = System.Text.Json.JsonSerializer.Serialize(new
            {
                Version = 1, review.Scope.ChannelId, review.OperationId, review.Name, review.Phone, review.CandidateContactIds
            }),
            ["statecode"] = new OptionSetValue(0),
            ["new_draftstatus"] = new OptionSetValue(100000001),
            ["new_expireson"] = Now.AddDays(30).UtcDateTime
        };
        var approvalRequest = new ApprovalRequest("memberregistration", review.Scope.ChurchId, draft.LogicalName,
            draft.Id, "會友註冊", [], [], TimeSpan.FromDays(1), "memberregistration_review");
        var approval = new Entity("new_approval", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", scenario == "foreign-approval" ? Guid.NewGuid() : review.Scope.ChurchId),
            ["new_type"] = approvalRequest.Type,
            ["new_subjectentity"] = draft.LogicalName,
            ["new_subjectid"] = (scenario == "wrong-subject" ? Guid.NewGuid() : draft.Id).ToString("N"),
            ["new_approverfeature"] = scenario == "wrong-feature" ? "unrelated" : approvalRequest.ApproverFeature,
            ["new_expiresat"] = (scenario == "expired" ? Now : Now.AddDays(1)).UtcDateTime,
            ["new_status"] = new OptionSetValue(100000000),
            ["statecode"] = new OptionSetValue(0)
        };
        if (scenario is "existing" or "other-link" or "key-missing-but-linked")
            draft["new_approvalid"] = new EntityReference("new_approval", scenario == "existing" ? approval.Id : Guid.NewGuid());
        var recovering = scenario.StartsWith("key-", StringComparison.Ordinal) || scenario == "recover-by-key";
        var key = new EntityKeyMetadata { LogicalName = "new_ak_approval_event",
            KeyAttributes = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"] };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key,
            scenario == "key-inactive" ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
        var approvalMetadata = new EntityMetadata { LogicalName = "new_approval" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(approvalMetadata, new[] { key });
        sdk.Setup(x => x.Execute(It.Is<RetrieveEntityRequest>(request => request.LogicalName == "new_approval")))
            .Returns(new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = approvalMetadata } });
        var organization = Guid.NewGuid();
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization,
                ["UserId"] = Guid.NewGuid(),
                ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            if (query.EntityName == "account")
                return new EntityCollection([Allocation(review.Scope, scenario == "channel-reassigned" ? "foreign-channel" : "matched")]);
            Assert.True(recovering);
            Assert.Equal("new_approval", query.EntityName);
            Assert.Equal(2, query.TopCount);
            Assert.DoesNotContain("new_tokenhash", query.ColumnSet.Columns);
            var criteria = query.Criteria.Conditions.ToDictionary(condition => condition.AttributeName,
                condition => Assert.Single(condition.Values));
            Assert.Equal(4, criteria.Count);
            Assert.Equal(review.Scope.ChurchId, criteria["new_tenantid"]);
            Assert.Equal(approvalRequest.Type, criteria["new_type"]);
            Assert.Equal(draft.LogicalName, criteria["new_subjectentity"]);
            Assert.Equal(draft.Id.ToString("N"), criteria["new_subjectid"]);
            return new EntityCollection(scenario switch
            {
                "key-missing" or "key-missing-but-linked" => [],
                "key-duplicate" => [approval, approval],
                _ => [approval]
            });
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(lease.Object);
        var options = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new MenuJobChannelAuthority(manager.Object, options, new LiffOptions("12345", "1234", ""));
        var submission = new RegistrationDraftSubmission(options, authority, new FixedClock());
        var identity = new LiffIdentity(review.LineUserId, null, scenario == "identity-expired" ? Now : Now.AddMinutes(1));

        sdk.Setup(x => x.Retrieve(draft.LogicalName, draft.Id, It.IsAny<ColumnSet>())).Returns(draft);
        sdk.Setup(x => x.Retrieve(approval.LogicalName, approval.Id, It.IsAny<ColumnSet>())).Returns(approval);
        var lost = new TimeoutException("模擬草稿關聯已提交但回覆逾時。");
        var stale = new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060882) });
        sdk.Setup(x => x.Execute(It.IsAny<UpdateRequest>())).Returns<OrganizationRequest>(request =>
        {
            var update = Assert.IsType<UpdateRequest>(request);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal("123", update.Target.RowVersion);
            Assert.Equal(draft.Id, update.Target.Id);
            var attribute = Assert.Single(update.Target.Attributes);
            Assert.Equal("new_approvalid", attribute.Key);
            Assert.Equal(approval.ToEntityReference(), Assert.IsType<EntityReference>(attribute.Value));
            if (scenario == "stale-version")
                throw stale;
            draft[attribute.Key] = attribute.Value;
            if (scenario == "lost-reply")
                throw lost;
            return new UpdateResponse();
        });

        RegistrationApprovalReceipt? Link() =>
            submission.LinkApproval(review.Scope, identity, review, approvalRequest, approval.Id, default);
        Guid? Recover() =>
            Assert.IsType<RegistrationApprovalLookup>(submission.RecoverApproval(review.Scope, identity, review, approvalRequest, default)).ApprovalId;
        if (scenario == "recover-by-key")
            Assert.Equal(approval.Id, Recover());
        else if (scenario == "key-missing")
            Assert.Null(Recover());
        else if (recovering)
            Assert.Throws<InvalidOperationException>(() => Recover());
        else if (scenario is "fresh" or "existing")
            Assert.Equal(approval.Id, Assert.IsType<RegistrationApprovalReceipt>(Link()).ApprovalId);
        else if (scenario == "lost-reply")
        {
            Assert.Same(lost, Assert.Throws<TimeoutException>(() => Link()));
            Assert.Equal(approval.Id, Assert.IsType<RegistrationApprovalReceipt>(Link()).ApprovalId);
        }
        else if (scenario == "stale-version")
            Assert.Same(stale, Assert.Throws<FaultException<OrganizationServiceFault>>(() => Link()));
        else if (scenario is "channel-reassigned" or "identity-expired")
        {
            Assert.Null(Link());
            sdk.Verify(x => x.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never());
        }
        else
            Assert.Throws<InvalidOperationException>(() => Link());

        sdk.Verify(x => x.Execute(It.IsAny<UpdateRequest>()),
            scenario is "fresh" or "stale-version" or "lost-reply" or "recover-by-key" ? Times.Once() : Times.Never());
        var linkReads = scenario switch { "channel-reassigned" or "identity-expired" => 0, "lost-reply" => 2, _ => 1 };
        sdk.Verify(x => x.Retrieve(draft.LogicalName, draft.Id, It.IsAny<ColumnSet>()), Times.Exactly(linkReads));
        sdk.Verify(x => x.Retrieve(approval.LogicalName, approval.Id, It.IsAny<ColumnSet>()), Times.Exactly(recovering ? 0 : linkReads));
        sdk.Verify(x => x.RetrieveMultiple(It.Is<QueryExpression>(query => query.EntityName == "new_approval")),
            recovering && scenario != "key-inactive" ? Times.Once() : Times.Never());
        lease.Verify(x => x.Dispose(), Times.Exactly(scenario == "channel-reassigned" ? 1 : linkReads));
    }

    /// <summary>
    /// 建 F9 前以原草稿列版本保留唯一提交者。模擬已保存但回覆遺失、舊列已有簽核及資料變更，
    /// 驗證只有成功取得原作業保留才可提交，失敗和重送只讀回。
    /// </summary>
    [Theory]
    [InlineData("fresh")]
    [InlineData("already-reserved")]
    [InlineData("already-linked")]
    [InlineData("lost-reply")]
    [InlineData("different-intent")]
    public void ReserveApprovalCreate_UsesOriginalDraftVersion(string scenario)
    {
        var review = Review();
        var sdk = Setup();
        var draft = new Entity("new_memberdraft", Guid.NewGuid())
        {
            RowVersion = "123",
            ["new_tenantid"] = new EntityReference("account", review.Scope.ChurchId),
            ["new_lineuserid"] = review.LineUserId,
            ["new_payload"] = System.Text.Json.JsonSerializer.Serialize(new
            {
                Version = 1, review.Scope.ChannelId, review.OperationId, review.Name, review.Phone,
                review.CandidateContactIds, ApprovalCreateReserved = scenario == "already-reserved"
            }),
            ["statecode"] = new OptionSetValue(0),
            ["new_draftstatus"] = new OptionSetValue(100000001),
            ["new_expireson"] = Now.AddDays(30).UtcDateTime
        };
        if (scenario == "already-linked")
            draft["new_approvalid"] = new EntityReference("new_approval", Guid.NewGuid());
        sdk.Setup(x => x.Retrieve(draft.LogicalName, draft.Id, It.IsAny<ColumnSet>())).Returns(draft);
        var lost = new TimeoutException("模擬保留已保存但回覆遺失。");
        sdk.Setup(x => x.Execute(It.IsAny<UpdateRequest>())).Returns<OrganizationRequest>(request =>
        {
            var update = Assert.IsType<UpdateRequest>(request);
            Assert.Equal(draft.Id, update.Target.Id);
            Assert.Equal("123", update.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            var attribute = Assert.Single(update.Target.Attributes);
            Assert.Equal("new_payload", attribute.Key);
            var stored = Assert.IsType<string>(attribute.Value);
            using var document = System.Text.Json.JsonDocument.Parse(stored);
            Assert.True(document.RootElement.GetProperty("ApprovalCreateReserved").GetBoolean());
            Assert.Equal(review.OperationId, document.RootElement.GetProperty("OperationId").GetGuid());
            Assert.Equal(review.Name, document.RootElement.GetProperty("Name").GetString());
            draft[attribute.Key] = stored;
            if (scenario == "lost-reply")
                throw lost;
            return new UpdateResponse();
        });

        bool Reserve(PendingRegistration request) =>
            D365RegistrationDraftStore.ReserveApprovalCreate(sdk.Object, request, draft.Id, Now, default);

        if (scenario == "different-intent")
            Assert.Throws<InvalidOperationException>(() => Reserve(review with { OperationId = Guid.NewGuid() }));
        else if (scenario == "lost-reply")
            Assert.Same(lost, Assert.Throws<TimeoutException>(() => Reserve(review)));
        else
            Assert.Equal(scenario == "fresh", Reserve(review));
        if (scenario is "fresh" or "lost-reply")
            Assert.False(Reserve(review));
        sdk.Verify(x => x.Execute(It.IsAny<UpdateRequest>()),
            scenario is "fresh" or "lost-reply" ? Times.Once() : Times.Never());
    }

    /// <summary>
    /// 經一般註冊送審入口建立正式草稿。注入 F9 已提交但回覆遺失或發送前 F8 撤權，
    /// 驗證原草稿只建立一個 F9 事件，且只有已確認關聯和同範圍收件資格才發送一次。
    /// 注入空的審核人清單時，重送須讀回同一草稿與原單，發送保持零次，SDK 租約已歸還。
    /// </summary>
    [Theory]
    [InlineData("eligible")]
    [InlineData("empty-recipient-roster")]
    [InlineData("revoked")]
    [InlineData("unbound")]
    [InlineData("other-church")]
    [InlineData("lost-create-reply")]
    [InlineData("create-outcome-unknown")]
    [InlineData("bound-member")]
    [InlineData("same-binding")]
    [InlineData("foreign-binding")]
    [InlineData("notice-timeout")]
    public async Task ReviewSubmission_OnlyOriginalEventCanProduceAndSendCard(string scenario)
    {
        const string channelKey = "1234";
        const string lineUserId = "U0123456789abcdef0123456789abcdee";
        const string previousLineUserId = "U11111111111111111111111111111111";
        var hasMatch = scenario is "bound-member" or "same-binding" or "foreign-binding" or "notice-timeout";
        var expectsNotice = scenario is "bound-member" or "notice-timeout";
        var organization = Guid.NewGuid();
        var review = Review();
        var contactId = Guid.NewGuid();
        var previousContactId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var sdk = Setup();
        var key = new EntityKeyMetadata { LogicalName = "new_ak_approval_event",
            KeyAttributes = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"] };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
        var metadata = new EntityMetadata { LogicalName = "new_approval" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
        sdk.Setup(x => x.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_approval")))
            .Returns(new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } });
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection { ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(),
                ["BusinessUnitId"] = Guid.NewGuid() }
        });
        Entity? draft = null;
        Entity? approval = null;
        var recipient = new Entity("contact")
        {
            ["contactid"] = contactId,
            ["parentcustomerid"] = new EntityReference("account",
                scenario == "other-church" ? Guid.NewGuid() : review.Scope.ChurchId),
            ["statecode"] = new OptionSetValue(0),
            ["new_lineid"] = lineUserId
        };
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(value =>
        {
            var query = Assert.IsType<QueryExpression>(value);
            if (query.EntityName == "account")
                return new EntityCollection([Allocation(review.Scope, "matched")]);
            if (query.EntityName == "new_memberdraft")
                return new EntityCollection(draft is null ? [] : [draft]);
            if (query.EntityName == "new_approval")
                return new EntityCollection(approval is null ? [] : [approval]);
            Assert.Equal("contact", query.EntityName);
            if (query.LinkEntities.Count == 0)
            {
                if (query.ColumnSet.Columns.Contains("fullname"))
                    return new EntityCollection(hasMatch ? [new Entity("contact", previousContactId)
                    {
                        ["parentcustomerid"] = new EntityReference("account", review.Scope.ChurchId),
                        ["statecode"] = new OptionSetValue(0),
                        ["fullname"] = review.Name,
                        ["mobilephone"] = review.Phone
                    }] : []);
                Assert.True(hasMatch);
                Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "contactid" &&
                    Equals(Assert.Single(condition.Values), previousContactId));
                return new EntityCollection([new Entity("contact", previousContactId)
                {
                    ["parentcustomerid"] = new EntityReference("account",
                        scenario == "foreign-binding" ? Guid.NewGuid() : review.Scope.ChurchId),
                    ["statecode"] = new OptionSetValue(0),
                    ["new_lineid"] = scenario == "same-binding" ? review.LineUserId : previousLineUserId
                }]);
            }
            var permission = Assert.Single(Assert.Single(Assert.Single(query.LinkEntities).LinkEntities).LinkEntities);
            Assert.Equal("new_rolepermission", permission.LinkToEntityName);
            Assert.Contains(permission.LinkCriteria.Conditions, condition => condition.AttributeName == "new_feature" &&
                Equals(Assert.Single(condition.Values), "memberregistration_review"));
            return new EntityCollection(scenario == "empty-recipient-roster" ? [] : [recipient]);
        });
        sdk.Setup(x => x.Execute(It.IsAny<CreateRequest>())).Returns<OrganizationRequest>(value =>
        {
            draft = Assert.IsType<CreateRequest>(value).Target;
            draft["statecode"] = new OptionSetValue(0);
            draft.RowVersion = "1";
            return new CreateResponse { Results = new ParameterCollection { ["id"] = draft.Id } };
        });
        sdk.Setup(x => x.Retrieve("new_memberdraft", It.IsAny<Guid>(), It.IsAny<ColumnSet>())).Returns(
            (string _, Guid id, ColumnSet _) => draft?.Id == id ? draft : throw new InvalidOperationException());
        sdk.Setup(x => x.Retrieve("new_approval", approvalId, It.IsAny<ColumnSet>())).Returns(
            () => approval ?? throw new InvalidOperationException());
        sdk.Setup(x => x.Execute(It.IsAny<UpdateRequest>())).Returns<OrganizationRequest>(value =>
        {
            var update = Assert.IsType<UpdateRequest>(value);
            Assert.Equal(draft!.RowVersion, update.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            var attribute = Assert.Single(update.Target.Attributes);
            draft[attribute.Key] = attribute.Value;
            draft.RowVersion = draft.RowVersion == "1" ? "2" : "3";
            return new UpdateResponse();
        });

        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        var active = false;
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose()).Callback(() => active = false);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(() =>
        {
            Assert.False(active);
            active = true;
            return lease.Object;
        });
        var approvals = new Mock<IApprovalService>(MockBehavior.Strict);
        var lost = new TimeoutException("模擬 F9 提交後回覆遺失。");
        approvals.Setup(x => x.CreateAsync(It.IsAny<ApprovalRequest>(), default)).Returns((ApprovalRequest request, CancellationToken _) =>
        {
            Assert.False(active);
            Assert.Equal(draft!.Id, request.SubjectId);
            Assert.Equal("2", draft.RowVersion);
            Assert.Empty(request.Fields);
            Assert.Equal("memberregistration_review", request.ApproverFeature);
            if (scenario == "create-outcome-unknown")
                return Task.FromException<ApprovalCard>(lost);
            approval = new Entity("new_approval", approvalId)
            {
                ["new_tenantid"] = new EntityReference("account", review.Scope.ChurchId),
                ["new_type"] = request.Type,
                ["new_subjectentity"] = request.SubjectEntity,
                ["new_subjectid"] = request.SubjectId.ToString("N"),
                ["new_approverfeature"] = request.ApproverFeature,
                ["new_expiresat"] = Now.AddDays(1).UtcDateTime,
                ["new_status"] = new OptionSetValue(100000000),
                ["statecode"] = new OptionSetValue(0)
            };
            return scenario == "lost-create-reply" ? Task.FromException<ApprovalCard>(lost) :
                Task.FromResult(Construct<ApprovalCard>(approvalId, Now.AddDays(1), request, new string('a', 64)));
        });
        var actor = new Actor(contactId, review.Scope.ChurchId, "GoodShepherd2");
        var actors = new Mock<IApprovalActorResolver>(MockBehavior.Strict);
        actors.Setup(x => x.ResolveAsync(approvalId, channelKey, lineUserId, default)).ReturnsAsync(() =>
        {
            Assert.False(active);
            return scenario == "unbound" ? null : actor;
        });
        actors.Setup(x => x.ResolveAsync(approvalId, channelKey, previousLineUserId, default)).ReturnsAsync(() =>
        {
            Assert.False(active);
            return new Actor(previousContactId, review.Scope.ChurchId, "GoodShepherd2");
        });
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        var target = new DataScope(review.Scope.ChurchId, null, null);
        access.Setup(x => x.AuthorizeAsync(actor, "memberregistration_review", AccessOperation.Update, target, default))
            .ReturnsAsync(scenario == "revoked" ? new AccessDecision(false, null, "NoPermission") :
                new AccessDecision(true, ScopeLevel.Tenant, "Allowed"));
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        gateway.Setup(x => x.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(),
            It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional, $"member-registration-review:{approvalId:N}", default))
            .ReturnsAsync((PushScope scope, IReadOnlyList<string> recipients, IReadOnlyList<ISendMessage> messages,
                MessageCategory _, string _, CancellationToken _) =>
            {
                Assert.False(active);
                Assert.Equal(channelKey, scope.ChannelKey);
                Assert.Equal(review.Scope.ChurchId, scope.TenantId);
                Assert.Equal(lineUserId, Assert.Single(recipients));
                Assert.IsType<FlexMessage>(Assert.Single(messages));
                Assert.Equal(approvalId, draft!.GetAttributeValue<EntityReference>("new_approvalid").Id);
                return Construct<LinePushGatewayResult>(1, false, PushRejectedReason.None, Array.Empty<SendBatchSummary>());
            });
        var options = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new MenuJobChannelAuthority(manager.Object, options, new LiffOptions("12345", channelKey, ""));
        var noticeFault = new TimeoutException("模擬原綁定提醒發送回覆遺失。");
        gateway.Setup(x => x.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(),
            It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional, $"member-binding-review-notice:{approvalId:N}", default))
            .Returns((PushScope scope, IReadOnlyList<string> recipients, IReadOnlyList<ISendMessage> messages,
                MessageCategory _, string _, CancellationToken _) =>
            {
                Assert.False(active);
                Assert.Equal(channelKey, scope.ChannelKey);
                Assert.Equal(review.Scope.ChurchId, scope.TenantId);
                Assert.Equal(previousLineUserId, Assert.Single(recipients));
                var notice = Assert.IsType<TextMessage>(Assert.Single(messages)).Text;
                Assert.DoesNotContain(review.Name, notice, StringComparison.Ordinal);
                Assert.DoesNotContain(review.Phone, notice, StringComparison.Ordinal);
                return scenario == "notice-timeout" ? Task.FromException<LinePushGatewayResult>(noticeFault) :
                    Task.FromResult(Construct<LinePushGatewayResult>(1, false, PushRejectedReason.None, Array.Empty<SendBatchSummary>()));
            });
        await using var diagnostics = new ExceptionDiagnostics(Path.GetTempPath(), outputOptions: new(false, false));
        var handler = new RegistrationReviewHandler(approvals.Object, actors.Object, access.Object, gateway.Object,
            authority, options, diagnostics);
        var submission = new RegistrationDraftSubmission(options, authority, new FixedClock(), handler);
        var identity = new LiffIdentity(review.LineUserId, null, Now.AddMinutes(1));
        var request = new RegistrationRequest(review.Scope, review.LineUserId, review.OperationId, review.Name, review.Phone);

        Task<Guid> Submit() => submission.SubmitAsync(review.Scope, identity, request, default);
        if (scenario is "lost-create-reply" or "create-outcome-unknown")
            Assert.Same(lost, await Assert.ThrowsAsync<TimeoutException>(Submit));
        else if (scenario == "other-church")
            await Assert.ThrowsAsync<InvalidOperationException>(Submit);
        else
            Assert.Equal(await Submit(), draft!.Id);
        Assert.Equal(await Submit(), draft!.Id);
        var link = draft.GetAttributeValue<EntityReference>("new_approvalid");
        if (scenario == "create-outcome-unknown")
            Assert.Null(link);
        else
        {
            Assert.Equal("new_approval", link.LogicalName);
            Assert.Equal(approvalId, link.Id);
            Assert.Equal(draft.Id.ToString("N"), approval!.GetAttributeValue<string>("new_subjectid"));
        }

        if (scenario == "empty-recipient-roster")
            actors.VerifyNoOtherCalls();

        approvals.Verify(x => x.CreateAsync(It.IsAny<ApprovalRequest>(), default), Times.Once());
        sdk.Verify(x => x.Execute(It.IsAny<CreateRequest>()), Times.Once());
        sdk.Verify(x => x.Execute(It.IsAny<UpdateRequest>()),
            scenario == "create-outcome-unknown" ? Times.Once() : Times.Exactly(2));
        gateway.Verify(x => x.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(),
            It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional, $"member-registration-review:{approvalId:N}", default),
            scenario == "eligible" || hasMatch ? Times.Once() : Times.Never());
        gateway.Verify(x => x.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(),
            It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional, $"member-binding-review-notice:{approvalId:N}", default),
            expectsNotice ? Times.Once() : Times.Never());
        Assert.False(active);
    }

    /// <summary>建立僅供替身的 F9 卡片或 F5 回執，保留程式庫在正式應用的內部建構邊界。</summary>
    private static T Construct<T>(params object[] arguments) where T : class =>
        (T)Assert.Single(typeof(T).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)).Invoke(arguments);

    /// <summary>
    /// 清單只發布同教會及 Channel 的正式草稿。原單已核准但草稿仍審核中應留案件待對帳，
    /// 異 Channel 的同狀況不得發布。注入重複、跨界及截斷時整批拒絕，替身不允許資料寫入。
    /// </summary>
    [Theory]
    [InlineData("two-same-name")]
    [InlineData("ambiguous-channel")]
    [InlineData("old-channel")]
    [InlineData("linked-pending")]
    [InlineData("linked-approved-draft-pending")]
    [InlineData("linked-approved-old-channel")]
    [InlineData("linked-rejected")]
    [InlineData("linked-expired")]
    [InlineData("linked-past-deadline")]
    [InlineData("linked-missing")]
    [InlineData("linked-foreign")]
    [InlineData("linked-wrong-draft")]
    [InlineData("linked-wrong-purpose")]
    [InlineData("foreign-church")]
    [InlineData("duplicate")]
    [InlineData("truncated")]
    public void ReviewQueue_PublishesOnlyVerifiedDrafts(string scenario)
    {
        var review = Review();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        Entity Draft(Guid church, Guid channel) => new("new_memberdraft", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", church),
            ["statecode"] = new OptionSetValue(0),
            ["new_draftstatus"] = new OptionSetValue(100000001),
            ["new_expireson"] = Now.AddDays(30).UtcDateTime,
            ["new_payload"] = System.Text.Json.JsonSerializer.Serialize(new
            {
                Version = 1, ChannelId = channel, review.OperationId, review.Name, review.Phone, review.CandidateContactIds,
                ApprovalCreateReserved = true
            })
        };
        var first = Draft(review.Scope.ChurchId, review.Scope.ChannelId);
        var second = scenario switch
        {
            "duplicate" => first,
            "old-channel" or "linked-approved-old-channel" => Draft(review.Scope.ChurchId, Guid.NewGuid()),
            "foreign-church" => Draft(Guid.NewGuid(), review.Scope.ChannelId),
            _ => Draft(review.Scope.ChurchId, review.Scope.ChannelId)
        };
        if (scenario == "ambiguous-channel")
        {
            var original = second.GetAttributeValue<string>("new_payload");
            var other = System.Text.Json.JsonSerializer.Serialize(new { ChannelId = Guid.NewGuid() });
            second["new_payload"] = other[..^1] + "," + original[1..];
        }
        if (scenario.StartsWith("linked-", StringComparison.Ordinal))
        {
            var approvalId = Guid.NewGuid();
            second["new_approvalid"] = new EntityReference("new_approval", approvalId);
            if (scenario != "linked-missing")
            {
                var approvalStatus = scenario switch
                {
                    "linked-approved-draft-pending" or "linked-approved-old-channel" => 100000001,
                    "linked-rejected" => 100000002,
                    "linked-expired" => 100000003,
                    _ => 100000000
                };
                void Approval(string column, object value) =>
                    second["approval." + column] = new AliasedValue("new_approval", column, value);
                Approval("new_approvalid", approvalId);
                Approval("new_tenantid", new EntityReference("account",
                    scenario == "linked-foreign" ? Guid.NewGuid() : review.Scope.ChurchId));
                Approval("new_type", scenario == "linked-wrong-purpose" ? "onboarding" : "memberregistration");
                Approval("new_subjectentity", "new_memberdraft");
                Approval("new_subjectid", (scenario == "linked-wrong-draft" ? Guid.NewGuid() : second.Id).ToString("N"));
                Approval("new_approverfeature", "memberregistration_review");
                Approval("statecode", new OptionSetValue(0));
                Approval("new_status", new OptionSetValue(approvalStatus));
                Approval("new_expiresat", (scenario == "linked-past-deadline" ? Now : Now.AddDays(1)).UtcDateTime);
            }
        }
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(input =>
        {
            var query = Assert.IsType<QueryExpression>(input);
            Assert.Equal("new_memberdraft", query.EntityName);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                Equals(Assert.Single(condition.Values), review.Scope.ChurchId));
            Assert.DoesNotContain("new_lineuserid", query.ColumnSet.Columns);
            var join = Assert.Single(query.LinkEntities);
            Assert.Equal(("new_approval", "new_approvalid", "new_approvalid", JoinOperator.LeftOuter),
                (join.LinkToEntityName, join.LinkFromAttributeName, join.LinkToAttributeName, join.JoinOperator));
            Assert.Contains(join.LinkCriteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                Equals(Assert.Single(condition.Values), review.Scope.ChurchId));
            Assert.DoesNotContain("new_tokenhash", join.Columns.Columns);
            return new EntityCollection([first, second]) { MoreRecords = scenario == "truncated" };
        });

        IReadOnlyList<RegistrationReviewQueueEntry> Read() =>
            D365RegistrationDraftStore.ReadReviewQueue(sdk.Object, review.Scope, Now, default);

        if (scenario is "ambiguous-channel" or "foreign-church" or "duplicate" or "truncated" or "linked-foreign" or
            "linked-wrong-draft" or "linked-wrong-purpose")
            Assert.Throws<InvalidOperationException>(() => Read());
        else
        {
            var result = Read();
            Assert.Equal(scenario is "old-channel" or "linked-approved-old-channel" or "linked-rejected" or "linked-expired" ? 1 : 2, result.Count);
            Assert.Equal(first.Id, result[0].Id);
            if (result.Count == 2)
                Assert.Equal(second.Id, result[1].Id);
            Assert.All(result, item =>
            {
                Assert.Equal(review.Name, item.Name);
                Assert.Equal("678", item.PhoneSuffix);
                Assert.Equal(scenario != "linked-pending" || item.Id == first.Id, item.NeedsReconciliation);
            });
        }
        sdk.VerifyAll();
        sdk.VerifyNoOtherCalls();
    }

    /// <summary>驗證管理清單的 LIFF、即時 F8 及配發閘門，含讀取途中撤權。每次借用的租約都須歸還。</summary>
    [Theory]
    [InlineData("allowed", 200, 2, 3)]
    [InlineData("not-authenticated", 403, 0, 0)]
    [InlineData("self-scope", 403, 1, 0)]
    [InlineData("revoked-after-read", 403, 2, 2)]
    [InlineData("reassigned-after-read", 403, 2, 3)]
    public async Task ReviewQueue_HttpChecksAuthorizationAtPublication(string scenario, int status,
        int authorizedCalls, int leases)
    {
        var organization = Guid.NewGuid();
        var review = Review();
        var contact = Guid.NewGuid();
        var actor = new Actor(contact, review.Scope.ChurchId, "GoodShepherd2");
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        var authorizations = 0;
        access.Setup(value => value.AuthorizeAsync(actor, "memberregistration_review", AccessOperation.Update,
            new DataScope(review.Scope.ChurchId, null, null), default)).ReturnsAsync(() =>
        {
            authorizations++;
            if (scenario == "self-scope")
                return new AccessDecision(true, ScopeLevel.Self, "Allowed");
            return scenario == "revoked-after-read" && authorizations == 2
                ? new AccessDecision(false, null, "NoPermission") : new AccessDecision(true, ScopeLevel.Tenant, "Allowed");
        });

        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(value => value.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection { ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(),
                ["BusinessUnitId"] = Guid.NewGuid() }
        });
        var channelReads = 0;
        sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(input =>
        {
            var query = Assert.IsType<QueryExpression>(input);
            if (query.EntityName == "account")
            {
                channelReads++;
                return new EntityCollection([Allocation(review.Scope,
                    scenario == "reassigned-after-read" && channelReads == 3 ? "foreign-channel" : "matched")]);
            }
            Assert.Equal("new_memberdraft", query.EntityName);
            return new EntityCollection();
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(default)).Returns(lease.Object);
        var options = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new MenuJobChannelAuthority(manager.Object, options, new LiffOptions("12345", "1234", ""));
        var queue = new RegistrationReviewQueue(access.Object, authority, options, new FixedClock());
        var context = new DefaultHttpContext();
        if (scenario != "not-authenticated")
            context.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(contact, review.Scope.ChurchId, []);

        var result = await RegisterEndpoints.ReadReviewQueueAsync(context, queue);
        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal(authorizedCalls, authorizations);
        manager.Verify(value => value.Acquire(default), Times.Exactly(leases));
        lease.Verify(value => value.Dispose(), Times.Exactly(leases));
        sdk.Verify(value => value.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "new_memberdraft")),
            leases > 0 ? Times.Once() : Times.Never());
    }

    /// <summary>合成 SDK 只提供已發布的教會及 LINE 主體唯一鍵。</summary>
    private static Mock<IOrganizationService> Setup(EntityKeyIndexStatus status = EntityKeyIndexStatus.Active)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var key = new EntityKeyMetadata { LogicalName = "new_ak_memberdraft", KeyAttributes = ["new_tenantid", "new_lineuserid"] };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, status);
        var metadata = new EntityMetadata { LogicalName = "new_memberdraft" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
        sdk.Setup(x => x.Execute(It.IsAny<RetrieveEntityRequest>())).Returns(new RetrieveEntityResponse
        {
            Results = new ParameterCollection { ["EntityMetadata"] = metadata }
        });
        return sdk;
    }
}
