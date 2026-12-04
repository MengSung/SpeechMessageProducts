/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 G1-1 申請服務、不可變案件模型及 store 原子 create-if-absent 契約，
 * 特別保護 consent、已驗證 LIFF sub、明確輸入驗證例外、correlation 冪等、open guard 併發唯一性與案件隱私。
 *
 * 主要流程：每個測試建立獨立時鐘、識別碼／案件號產生器與 fake store，透過 ApplyService
 * 的公開入口送件。並行測試先擷取兩筆 open-guard 查詢的空快照，再讓 fake 的原子替代鍵操作
 * 決定唯一勝者，並比對落敗者收到的末四碼與勝出的正式案件。Fake 模擬資料庫原子結果，不代表連線
 * 或讀回真實 Dataverse。
 *
 * 使用邊界與維護：所有服務、store、候選資料及 barrier 僅屬單一測試案例，測試不使用
 * static mutable state，不建立外部連線、timer 或背景工作。若新增會等待的測試依賴，必須
 * 讓測試 owner 在取消或 finally 中完成與排空；不得把 process lock 當正式資料庫唯一性。
 */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Onboarding;

/// <summary>測試 G1-1 的持久化邊界、跨申請人隔離及可重試送件行為。</summary>
public sealed class ApplyServiceTests
{
    private static readonly DateTime ConsentTime = new(2026, 12, 4, 3, 0, 0, DateTimeKind.Utc);
    private static readonly Guid CorrelationId = Guid.Parse("11111111-1111-4111-8111-111111111111");

    /// <summary>未勾選個資同意時拒絕送件，且不讀取或寫入 store。</summary>
    [Fact]
    public async Task Apply_WithoutConsent_RejectsBeforeStoreAccess()
    {
        var store = new AtomicMemoryTenantApplicationStore();
        var service = CreateService(store);

        await Assert.ThrowsAsync<ApplicationValidationException>(() => service.ApplyAsync(
            "U_verified", CorrelationId, CreateSubmission(consentAccepted: false), CancellationToken.None));

        Assert.Empty(store.Applications);
        Assert.Equal(0, store.ReadCount);
    }

    /// <summary>只將服務端認定的欄位／同意錯誤分類為 ApplicationValidationException。</summary>
    [Fact]
    public async Task Apply_InvalidSubmission_ThrowsExplicitValidationException()
    {
        var store = new AtomicMemoryTenantApplicationStore();
        var service = CreateService(store);
        await Assert.ThrowsAsync<ApplicationValidationException>(() => service.ApplyAsync(
            "U_verified", CorrelationId, new ApplicationSubmission(
                "示範教會", "台北市中正區測試路 1 號", 0, "12345678", null,
                "聯絡人", "0912345678", "contact@example.invalid", true), CancellationToken.None));

        Assert.Equal(0, store.ReadCount);
        Assert.Empty(store.Applications);
    }

    /// <summary>案件申請人取自呼叫端已驗證 LIFF sub，核驗清單空白且 consent 由伺服器記時。</summary>
    [Fact]
    public async Task Apply_UsesVerifiedSub_AndCreatesDetachedImmutableApplication()
    {
        var store = new AtomicMemoryTenantApplicationStore();
        var service = CreateService(store);

        var result = await service.ApplyAsync("U_verified", CorrelationId, CreateSubmission(), CancellationToken.None);

        var application = Assert.Single(store.Applications);
        Assert.Equal("U_verified", application.ApplicantLineUserId);
        Assert.Equal("示範教會", application.OrganizationName);
        Assert.Equal("台北市中正區測試路 1 號", application.OrganizationAddress);
        Assert.Equal(120, application.EstimatedMemberCount);
        Assert.Equal("v1", application.Consent.Version);
        Assert.Equal(ConsentTime, application.Consent.AcceptedOnUtc);
        Assert.Equal(ApplicationStatus.Submitted, application.Status);
        Assert.False(application.VerificationChecklist.IsComplete);
        Assert.All(application.VerificationChecklist.Items, Assert.False);
        Assert.Equal(CorrelationId, application.CorrelationId);
        Assert.Equal(ApplyOutcome.Created, result.Outcome);
    }

