/*
 * 檔案整體說明
 * 目的與定位：驗證開通審核由正式 Host 的 LINE 事件分派到案件 CAS。C-029 核驗與 F9 最終決定各自驗證其信任邊界。
 * 主要功能與流程：以真實 HTTP Receiver、LINE 簽章、queue 與 dispatcher 送件，注入單案合成 Contact、去重、名單、案件與 LINE 回覆傳輸；斷言事件 ID 與明確核驗目標一起保存，並用回覆新卡片的簽章按鈕取消。
 * 使用邊界與維護：固定平台帳戶及頻道由 Host 設定提供，簽章金鑰在測試內即時產生。錯頻道、變造動作、撤權、舊卡及重送全部驗證寫入次數。注入停用、取消測試旗標或換成不同 ID 的平台帳戶，須在查詢 Contact 前拒絕。
 * 資源與驗證：SDK 租約透過合成計數核對歸還；事件 scope 與 127.0.0.1 Host 皆確定處置。測試不連 LINE 或 D365。
 * 租約故障案例：從 Host 的事件 scope 借用正式核驗處理器，注入同步查詢逾時、呼叫端取消及歸還失敗。核對原例外、淘汰與歸還順序，並確認讀取失敗或歸還失敗都不交付營運身分。
 * 最終決定案例：合成 SDK 讀回 F9 的正式識別、發行結構與條件更新，真 F9 和產品處理器共用此 Host。竄改憑證、核驗未完整、撤權、預檢後補件與重送各驗寫入界線，並核對帳戶配發與 3a 操作只接收原案。推播替身在核准通知到達時驗證 3a 已先切換，並檢查收件人。
 */
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using LineMessagingProcessor.Core.Gateway;
using LineMessagingProcessor.RichMenus;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>用真實 Host 的 DI 及 dispatcher 核對核驗事件的權限、版本與寫入範圍。</summary>
[Collection("F2Host")]
public sealed class VerificationPostbackHostingTests
{
    private const string T00 = "2000000001";
    private const string ChannelSecret = "synthetic-verification-channel";
    private const string OperatorLineId = "U11111111111111111111111111111111";
    private const string Product = "GoodShepherd2";

