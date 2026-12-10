/*
檔案整體說明
目的與定位：驗證 G1-7 代理註冊邀請會沿一般人工審核流程建立待審案件。
主要功能與流程：以合成 ProxyRegistration 回執及同教會候選來源提交姓名電話，注入缺少 OperationId、空白或超長原 Webhook event id，斷言在候選查詢前拒絕；並檢查同一邀請重送沿用伺服器作業鍵、
不同正式邀請彼此隔離，資料進入待審儲存且唯一候選仍不自動綁定；其他用途、指定 Contact 或空範圍拒絕。
使用邊界與維護：替身只保存當案呼叫值供斷言，不連接 D365、LINE 或 F9。測試等待每個非同步呼叫結束，
沒有背景工作及外部資源。決定性斷言是只有已兌換的 ProxyRegistration 可進候選與 SavePending，
而回傳值必須是儲存 owner 的正式審核 ID。拒絕案例斷言候選讀取及待審保存計數皆為零。
*/
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Registration;

/// <summary>代理註冊只把已兌換邀請交給既有待審流程，不提供自動綁定捷徑。</summary>
public sealed class ProxyRegistrationServiceTests
{
    private const string UserId = "U0123456789abcdef0123456789abcdef";

    /// <summary>唯一候選仍寫入同一審核流程，重送相同邀請產生相同伺服器作業。</summary>
    [Fact]
    public async Task Submit_ProxyInvite_UsesStablePendingReviewOperation()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var contactId = Guid.NewGuid();
        var store = new Store(scope, contactId);
        var service = new ProxyRegistrationService(new RegistrationService(store));
        var redemption = new InviteRedemption(Guid.NewGuid(), scope, InvitePurpose.ProxyRegistration, UserId, null)
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "evt-proxy-registration"
        };

        var first = await service.SubmitAsync(redemption, " 王小明 ", "0912-345-678", default);
        var retry = await service.SubmitAsync(redemption, "王小明", "0912345678", default);

        Assert.Equal(store.ReviewId, first);
        Assert.Equal(first, retry);
        Assert.Equal(2, store.ReadCount);
        Assert.Equal(2, store.SaveCount);
        Assert.Equal(scope.ChurchId, store.LastCandidates[0].ChurchId);
        Assert.Equal(new[] { contactId }, store.LastSubmission!.CandidateContactIds);
        Assert.Equal("王小明", store.LastSubmission.Name);
        Assert.Equal("0912345678", store.LastSubmission.Phone);
        Assert.Equal(store.FirstOperationId, store.LastSubmission.OperationId);
    }

    /// <summary>同範圍、同主體但不同正式邀請仍代表不同業務意圖，不可合併至同一待審作業鍵。</summary>
    [Fact]
    public async Task Submit_DistinctInvitations_UsesDistinctRegistrationOperations()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var store = new Store(scope, Guid.NewGuid());
        var service = new ProxyRegistrationService(new RegistrationService(store));
        var firstInvite = new InviteRedemption(Guid.NewGuid(), scope, InvitePurpose.ProxyRegistration, UserId, null)
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "evt-proxy-first"
        };
        var secondInvite = new InviteRedemption(Guid.NewGuid(), scope, InvitePurpose.ProxyRegistration, UserId, null)
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "evt-proxy-second"
        };

        await service.SubmitAsync(firstInvite, "王小明", "0912345678", default);
        await service.SubmitAsync(secondInvite, "王小明", "0912345678", default);

        Assert.Equal(2, store.OperationIds.Count);
        Assert.NotEqual(store.OperationIds[0], store.OperationIds[1]);
        Assert.All(store.Submissions, submission =>
        {
            Assert.Equal(scope, submission.Scope);
            Assert.Equal(UserId, submission.LineUserId);
            Assert.Equal(new[] { store.ContactId }, submission.CandidateContactIds);
        });
    }

    /// <summary>拒絕其他用途、預先指定 Contact、缺失 scope／OperationId、無效原事件 id 及取消，且不讀取會友候選。</summary>
    [Fact]
    public async Task Submit_InvalidRedemptionOrCancellation_DoesNotQueryCandidates()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var store = new Store(scope, Guid.NewGuid());
        var service = new ProxyRegistrationService(new RegistrationService(store));
        var inviteId = Guid.NewGuid();

        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(
            new InviteRedemption(inviteId, scope, InvitePurpose.MemberBinding, UserId, Guid.NewGuid()),
            "王小明", "0912345678", default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(
            new InviteRedemption(inviteId, scope, InvitePurpose.ProxyRegistration, UserId, Guid.NewGuid()),
            "王小明", "0912345678", default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(
            new InviteRedemption(inviteId, default, InvitePurpose.ProxyRegistration, UserId, null),
            "王小明", "0912345678", default));

        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(
            new InviteRedemption(inviteId, scope, InvitePurpose.ProxyRegistration, UserId, null)
            {
                SourceWebhookEventId = "evt-proxy-missing-operation"
            },
            "王小明", "0912345678", default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(
            new InviteRedemption(inviteId, scope, InvitePurpose.ProxyRegistration, UserId, null)
            {
                OperationId = Guid.NewGuid(),
                SourceWebhookEventId = " "
            },
            "王小明", "0912345678", default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(
            new InviteRedemption(inviteId, scope, InvitePurpose.ProxyRegistration, UserId, null)
            {
                OperationId = Guid.NewGuid(),
                SourceWebhookEventId = new string('e', 129)
            },
            "王小明", "0912345678", default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SubmitAsync(
            new InviteRedemption(inviteId, scope, InvitePurpose.ProxyRegistration, UserId, null),
            "王小明", "0912345678", cancelled.Token));
        Assert.Equal(0, store.ReadCount);
        Assert.Equal(0, store.SaveCount);
    }

    /// <summary>每案限定教會的替身，回傳固定 Contact 候選並記錄候選與待審送出次數。</summary>
    private sealed class Store(InviteScope scope, Guid contactId) : IRegistrationReviewStore
    {
        /// <summary>測試使用的正式審核識別。</summary>
        internal Guid ReviewId { get; } = Guid.NewGuid();
        /// <summary>實際查詢次數。</summary>
        internal int ReadCount { get; private set; }
        /// <summary>實際待審送出次數。</summary>
        internal int SaveCount { get; private set; }
        /// <summary>首次送審的伺服器作業識別。</summary>
        internal Guid FirstOperationId { get; private set; }
        /// <summary>逐次觀察伺服器作業鍵，供邀請間隔離斷言使用。</summary>
        internal List<Guid> OperationIds { get; } = [];
        /// <summary>單次替身 owner 保存的送審命令快照。</summary>
        internal List<PendingRegistration> Submissions { get; } = [];
        /// <summary>本案唯一正式 Contact 候選。</summary>
        internal Guid ContactId => contactId;
        /// <summary>最新收到的完整候選批次。</summary>
        internal RegistrationCandidate[] LastCandidates { get; private set; } = Array.Empty<RegistrationCandidate>();
        /// <summary>最新的待審命令。</summary>
        internal PendingRegistration? LastSubmission { get; private set; }

        /// <summary>僅回傳此教會唯一合成候選，資料不外逸於測試 fixture。</summary>
        public Task<RegistrationCandidateBatch> ReadCandidatesAsync(InviteScope requestedScope, string name,
            string phone, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(scope, requestedScope);
            ReadCount++;
            LastCandidates = [new RegistrationCandidate(scope.ChurchId, contactId, name, phone)];
            return Task.FromResult(new RegistrationCandidateBatch(LastCandidates, false));
        }

        /// <summary>記錄送審命令並沿相同作業識別回傳正式審核主鍵。</summary>
        public Task<RegistrationReviewReceipt> SavePendingAsync(PendingRegistration review,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SaveCount++;
            if (FirstOperationId == Guid.Empty)
                FirstOperationId = review.OperationId;
            OperationIds.Add(review.OperationId);
            Submissions.Add(review);
            LastSubmission = review;
            return Task.FromResult(new RegistrationReviewReceipt(review.Scope, review.OperationId, ReviewId));
        }
    }
}