    /// <summary>同一已驗證申請人用相同 server-issued correlation 重送時取得原案件且不新增資料列。</summary>
    [Fact]
    public async Task Apply_ResubmitSameCorrelation_ReturnsSameCaseIdempotently()
    {
        var store = new AtomicMemoryTenantApplicationStore();
        var service = CreateService(store);

        var first = await service.ApplyAsync("U_verified", CorrelationId, CreateSubmission(), CancellationToken.None);
        var retry = await service.ApplyAsync("U_verified", CorrelationId,
            CreateSubmission("另一個重送名稱"), CancellationToken.None);

        Assert.Equal(ApplyOutcome.Created, first.Outcome);
        Assert.Equal(ApplyOutcome.AlreadySubmitted, retry.Outcome);
        Assert.Equal(first.CaseNumber, retry.CaseNumber);
        Assert.Single(store.Applications);
        Assert.Equal("示範教會", Assert.Single(store.Applications).OrganizationName);
    }

    /// <summary>被竊用或錯配的 correlation 不可讓其他 LIFF 身分讀取原申請人的案件號。</summary>
    [Fact]
    public async Task Apply_CorrelationOwnedByAnotherApplicant_ReturnsNoCaseDetails()
    {
        var store = new AtomicMemoryTenantApplicationStore();
        var service = CreateService(store);

        await service.ApplyAsync("U_owner", CorrelationId, CreateSubmission(), CancellationToken.None);
        var result = await service.ApplyAsync("U_other", CorrelationId, CreateSubmission("其他教會"),
            CancellationToken.None);

        Assert.Equal(ApplyOutcome.CorrelationConflict, result.Outcome);
        Assert.Null(result.CaseNumber);
        Assert.Null(result.MaskedCaseSuffix);
        Assert.Single(store.Applications);
    }

    /// <summary>existing 查詢在 token 不屬於目前 sub 時，與查無資料同樣不提供案件內容。</summary>
    [Fact]
    public async Task FindExisting_OtherApplicantCorrelation_IsIndistinguishableFromMissing()
    {
        var store = new AtomicMemoryTenantApplicationStore();
        var service = CreateService(store);
        await service.ApplyAsync("U_owner", CorrelationId, CreateSubmission(), CancellationToken.None);

        var otherApplicant = await service.FindExistingAsync("U_other", CorrelationId, CancellationToken.None);
        var missing = await service.FindExistingAsync("U_other",
            Guid.Parse("33333333-3333-4333-8333-333333333333"), CancellationToken.None);

        Assert.Equal(ApplyOutcome.NoExistingApplication, otherApplicant.Outcome);
        Assert.Equal(otherApplicant.Outcome, missing.Outcome);
        Assert.Null(otherApplicant.CaseNumber);
        Assert.Null(otherApplicant.MaskedCaseSuffix);
        Assert.Null(missing.CaseNumber);
    }

    /// <summary>不同 correlation 的同識別碼申請只回案件末四碼，不暴露既有申請內容。</summary>
    [Fact]
    public async Task ApplyForm_DuplicateTaxId_ShowsExistingCase()
    {
        var store = new AtomicMemoryTenantApplicationStore();
        var service = CreateService(store);

        await service.ApplyAsync("U_first", CorrelationId, CreateSubmission(), CancellationToken.None);
        var duplicate = await service.ApplyAsync("U_second",
            Guid.Parse("22222222-2222-4222-8222-222222222222"), CreateSubmission("他人教會"),
            CancellationToken.None);

        Assert.Equal(ApplyOutcome.ExistingOpenApplication, duplicate.Outcome);
        Assert.Equal("0001", duplicate.MaskedCaseSuffix);
        Assert.Null(duplicate.CaseNumber);
        Assert.DoesNotContain("示範教會", duplicate.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("U_first", duplicate.ToString(), StringComparison.Ordinal);
        Assert.Single(store.Applications);
    }

    /// <summary>兩個查詢都看到空集合時，store 的資料庫唯一鍵結果仍只能建立一筆 open application。</summary>
    [Fact]
    public async Task Apply_ConcurrentSameTaxId_AtomicAlternateKeyAllowsOneOpenCase()
    {
        var store = new AtomicMemoryTenantApplicationStore(waitForConcurrentGuardReads: true);
        var service = CreateService(store);
        var secondCorrelation = Guid.Parse("22222222-2222-4222-8222-222222222222");

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var firstTask = service.ApplyAsync("U_first", CorrelationId, CreateSubmission(), deadline.Token);
        var secondTask = service.ApplyAsync("U_second", secondCorrelation, CreateSubmission("第二教會"),
            deadline.Token);
        var results = await Task.WhenAll(firstTask, secondTask);

        var stored = Assert.Single(store.Applications);
        var created = Assert.Single(results, result => result.Outcome == ApplyOutcome.Created);
        var conflict = Assert.Single(results, result => result.Outcome == ApplyOutcome.ExistingOpenApplication);
        Assert.Equal(2, store.CreateAttempts);
        Assert.Equal(stored.CaseNumber, created.CaseNumber);
        Assert.Equal(stored.CaseNumber.Substring(stored.CaseNumber.Length - 4), conflict.MaskedCaseSuffix);
        Assert.Null(conflict.CaseNumber);
    }

    /// <summary>OpenGuard 對未結案使用統編或立案字號，結案後改用案件編號。</summary>
    [Fact]
    public void OpenGuard_UsesIdentifierForOpenAndCaseNumberForClosedApplications()
    {
        var openTax = OpenGuard.Create(ApplicationStatus.Submitted, "GS-2026-0001", "12345678", "R-123");
        var openRegistration = OpenGuard.Create(ApplicationStatus.UnderReview, "GS-2026-0002", null, "R-123");
        var closed = OpenGuard.Create(ApplicationStatus.Rejected, "GS-2026-0001", "12345678", "R-123");

        Assert.Equal("taxid:12345678", openTax.Value);
        Assert.Equal("registration:R-123", openRegistration.Value);
        Assert.Equal("case:GS-2026-0001", closed.Value);
        Assert.NotEqual(openTax, closed);
    }

    /// <summary>取消在任何 store 操作之前生效，不留下查詢或寫入工作。</summary>
    [Fact]
    public async Task Apply_CancelledBeforeStart_DoesNotTouchStore()
    {
        var store = new AtomicMemoryTenantApplicationStore();
        var service = CreateService(store);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ApplyAsync(
            "U_verified", CorrelationId, CreateSubmission(), cancellation.Token));

        Assert.Equal(0, store.ReadCount);
        Assert.Empty(store.Applications);
    }