    /// <summary>確認即時撤權、舊卡、變造及重送均不更新，依序設定與取消只各寫一次。</summary>
    [Fact]
    public async Task VerificationPostback_HostDispatch_RechecksOperatorAndWritesOnlyChangedTargets()
    {
        Guid platform = Guid.NewGuid();
        Guid contactId = Guid.NewGuid();
        TenantApplication current = CreateApplication(new VerificationChecklist(), "1");
        var store = new Mock<IReviewStore>(MockBehavior.Strict);
        var roster = new Mock<IReviewOperatorRoster>(MockBehavior.Strict);
        bool allowed = true;
        var writes = new List<VerificationMutation>();
        roster.Setup(r => r.IsOperatorAsync(contactId, It.IsAny<CancellationToken>())).ReturnsAsync(() => allowed);
        store.Setup(s => s.FindByIdAsync(Product, current.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => current);
        store.Setup(s => s.TryUpdateVerificationAsync(It.IsAny<VerificationMutation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((VerificationMutation mutation, CancellationToken _) =>
            {
                Assert.Equal(current.Id, mutation.ApplicationId);
                Assert.Equal(current.Version, mutation.ExpectedVersion);
                writes.Add(mutation);
                current = CreateApplication(mutation.Checklist, (writes.Count + 1).ToString(CultureInfo.InvariantCulture), current.Id);
                return true;
            });

        var contact = new Entity("contact", contactId)
        {
            ["parentcustomerid"] = new EntityReference("account", platform),
            ["new_lineid"] = OperatorLineId,
            ["statecode"] = new OptionSetValue(0)
        };
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var activePlatform = new Entity("account", platform)
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001)
        };
        Entity platformRow = activePlatform;
        sdk.Setup(s => s.Retrieve("account", platform, It.IsAny<ColumnSet>())).Returns(() => platformRow);
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("contact", query.EntityName);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "parentcustomerid" &&
                Equals(Assert.Single(condition.Values), platform));
            return new EntityCollection([contact]);
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(l => l.Service).Returns(sdk.Object);
        lease.Setup(l => l.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(m => m.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);

        var replies = new List<string>();
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(store.Object);
            services.AddSingleton(roster.Object);
            services.AddSingleton(manager.Object);
            services.AddSingleton(CreateDeduplicator());
            services.PostConfigure<HttpClientFactoryOptions>("GoodShepherd2.VerificationReply", options =>
                options.HttpMessageHandlerBuilderActions.Add(builder =>
                {
                    builder.PrimaryHandler.Dispose();
                    builder.PrimaryHandler = new RecordingReplyTransport(replies);
                }));
        }, new Dictionary<string, string?>
        {
            ["ThreeProducts:Line:T00:ChannelId"] = T00,
            ["ThreeProducts:Line:T00:ChannelSecret"] = ChannelSecret,
            ["ThreeProducts:Line:T00:ChannelAccessToken"] = "synthetic-verification-access",
            [VerificationHosting.PlatformAccountKey] = platform.ToString("D"),
            [VerificationHosting.SigningKey] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        });
        await host.InitializeAsync();
        var signer = host.Services.GetRequiredService<VerificationPostbackSigner>();
        var action = new SignedVerificationAction(current.Id, 2, VerificationItem.IdentityAndName, true, 0);
        string set = signer.Sign(action);
        string stale = signer.Sign(action with { ReviewVersion = 1 });

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var handler = Assert.Single(scope.ServiceProvider.GetServices<IChurchMessageHandler>().OfType<VerificationPostbackHandler>());
            Assert.False(handler.CanHandle(CreateEnvelope("2000000002", "other-channel", set)));
        }
        await SendAsync(host, "altered", set[..^45] + "0" + set[^44..]);
        manager.Verify(m => m.Acquire(It.IsAny<CancellationToken>()), Times.Never);
        platformRow = new Entity("account", platform)
        {
            ["statecode"] = new OptionSetValue(1),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001)
        };
        await SendAsync(host, "inactive-platform", set);
        platformRow["statecode"] = new OptionSetValue(0);
        platformRow["new_istesttenant"] = new OptionSetValue(100000000);
        await SendAsync(host, "non-test-platform", set);
        platformRow["new_istesttenant"] = new OptionSetValue(100000001);
        platformRow.Id = Guid.NewGuid();
        await SendAsync(host, "wrong-platform", set);
        sdk.Verify(s => s.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        roster.Verify(r => r.IsOperatorAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        store.Verify(s => s.FindByIdAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(writes);
        platformRow = activePlatform;
        await SendAsync(host, "stale", stale);
        allowed = false;
        await SendAsync(host, "revoked", set);
        Assert.Empty(writes);
        Assert.Empty(replies);
        allowed = true;
        await SendAsync(host, "line-event-set", set);
        string clear = ReadFirstAction(Assert.Single(replies), "line-event-set");
        Assert.True(signer.TryVerify(clear, out var clearAction));
        Assert.Equal(action with { Verified = false, ItemRevision = 1 }, clearAction);
        await SendAsync(host, "line-event-set", set);
        Assert.Single(replies);
        await SendAsync(host, "line-event-clear", clear);
        Assert.Equal(2, replies.Count);
        Assert.True(signer.TryVerify(ReadFirstAction(replies[1], "line-event-clear"), out var nextAction));
        Assert.Equal(action with { ItemRevision = 2 }, nextAction);
        await SendAsync(host, "line-event-set", set);
        await SendAsync(host, "line-event-clear", clear);
        Assert.Equal(2, replies.Count);

        Assert.Collection(writes,
            applied =>
            {
                Assert.True(applied.Checklist.IdentityAndNameVerified);
                Assert.Equal("line-event-set", applied.Checklist.IdentityAudit?.EventId);
                Assert.Equal(OperatorLineId, applied.Checklist.IdentityAudit?.OperatorLineUserId);
            },
            cancelled =>
            {
                Assert.False(cancelled.Checklist.IdentityAndNameVerified);
                Assert.Equal("line-event-clear", cancelled.Checklist.IdentityAudit?.EventId);
                Assert.Equal(2, cancelled.Checklist.IdentityAudit?.Revision);
            });
        roster.Verify(r => r.IsOperatorAsync(contactId, It.IsAny<CancellationToken>()), Times.Exactly(4));
        sdk.Verify(s => s.Retrieve("account", platform, It.IsAny<ColumnSet>()), Times.Exactly(7));
        lease.Verify(l => l.Dispose(), Times.Exactly(7));
        var queue = Assert.IsType<BoundedWebhookEventQueue>(host.Queue);
        await host.DisposeAsync();
        Assert.True(host.HostStopped);
        Assert.True(host.PortReleased);
        Assert.Equal(0, queue.GetSnapshot().Workers);
        Assert.Throws<ObjectDisposedException>(() => signer.Sign(action));
    }

    /// <summary>注入讀取及清理故障，核對原錯誤或取消不被蓋掉，且租約未成功歸還時不繼續驗權。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task VerificationPostback_ContactLease_PreservesThePrimaryFailure(bool timeout, bool cancelled)
    {
        Guid platform = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var primary = new TimeoutException("Synthetic verification lookup timeout.");
        var release = new IOException("Synthetic verification lease release failure.");
        var cleanup = new List<string>();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(s => s.Retrieve("account", platform, It.IsAny<ColumnSet>())).Returns(() =>
        {
            if (timeout) throw primary;
            if (cancelled)
            {
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
            }
            return new Entity("account", platform)
            {
                ["statecode"] = new OptionSetValue(0),
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001)
            };
        });
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(new EntityCollection(
        [
            new Entity("contact", Guid.NewGuid())
            {
                ["statecode"] = new OptionSetValue(0),
                ["parentcustomerid"] = new EntityReference("account", platform),
                ["new_lineid"] = OperatorLineId
            }
        ]));
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(l => l.Service).Returns(sdk.Object);
        lease.Setup(l => l.MarkFaulted()).Callback(() => cleanup.Add("fault"))
            .Throws(new IOException("Synthetic verification lease fault failure."));
        lease.Setup(l => l.Dispose()).Callback(() => cleanup.Add("release")).Throws(release);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(m => m.Acquire(cancellation.Token)).Returns(lease.Object);
        var store = new Mock<IReviewStore>(MockBehavior.Strict);
        var roster = new Mock<IReviewOperatorRoster>(MockBehavior.Strict);
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(manager.Object);
            services.AddSingleton(store.Object);
            services.AddSingleton(roster.Object);
        }, new Dictionary<string, string?>
        {
            ["ThreeProducts:Line:T00:ChannelId"] = T00,
            ["ThreeProducts:Line:T00:ChannelSecret"] = ChannelSecret,
            ["ThreeProducts:Line:T00:ChannelAccessToken"] = "synthetic-verification-access",
            [VerificationHosting.PlatformAccountKey] = platform.ToString("D"),
            [VerificationHosting.SigningKey] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        });
        await host.InitializeAsync();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var handler = Assert.Single(scope.ServiceProvider.GetServices<IChurchMessageHandler>().OfType<VerificationPostbackHandler>());
            var signer = host.Services.GetRequiredService<VerificationPostbackSigner>();
            string data = signer.Sign(new SignedVerificationAction(Guid.NewGuid(), 2, VerificationItem.IdentityAndName, true, 0));
            var envelope = CreateEnvelope(T00, "verification-lease-fault", data);

            var observed = await Record.ExceptionAsync(() => handler.HandleAsync(envelope, cancellation.Token).AsTask());

            if (cancelled)
                Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(observed).CancellationToken);
            else
                Assert.Same(timeout ? (Exception)primary : release, observed);
        }
        if (timeout)
            Assert.Collection(cleanup, step => Assert.Equal("fault", step), step => Assert.Equal("release", step));
        else
            Assert.Equal("release", Assert.Single(cleanup));
        manager.Verify(m => m.Acquire(cancellation.Token), Times.Once);
        store.VerifyNoOtherCalls();
        roster.VerifyNoOtherCalls();
    }

    /// <summary>
    /// 經真實 LINE 驗簽、佇列、F9 及產品處理器送達案件。竄改 token、F8 撤權或核驗不足時不消耗 F9；
    /// 同一已驗事件重送後，F9 和案件各只寫入一次，且只配發當案。所有 SDK／HTTP 替身由本案例隔離持有。
    /// </summary>
    [Fact]
    public async Task FinalApproval_HostDispatch_ConsumesF9AndWritesOnlyTheAuthorizedCase()
    {
        Guid platform = Guid.NewGuid(), organization = Guid.NewGuid(), contactId = Guid.NewGuid();
        Guid approvalId = Guid.NewGuid();
        const string feature = GoodShepherd2OnboardingFeatures.Review;
        const string token = "1111111111111111111111111111111111111111111111111111111111111111";
        TenantApplication current = CreateApplication(new VerificationChecklist(), "1");
        var caseRow = new Entity("new_tenantapplication", current.Id)
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_product"] = Product,
            ["new_reviewversion"] = 2,
            ["new_appstatus"] = new OptionSetValue(100000002)
        };
        var platformRow = new Entity("account", platform)
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001)
        };
        var contact = new Entity("contact", contactId)
        {
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = new EntityReference("account", platform),
            ["new_lineid"] = OperatorLineId
        };
        var approvalRow = new Entity("new_approval", approvalId)
        {
            RowVersion = "1",
            ["statecode"] = new OptionSetValue(0),
            ["new_tenantid"] = new EntityReference("account", platform),
            ["new_type"] = "tenantapplication_v2",
            ["new_subjectentity"] = caseRow.LogicalName,
            ["new_subjectid"] = caseRow.Id.ToString("N"),
            ["new_status"] = new OptionSetValue(100000000),
            ["new_tokenhash"] = Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(token))),
            ["new_expiresat"] = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc),
            ["new_approverfeature"] = feature,
            ["new_rejectreasons"] = "[]"
        };
        var metadata = CreateApprovalMetadata();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(s => s.Execute(It.IsAny<WhoAmIRequest>()))
            .Returns(new WhoAmIResponse { Results = { ["OrganizationId"] = organization } });
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(request =>
                request.LogicalName == "new_approval" && !request.RetrieveAsIfPublished)))
            .Returns(new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } });
        sdk.Setup(s => s.Retrieve("account", platform, It.IsAny<ColumnSet>())).Returns(platformRow);
        sdk.Setup(s => s.Retrieve("contact", contactId, It.IsAny<ColumnSet>())).Returns(contact);
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Entity row = query.EntityName switch
            {
                "new_approval" => approvalRow,
                "new_tenantapplication" => caseRow,
                "contact" => contact,
                _ => throw new InvalidOperationException("Unexpected synthetic approval query.")
            };
            string key = query.EntityName == "contact" ? "parentcustomerid" : query.EntityName + "id";
            Guid value = query.EntityName == "contact" ? platform : row.Id;
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == key &&
                Equals(Assert.Single(condition.Values), value));
            return new EntityCollection([row]);
        });
        sdk.Setup(s => s.Execute(It.IsAny<UpdateRequest>())).Returns((OrganizationRequest request) =>
        {
            var update = Assert.IsType<UpdateRequest>(request);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal(approvalId, update.Target.Id);
            Assert.Equal(approvalRow.RowVersion, update.Target.RowVersion);
            Assert.Equal(contactId, update.Target.GetAttributeValue<EntityReference>("new_decidedby").Id);
            foreach (var attribute in update.Target.Attributes)
                approvalRow[attribute.Key] = attribute.Value;
            approvalRow.RowVersion = "2";
            return new UpdateResponse();
        });

        int borrowed = 0, returned = 0;
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(m => m.Acquire(It.IsAny<CancellationToken>())).Returns((CancellationToken ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref borrowed);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            int disposed = 0;
            lease.SetupGet(l => l.Service).Returns(sdk.Object);
            lease.Setup(l => l.Dispose()).Callback(() =>
            {
                Assert.Equal(0, Interlocked.Exchange(ref disposed, 1));
                Interlocked.Increment(ref returned);
            });
            return lease.Object;
        });

        bool allowed = true;
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(p => p.AuthorizeAsync(new Actor(contactId, platform, Product), feature, AccessOperation.Update,
                new DataScope(platform, null, null), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new AccessDecision(allowed, allowed ? ScopeLevel.Tenant : null, "synthetic"));
        var roster = new Mock<IReviewOperatorRoster>(MockBehavior.Strict);
        roster.Setup(r => r.IsOperatorAsync(contactId, It.IsAny<CancellationToken>())).ReturnsAsync(() => allowed);
        var store = new Mock<IReviewStore>(MockBehavior.Strict);
        bool supplementAfterRead = false;
        bool revokeWhenSupplement = false;
        store.Setup(s => s.FindByIdAsync(Product, current.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() =>
        {
            TenantApplication snapshot = current;
            if (supplementAfterRead)
            {
                supplementAfterRead = false;
                current = CreateApplication(new VerificationChecklist(), "3", snapshot.Id, reviewVersion: 3);
                caseRow["new_reviewversion"] = 3;
                if (revokeWhenSupplement) allowed = false;
            }
            return snapshot;
        });
        store.Setup(s => s.TryUpdateReviewAsync(It.IsAny<ReviewMutation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ReviewMutation mutation, CancellationToken _) =>
            {
                Assert.Equal(100000001, approvalRow.GetAttributeValue<OptionSetValue>("new_status").Value);
                Assert.Equal(Volatile.Read(ref borrowed), Volatile.Read(ref returned));
                Assert.Equal(caseRow.Id, mutation.ApplicationId);
                Assert.Equal(current.Version, mutation.ExpectedVersion);
                Assert.Equal(contactId, mutation.ReviewerContactId);
                Assert.Equal(ApplicationStatus.Approved, mutation.TargetStatus);
                current = current.WithReview(mutation, "3");
                return true;
            });
        var provisioning = new Mock<ITenantProvisioning>(MockBehavior.Strict);
        provisioning.Setup(p => p.EnsureTenantAsync(
            It.Is<TenantApplication>(row => row.Id == caseRow.Id && row.Status == ApplicationStatus.Approved),
            It.IsAny<CancellationToken>())).ReturnsAsync(Guid.NewGuid());
        var menus = new Mock<ILineRichMenuAssignmentWorkflow>(MockBehavior.Strict);
        menus.Setup(workflow => workflow.AssignOrThrowAsync(OperatorLineId, "3a", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var push = new RecordingApprovalPush(platform, caseRow.Id, () =>
            menus.Verify(workflow => workflow.AssignOrThrowAsync(OperatorLineId, "3a", It.IsAny<CancellationToken>()), Times.Once));
        int directoryOpened = 0, directoryClosed = 0;
        var channelSource = new Mock<IChannelDirectorySource>(MockBehavior.Strict);
        channelSource.SetupGet(s => s.Product).Returns(Product);
        channelSource.SetupGet(s => s.OrganizationId).Returns(organization);
        channelSource.Setup(s => s.OpenAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref directoryOpened);
                var channelLease = new Mock<IChannelDirectorySourceLease>(MockBehavior.Strict);
                channelLease.Setup(l => l.ReadAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(Array.Empty<ChannelDirectoryRecord>());
                int disposed = 0;
                channelLease.Setup(l => l.DisposeAsync()).Callback(() =>
                {
                    Assert.Equal(0, Interlocked.Exchange(ref disposed, 1));
                    Interlocked.Increment(ref directoryClosed);
                }).Returns(ValueTask.CompletedTask);
                return ValueTask.FromResult(channelLease.Object);
            });

        await using var host = new GoodShepherd2TestHost(services =>
        {
            // T00 仍由實際 Host 驗簽，教會目錄只讀取這個空的合成來源。
            services.RemoveAll<ILinePushGateway>();
            services.AddSingleton(channelSource.Object);
            services.AddSingleton(manager.Object);
            services.AddSingleton(access.Object);
            services.AddSingleton(roster.Object);
            services.AddSingleton(store.Object);
            services.AddSingleton(provisioning.Object);
            services.AddSingleton(menus.Object);
            services.AddSingleton<IPlatformApplicationPush>(push);
            services.AddSingleton(CreateDeduplicator());
        }, new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organization.ToString("D"),
            ["LineChannels:TokenKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
            ["ThreeProducts:Line:T00:ChannelId"] = T00,
            ["ThreeProducts:Line:T00:ChannelSecret"] = ChannelSecret,
            ["ThreeProducts:Line:T00:ChannelAccessToken"] = "synthetic-approval-access",
            ["ThreeProducts:Line:SpeechMessageLogin:LiffId"] = "synthetic-speechmessage-liff-id",
            [VerificationHosting.PlatformAccountKey] = platform.ToString("D"),
            [VerificationHosting.SigningKey] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        });
        await host.InitializeAsync();
        string approve = $"ap={approvalId:N}&t={token}&d=approve";
        await SendAsync(host, "invalid-f9-token", approve.Replace(token, new string('2', 64), StringComparison.Ordinal));
        access.VerifyNoOtherCalls();
        await SendAsync(host, "incomplete-checklist", approve);
        allowed = false;
        await SendAsync(host, "revoked-f9-operator", approve);
        sdk.Verify(s => s.Execute(It.IsAny<UpdateRequest>()), Times.Never);
        store.Verify(s => s.TryUpdateReviewAsync(It.IsAny<ReviewMutation>(), It.IsAny<CancellationToken>()), Times.Never);
        provisioning.VerifyNoOtherCalls();
        allowed = true;
        current = CreateApplication(new VerificationChecklist(true, true, true), "2", current.Id);
        supplementAfterRead = true;
        await SendAsync(host, "stale-f9-after-preflight", approve);
        Assert.False(supplementAfterRead);
        Assert.Contains(("申請內容已更新，請看最新卡片。", "wh-stale-f9-after-preflight"), push.Deliveries);
        caseRow["new_reviewversion"] = 2;
        current = CreateApplication(new VerificationChecklist(true, true, true), "2", current.Id);
        supplementAfterRead = true;
        revokeWhenSupplement = true;
        await SendAsync(host, "stale-f9-after-revocation", approve);
        Assert.False(supplementAfterRead);
        Assert.DoesNotContain(push.Deliveries, delivery => delivery.EventKey == "wh-stale-f9-after-revocation");
        sdk.Verify(s => s.Execute(It.IsAny<UpdateRequest>()), Times.Never);
        store.Verify(s => s.TryUpdateReviewAsync(It.IsAny<ReviewMutation>(), It.IsAny<CancellationToken>()), Times.Never);
        provisioning.VerifyNoOtherCalls();

        allowed = true;
        caseRow["new_reviewversion"] = 2;
        current = CreateApplication(new VerificationChecklist(true, true, true), "2", current.Id);
        await SendAsync(host, "valid-f9-approval", approve);
        await SendAsync(host, "valid-f9-approval", approve);

        Assert.Equal(ApplicationStatus.Approved, current.Status);
        sdk.Verify(s => s.Execute(It.IsAny<UpdateRequest>()), Times.Once);
        store.Verify(s => s.TryUpdateReviewAsync(It.IsAny<ReviewMutation>(), It.IsAny<CancellationToken>()), Times.Once);
        provisioning.Verify(p => p.EnsureTenantAsync(It.IsAny<TenantApplication>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Collection(push.Deliveries,
            delivery => Assert.Equal(("請完成三項核驗後再核准。", "wh-incomplete-checklist"), delivery),
            delivery => Assert.Equal(("申請內容已更新，請看最新卡片。", "wh-stale-f9-after-preflight"), delivery),
            delivery =>
            {
                Assert.EndsWith($"https://liff.line.me/synthetic-speechmessage-liff-id/activate/?applicationId={caseRow.Id:D}",
                    delivery.Text, StringComparison.Ordinal);
                Assert.Equal($"onboarding-approved:{caseRow.Id:N}:2", delivery.EventKey);
            },
            delivery => Assert.Equal(("此審核已有決定。", "wh-valid-f9-approval"), delivery));
        var queue = Assert.IsType<BoundedWebhookEventQueue>(host.Queue);
        await host.DisposeAsync();
        Assert.True(host.HostStopped);
        Assert.True(host.PortReleased);
        Assert.Equal(0, queue.GetSnapshot().Workers);
        Assert.Equal(borrowed, returned);
        Assert.True(directoryOpened > 0);
        Assert.Equal(directoryOpened, directoryClosed);
    }

    /// <summary>僅接收當案、當頻道及當審核者的合成推播，不持有 HTTP 傳輸或其他主機資料。</summary>
    private sealed class RecordingApprovalPush(Guid expectedPlatform, Guid expectedApplication, Action verifyMenu) : IPlatformApplicationPush
    {
        /// <summary>本案例的有限回覆及已驗事件鍵，於 queue 排空後讀取。</summary>
        public List<(string Text, string EventKey)> Deliveries { get; } = [];

        /// <summary>斷言目的與正式案件相符，只記錄當次合成回覆並傳遞呼叫端取消。</summary>
        public Task<bool> SendAsync(Guid platformId, string channelId, Guid applicationId, string recipientId, string text,
            string operationKey, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(expectedPlatform, platformId);
            Assert.Equal(T00, channelId);
            Assert.Equal(expectedApplication, applicationId);
            Assert.Equal(OperatorLineId, recipientId);
            if (operationKey.StartsWith(ReviewApprovalFollowUp.OperationPrefix, StringComparison.Ordinal)) verifyMenu();
            Deliveries.Add((text, operationKey));
            return Task.FromResult(true);
        }
    }

    /// <summary>建立 SDK 讀回才會提供的已發布 CAS 與四欄鍵，經與共用 F9 測試相同的受限 setter 模擬資料。</summary>
    private static EntityMetadata CreateApprovalMetadata()
    {
        var metadata = new EntityMetadata { LogicalName = "new_approval", OwnershipType = OwnershipTypes.UserOwned };
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_approval_event",
            KeyAttributes = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
        return metadata;
    }

    /// <summary>每個 Host 各自只保留這次測試的有限事件集，模擬同 Channel 事件重送的入隊拒絕。</summary>
    private static IWebhookEventDeduplicator CreateDeduplicator()
    {
        var deduplicator = new Mock<IWebhookEventDeduplicator>(MockBehavior.Strict);
        var accepted = new ConcurrentDictionary<(string Channel, string EventId), byte>();
        deduplicator.Setup(d => d.TryRegisterAsync(It.IsAny<WebhookEnvelope>(), It.IsAny<CancellationToken>()))
            .Returns((WebhookEnvelope envelope, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (!accepted.TryAdd((envelope.ChannelId, envelope.WebhookEventId), 0))
                    return ValueTask.FromResult<IWebhookEventRegistration?>(null);

                var registration = new Mock<IWebhookEventRegistration>(MockBehavior.Strict);
                registration.Setup(r => r.CommitAsync(It.IsAny<CancellationToken>())).Returns(ValueTask.CompletedTask);
                registration.Setup(r => r.DisposeAsync()).Returns(ValueTask.CompletedTask);
                return ValueTask.FromResult<IWebhookEventRegistration?>(registration.Object);
            });
        return deduplicator.Object;
    }

    /// <summary>送出單筆有 LINE HMAC 的合成 Webhook，等待原生 queue 處理完畢後才安排下一筆。</summary>
    private static async Task SendAsync(GoodShepherd2TestHost host, string eventId, string data)
    {
        var envelope = CreateEnvelope(T00, eventId, data);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new { events = new[] { envelope.Event } });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhook/speechmessage") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("X-Line-Signature",
            Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(ChannelSecret), body)));
        using var response = await host.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var queue = Assert.IsType<BoundedWebhookEventQueue>(host.Queue);
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            var snapshot = queue.GetSnapshot();
            if (snapshot.Retained == 0 && snapshot.Buffered == 0 && snapshot.Active == 0 &&
                snapshot.Handoffs == 0 && snapshot.Scopes == 0) return;
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }
        throw new TimeoutException("Verification webhook queue did not return to baseline.");
    }

    /// <summary>建立合成事件並立即處置 JSON 文件，dispatcher 只收到 detached 快照。</summary>
    private static WebhookEnvelope CreateEnvelope(string channel, string eventId, string data)
    {
        using var body = JsonSerializer.SerializeToDocument(new
        {
            webhookEventId = eventId,
            type = "postback",
            replyToken = "synthetic-" + eventId,
            source = new { type = "user", userId = OperatorLineId },
            postback = new { data }
        });
        return new WebhookEnvelope(channel, body.RootElement);
    }

    /// <summary>從實際發出的 JSON 讀第一個按鈕，並核對回覆 token 屬於這一筆事件。</summary>
    private static string ReadFirstAction(string payload, string eventId)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        Assert.Equal("synthetic-" + eventId, root.GetProperty("replyToken").GetString());
        var message = Assert.Single(root.GetProperty("messages").EnumerateArray());
        Assert.Equal("flex", message.GetProperty("type").GetString());
        var buttons = message.GetProperty("contents").GetProperty("footer").GetProperty("contents");
        Assert.Equal(3, buttons.GetArrayLength());
        return buttons[0].GetProperty("action").GetProperty("data").GetString()!;
    }

    /// <summary>用 Host 專屬的假 HTTP handler 代替外部 LINE。只保留本案例的合成回覆至斷言完成，handler 由 HttpClientFactory 管理。</summary>
    private sealed class RecordingReplyTransport(List<string> replies) : HttpMessageHandler
    {
        /// <summary>收錄 LINE Reply 的實際請求，其他目的地或方法一律使測試失敗。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.line.me/v2/bot/message/reply", request.RequestUri?.AbsoluteUri);
            Assert.Equal("synthetic-verification-access", request.Headers.Authorization?.Parameter);
            replies.Add(await request.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    /// <summary>建立合成開通案，同案更新保留正式識別；只有模擬補件才指定新的內容版本。</summary>
    private static TenantApplication CreateApplication(VerificationChecklist checklist, string version, Guid? id = null, int reviewVersion = 2)
    {
        const string number = "GS-2026-0001";
        const string taxId = "12345678";
        const ApplicationStatus status = ApplicationStatus.UnderReview;
        return new TenantApplication(id ?? Guid.NewGuid(), Product, Guid.NewGuid(), number,
            "合成教會", null, null, taxId, null, "合成申請人", "0900000000", null, OperatorLineId,
            status, checklist, new ApplicationConsent("v1", DateTime.UnixEpoch),
            OpenGuard.Create(status, number, taxId, null), version, reviewVersion: reviewVersion);
    }
}