    /// <summary>兩個產品可使用相同 correlation 與申請識別碼，唯一鍵範圍必須包含 product。</summary>
    [Fact]
    public async Task Apply_SameKeysInDifferentProducts_AreIsolated()
    {
        var store = new AtomicMemoryTenantApplicationStore();
        var firstProduct = CreateService(store, "good-shepherd");
        var secondProduct = CreateService(store, "other-product");

        var first = await firstProduct.ApplyAsync("U_first", CorrelationId, CreateSubmission(), CancellationToken.None);
        var second = await secondProduct.ApplyAsync("U_second", CorrelationId, CreateSubmission(), CancellationToken.None);

        Assert.Equal(ApplyOutcome.Created, first.Outcome);
        Assert.Equal(ApplyOutcome.Created, second.Outcome);
        Assert.Collection(store.Applications,
            application => Assert.Equal("good-shepherd", application.Product),
            application => Assert.Equal("other-product", application.Product));
    }

    /// <summary>建立每個案例獨有的服務與純值依賴，不共享 request 或持久化狀態。</summary>
    private static ApplyService CreateService(AtomicMemoryTenantApplicationStore store,
        string product = "good-shepherd") => new(
        store,
        new FixedClock(ConsentTime),
        new FixedCorrelationIdGenerator(CorrelationId),
        new FixedCaseNumberGenerator(),
        product,
        "v1");

    /// <summary>建立包含兩個新必填欄位的合成申請輸入。</summary>
    private static ApplicationSubmission CreateSubmission(bool consentAccepted = true) =>
        CreateSubmission("示範教會", consentAccepted);

    /// <summary>以指定名稱建立最小申請輸入，測試重送不會改寫既有候選。</summary>
    private static ApplicationSubmission CreateSubmission(string organizationName, bool consentAccepted = true) => new(
        organizationName,
        "台北市中正區測試路 1 號",
        120,
        "12345678",
        null,
        "聯絡人",
        "0912345678",
        "contact@example.invalid",
        consentAccepted);

    /// <summary>固定 UTC 測試時鐘；不建立 timer 或跨案例狀態。</summary>
    private sealed class FixedClock : IOnboardingClock
    {
        /// <summary>建立本案例使用的固定 UTC 時刻。</summary>
        public FixedClock(DateTime utcNow) => UtcNow = utcNow;
        /// <summary>本案例唯讀的 UTC 時鐘值。</summary>
        public DateTime UtcNow { get; }
    }

    /// <summary>固定 correlation 產生器，用來重現同一送件的 retry 鍵。</summary>
    private sealed class FixedCorrelationIdGenerator : ICorrelationIdGenerator
    {
        private readonly Guid value;
        /// <summary>保存本案例設定的純值鍵，不持有申請人或操作狀態。</summary>
        public FixedCorrelationIdGenerator(Guid value) => this.value = value;
        /// <summary>回傳固定鍵以確定性驗證送件重試。</summary>
        public Guid Create() => value;
    }

    /// <summary>每個測試服務各自擁有的案件號產生器，序號僅供合成資料辨識。</summary>
    private sealed class FixedCaseNumberGenerator : ICaseNumberGenerator
    {
        private int sequence;
        /// <summary>以 invariant 年份及原子序號組成測試案件號。</summary>
        public string Create(DateTime utcNow) => "GS-" + utcNow.Year.ToString(CultureInfo.InvariantCulture) + "-" +
            Interlocked.Increment(ref sequence).ToString("D4", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 模擬具資料庫 alternate keys 的原子建立。可選 barrier 確保兩個操作先讀到不存在，再在
    /// CreateIfAbsentAsync 內以單一原子區段裁定勝者；這個鎖只屬 fake 模擬資料庫 atomic write，
    /// 不表示正式 store 可以用 process lock 取代 Dataverse 唯一鍵。每次測試結束即由 GC 回收，
    /// 沒有外部 handle、背景 task 或持續性資料 owner。
    /// </summary>
    private sealed class AtomicMemoryTenantApplicationStore : ITenantApplicationStore
    {
        private readonly object writeGate = new();
        private readonly TaskCompletionSource<bool>? guardReadsCompleted;
        private int guardReadCount;
        private int readCount;
        private int createAttempts;

        /// <summary>建立空 store；並行案例才建立等待兩個查詢完成的單次 barrier。</summary>
        public AtomicMemoryTenantApplicationStore(bool waitForConcurrentGuardReads = false)
        {
            if (waitForConcurrentGuardReads)
                guardReadsCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>僅保存本案例新增的不可變列，供同步測試斷言使用。</summary>
        public List<TenantApplication> Applications { get; } = new();
        /// <summary>本案例讀取呼叫數，用以斷言拒絕及取消路徑未讀取資料。</summary>
        public int ReadCount => Volatile.Read(ref readCount);
        /// <summary>記錄原子建立呼叫數，供並行案例確認兩筆皆抵達替代鍵守門。</summary>
        public int CreateAttempts => Volatile.Read(ref createAttempts);

        /// <summary>依產品與 correlation 精確讀取；每次操作先檢查 caller cancellation。</summary>
        public Task<TenantApplication?> FindByCorrelationIdAsync(string product, Guid correlationId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref readCount);
            lock (writeGate)
                return Task.FromResult<TenantApplication?>(Applications.FirstOrDefault(application => application.Product == product &&
                    application.CorrelationId == correlationId));
        }

        /// <summary>依產品與 guard 讀取；並行案例用 barrier 保證查詢都先看到空集合。</summary>
        public async Task<TenantApplication?> FindOpenByGuardAsync(string product, OpenGuard openGuard,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref readCount);
            TenantApplication? snapshot;
            lock (writeGate)
                snapshot = Applications.FirstOrDefault(application => application.Product == product &&
                    application.OpenGuard.Equals(openGuard));
            if (guardReadsCompleted is not null)
            {
                using var cancellation = cancellationToken.Register(() => guardReadsCompleted.TrySetCanceled());
                if (Interlocked.Increment(ref guardReadCount) == 2)
                    guardReadsCompleted.TrySetResult(true);
                await guardReadsCompleted.Task.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            return snapshot;
        }

        /// <summary>原子比對兩個替代鍵後新增或回傳明確衝突類型，模擬資料庫 create-if-absent。</summary>
        public Task<ApplicationStoreCreateResult> CreateIfAbsentAsync(TenantApplication application,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref createAttempts);
            lock (writeGate)
            {
                var correlationConflict = Applications.FirstOrDefault(existing => existing.Product == application.Product &&
                    existing.CorrelationId == application.CorrelationId);
                if (correlationConflict is not null)
                    return Task.FromResult(ApplicationStoreCreateResult.CorrelationConflict(correlationConflict));

                var openGuardConflict = Applications.FirstOrDefault(existing => existing.Product == application.Product &&
                    existing.OpenGuard.Equals(application.OpenGuard));
                if (openGuardConflict is not null)
                    return Task.FromResult(ApplicationStoreCreateResult.OpenGuardConflict(openGuardConflict));

                Applications.Add(application);
                return Task.FromResult(ApplicationStoreCreateResult.Created(application));
            }
        }
    }
}
