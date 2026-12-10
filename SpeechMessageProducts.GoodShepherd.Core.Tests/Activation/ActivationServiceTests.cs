/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-3 啟用意圖付款結果判定及同一商戶訂單的重送保護。
 * 主要功能與流程：透過真實 ActivationService 和測試主機個別持有的原子儲存及付款替身，注入未知或明確供應商結果。
 * 使用邊界與維護：所有訂單與識別皆為合成資料，每案持有自己的服務及替身，不連線 D365、LINE、SQL 或金流。恢復案例只讓前後兩個服務實例共用本案的替身資料列，模擬持久儲存。
 * 失敗與驗證：斷言未知只查原單，成功必須有明示相符幣別，已驗明確拒絕及取消即使沒有幣別也能安全終止，並行請求不重複提交。以可釋放的停點安排同單查詢或回呼競爭，驗證已保存的終態優先，且查單或已驗成功回呼都能接續較新的未知版本。恢復與回呼重送須保留原方式及報價。所有工作均等待完成。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Activation;

/// <summary>以各案例獨有的依賴邊界檢驗付款意圖與同訂單查詢。</summary>
public sealed class ActivationServiceTests
{
    /// <summary>C-039 的非整數、越界或無效幣別均在建立意圖前遭拒，銀行無建立或查詢呼叫。</summary>
    [Theory]
    [InlineData("0", "TWD")]
    [InlineData("1.001", "TWD")]
    [InlineData("1999999.99", "TWD")]
    [InlineData("2000001", "TWD")]
    [InlineData("2147483648", "TWD")]
    [InlineData("1", "USD")]
    public async Task Create_InvalidTwdAmountOrCurrency_DoesNotReserveOrCallBank(string value, string currency)
    {
        var store = new IntentFake();
        var gateway = new PaymentFake();
        var service = new ActivationService(store, gateway);
        var tenant = Guid.NewGuid();

        await Assert.ThrowsAsync<ArgumentException>(() => service.ProcessAsync(tenant,
            decimal.Parse(value, CultureInfo.InvariantCulture), currency, CancellationToken.None));
        Assert.Null(await store.FindByTenantAsync(tenant, CancellationToken.None));
        Assert.Empty(gateway.Created);
        Assert.Empty(gateway.Queried);
    }

    /// <summary>傳輸中斷後維持未知，所有後續操作查相同訂單且建立只發出一次。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Callback_Unknown_QueriesSameOrderFirst(bool invalidResponse)
    {
        var fake = new PaymentFake
        {
            Create = _ => throw (invalidResponse
                ? new JsonException("Synthetic malformed response.")
                : new HttpRequestException("Synthetic transport failure."))
        };
        var store = new IntentFake();
        var service = new ActivationService(store, fake);
        Guid tenant = Guid.NewGuid();
        Assert.Equal(ActivationPaymentStatus.Unknown, await service.ProcessAsync(tenant, 1m, "TWD", CancellationToken.None));
        Assert.Equal(ActivationPaymentStatus.Unknown, await service.ProcessAsync(tenant, 1m, "TWD", CancellationToken.None));
        string order = Assert.Single(fake.Created);
        Assert.Collection(fake.Queried, first => Assert.Equal(order, first), next => Assert.Equal(order, next));
    }

    /// <summary>獨立查詢在沒有意圖時不送單，在首次建單未確認後只查原號與原方式，並交付已保存的成功意圖。</summary>
    [Fact]
    public async Task CheckExisting_UsesSavedOrderAndNeverCreates()
    {
        var store = new IntentFake();
        Guid tenant = Guid.NewGuid();
        var initialGateway = new PaymentFake();
        var initial = new ActivationService(store, initialGateway);
        Assert.Null(await initial.CheckExistingAsync(tenant, CancellationToken.None));
        Assert.Empty(initialGateway.Created);
        Assert.Empty(initialGateway.Queried);
        Assert.Equal(ActivationPaymentStatus.Unknown, await initial.ProcessAsync(tenant, 1m, "TWD",
            ActivationPaymentMethod.TrialCardBinding, CancellationToken.None));
        string order = Assert.Single(initialGateway.Created);
        var recoveryGateway = new PaymentFake { Query = intent => Evidence(intent, ActivationPaymentStatus.Succeeded) };
        var recovery = new ActivationService(store, recoveryGateway);
        var result = await recovery.CheckExistingAsync(tenant, CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal(ActivationPaymentStatus.Succeeded, result.Value.Status);
        var intent = Assert.IsType<ActivationIntent>(result.Value.Confirmed);
        Assert.Equal(await store.FindByOrderAsync(order, CancellationToken.None), intent);
        Assert.Equal(tenant, intent.TenantId);
        Assert.Equal(ActivationPaymentMethod.TrialCardBinding, intent.Method);
        Assert.Equal(order, Assert.Single(recoveryGateway.Queried));
        Assert.Empty(recoveryGateway.Created);
        Assert.Null(result.Value.CheckoutUrl);
    }

    /// <summary>查詢在途時由同單回呼先保存成功，查詢須交付已保存的成功意圖且不重新送單。</summary>
    [Theory]
    [InlineData(ActivationPaymentStatus.Unknown)]
    [InlineData(ActivationPaymentStatus.Cancelled)]
    public async Task CheckExisting_ConcurrentCallback_ReturnsSavedSuccess(ActivationPaymentStatus queryStatus)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var store = new IntentFake();
        var initialGateway = new PaymentFake();
        var callback = new ActivationService(store, initialGateway);
        Guid tenant = Guid.NewGuid();
        Assert.Equal(ActivationPaymentStatus.Unknown,
            await callback.ProcessAsync(tenant, 1m, "TWD", ActivationPaymentMethod.TrialCardBinding, deadline.Token));
        string order = Assert.Single(initialGateway.Created);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queryGateway = new PaymentFake
        {
            QueryWait = async _ =>
            {
                entered.TrySetResult(true);
                await release.Task;
            },
            Query = intent => Evidence(intent, queryStatus)
        };
        var query = new ActivationService(store, queryGateway);
        Task<ActivationPaymentResolution?> pending = query.CheckExistingAsync(tenant, deadline.Token);
        ActivationIntent? saved;
        try
        {
            // 合成儲存以完成的 Task 回報，在查單替身的停點才會第一次暫停。
            Assert.True(entered.Task.IsCompleted);
            saved = await callback.RecordConfirmedPaymentAsync(new ActivationPaymentEvidence(
                true, order, 1m, "TWD", ActivationPaymentStatus.Succeeded, false), deadline.Token);
            Assert.NotNull(saved);
        }
        finally
        {
            release.TrySetResult(true);
            await pending;
        }

        var result = Assert.IsType<ActivationPaymentResolution>(await pending);
        Assert.Equal(ActivationPaymentStatus.Succeeded, result.Status);
        Assert.Equal(saved, result.Confirmed);
        Assert.Equal(ActivationPaymentMethod.TrialCardBinding, result.Confirmed?.Method);
        Assert.Equal(saved, await store.FindByOrderAsync(order, deadline.Token));
        Assert.Equal(order, Assert.Single(queryGateway.Queried));
        Assert.Empty(queryGateway.Created);
    }

    /// <summary>
    /// 暫停較早發出的查單，先讓同單的另一個查詢提交。兩者完成後都以該單權威終態為準，
    /// 包含已驗拒絕與取消。若先提交的只有未知，遲到的已驗終態可用同一筆較新版本保存。
    /// </summary>
    [Theory]
    [InlineData(ActivationPaymentStatus.Unknown, ActivationPaymentStatus.Cancelled, ActivationPaymentStatus.Cancelled)]
    [InlineData(ActivationPaymentStatus.Unknown, ActivationPaymentStatus.Failed, ActivationPaymentStatus.Failed)]
    [InlineData(ActivationPaymentStatus.Succeeded, ActivationPaymentStatus.Cancelled, ActivationPaymentStatus.Cancelled)]
    [InlineData(ActivationPaymentStatus.Succeeded, ActivationPaymentStatus.Unknown, ActivationPaymentStatus.Succeeded)]
    [InlineData(ActivationPaymentStatus.Cancelled, ActivationPaymentStatus.Unknown, ActivationPaymentStatus.Cancelled)]
    [InlineData(ActivationPaymentStatus.Failed, ActivationPaymentStatus.Unknown, ActivationPaymentStatus.Failed)]
    public async Task CheckExisting_ConcurrentQueries_ReportsAuthoritativeOutcome(ActivationPaymentStatus delayedStatus,
        ActivationPaymentStatus firstSavedStatus, ActivationPaymentStatus expectedStatus)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var store = new IntentFake();
        var initialGateway = new PaymentFake();
        var initial = new ActivationService(store, initialGateway);
        Guid tenant = Guid.NewGuid();
        Assert.Equal(ActivationPaymentStatus.Unknown, await initial.ProcessAsync(tenant, 1m, "TWD", deadline.Token));
        string order = Assert.Single(initialGateway.Created);

        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayedGateway = new PaymentFake
        {
            QueryWait = _ => release.Task,
            Query = intent => Evidence(intent, delayedStatus)
        };
        var otherGateway = new PaymentFake { Query = intent => Evidence(intent, firstSavedStatus) };
        var delayed = new ActivationService(store, delayedGateway);
        var other = new ActivationService(store, otherGateway);
        Task<ActivationPaymentResolution?> pending = delayed.CheckExistingAsync(tenant, deadline.Token);
        try
        {
            Assert.False(pending.IsCompleted);
            Assert.Equal(order, Assert.Single(delayedGateway.Queried));
            var otherResult = Assert.IsType<ActivationPaymentResolution>(await other.CheckExistingAsync(tenant, deadline.Token));
            Assert.Equal(firstSavedStatus, otherResult.Status);
        }
        finally
        {
            release.TrySetResult(true);
            await pending;
        }

        var result = Assert.IsType<ActivationPaymentResolution>(await pending);
        var recorded = Assert.IsType<ActivationIntent>(await store.FindByOrderAsync(order, deadline.Token));
        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(expectedStatus, recorded.Status);
        Assert.Equal(firstSavedStatus == ActivationPaymentStatus.Unknown ? "5" : "4", recorded.Version);
        Assert.Equal(expectedStatus == ActivationPaymentStatus.Succeeded ? recorded : null, result.Confirmed);
        Assert.Null(result.CheckoutUrl);
        Assert.Equal(order, Assert.Single(otherGateway.Queried));
        Assert.Empty(delayedGateway.Created);
        Assert.Empty(otherGateway.Created);
    }

    /// <summary>同教會改選付款方式時只能查原單，相同或不同金額都沿用第一次保存的方式與金額。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(499)]
    public async Task DifferentMethod_QueriesOriginalMethodAndAmount(int alternativeAmount)
    {
        var fake = new PaymentFake
        {
            Query = intent =>
            {
                Assert.Equal(ActivationPaymentMethod.TrialCardBinding, intent.Method);
                Assert.Equal(1m, intent.Amount);
                return Evidence(intent, ActivationPaymentStatus.Unknown);
            }
        };
        var service = new ActivationService(new IntentFake(), fake);
        Guid tenant = Guid.NewGuid();

        Assert.Equal(ActivationPaymentStatus.Unknown, await service.ProcessAsync(tenant, 1m, "TWD",
            ActivationPaymentMethod.TrialCardBinding, CancellationToken.None));
        Assert.Equal(ActivationPaymentStatus.Unknown, await service.ProcessAsync(tenant, alternativeAmount, "TWD",
            ActivationPaymentMethod.DirectPayment, CancellationToken.None));
        string original = Assert.Single(fake.Created);
        Assert.Collection(fake.Queried, first => Assert.Equal(original, first), replay => Assert.Equal(original, replay));
    }

    /// <summary>取代付款服務及閘道後模擬重啟，僅由保留的意圖恢復原付款方式、金額與訂單。改選方式及回呼重送不得覆寫。</summary>
    [Theory]
    [InlineData(ActivationPaymentMethod.TrialCardBinding, ActivationPaymentMethod.DirectPayment)]
    [InlineData(ActivationPaymentMethod.DirectPayment, ActivationPaymentMethod.TrialCardBinding)]
    public async Task RecoveryAndCallbackReplay_PreserveStoredPaymentMethod(
        ActivationPaymentMethod originalMethod, ActivationPaymentMethod requestedMethod)
    {
        var store = new IntentFake();
        var initialGateway = new PaymentFake();
        var initialService = new ActivationService(store, initialGateway);
        Guid tenant = Guid.NewGuid();
        decimal originalAmount = originalMethod == ActivationPaymentMethod.TrialCardBinding ? 1m : 499m;
        decimal requestedAmount = requestedMethod == ActivationPaymentMethod.TrialCardBinding ? 1m : 499m;
        Assert.Equal(ActivationPaymentStatus.Unknown,
            await initialService.ProcessAsync(tenant, originalAmount, "TWD", originalMethod, CancellationToken.None));
        string order = Assert.Single(initialGateway.Created);

        var recoveredGateway = new PaymentFake
        {
            Query = intent =>
            {
                Assert.Equal(tenant, intent.TenantId);
                Assert.Equal(order, intent.OrderNumber);
                Assert.Equal(originalMethod, intent.Method);
                Assert.Equal(originalAmount, intent.Amount);
                return Evidence(intent, ActivationPaymentStatus.Unknown);
            }
        };
        var recoveredService = new ActivationService(store, recoveredGateway);
        Assert.Equal(ActivationPaymentStatus.Unknown,
            await recoveredService.ProcessAsync(tenant, requestedAmount, "TWD", requestedMethod, CancellationToken.None));
        Assert.Empty(recoveredGateway.Created);
        Assert.Equal(order, Assert.Single(recoveredGateway.Queried));

        var confirmed = new ActivationPaymentEvidence(
            true, order, originalAmount, "TWD", ActivationPaymentStatus.Succeeded, false);
        ActivationIntent? firstResult = await recoveredService.RecordConfirmedPaymentAsync(confirmed, CancellationToken.None);
        var saved = await store.FindByOrderAsync(order, CancellationToken.None);
        Assert.NotNull(saved);
        Assert.Equal(originalMethod, saved.Method);
        Assert.Equal(ActivationPaymentStatus.Succeeded, saved.Status);
        Assert.Equal(saved, firstResult);
        Assert.Equal(saved, await recoveredService.RecordConfirmedPaymentAsync(confirmed, CancellationToken.None));
        Assert.Equal(saved, await store.FindByOrderAsync(order, CancellationToken.None));
    }

    /// <summary>已接受的建立回覆仍需查詢。只有相符驗證資料可以把原單轉為成功、失敗或取消。</summary>
    [Theory]
    [InlineData(ActivationPaymentStatus.Succeeded)]
    [InlineData(ActivationPaymentStatus.Failed)]
    [InlineData(ActivationPaymentStatus.Cancelled)]
    public async Task ConfirmedResult_ResolvesOriginalOrder(ActivationPaymentStatus expected)
    {
        var fake = new PaymentFake
        {
            Create = intent => Evidence(intent, ActivationPaymentStatus.Succeeded),
            Query = intent => Evidence(intent, expected)
        };
        var service = new ActivationService(new IntentFake(), fake);
        Guid tenant = Guid.NewGuid();
        Assert.Equal(expected, await service.ProcessAsync(tenant, 1m, "TWD", CancellationToken.None));
        Assert.Equal(expected, await service.ProcessAsync(tenant, 1m, "TWD", CancellationToken.None));
        Assert.Equal(Assert.Single(fake.Created), Assert.Single(fake.Queried));
    }

    /// <summary>合成沙箱終態不借用本地訂單幣別；成功須有明示 TWD，已驗拒絕及取消則可安全終止。</summary>
    [Theory]
    [InlineData(ActivationPaymentStatus.Succeeded, ActivationPaymentStatus.Unknown)]
    [InlineData(ActivationPaymentStatus.Failed, ActivationPaymentStatus.Failed)]
    [InlineData(ActivationPaymentStatus.Cancelled, ActivationPaymentStatus.Cancelled)]
    public async Task Activation_SandboxOutcomeWithoutCurrency_UsesStatusSpecificEvidence(
        ActivationPaymentStatus providerStatus, ActivationPaymentStatus expectedStatus)
    {
        var fake = new PaymentFake
        {
            Create = intent => Evidence(intent, ActivationPaymentStatus.Pending),
            Query = intent => Evidence(intent, providerStatus) with { Currency = null }
        };
        var service = new ActivationService(new IntentFake(), fake);

        var result = await service.ProcessAsync(Guid.NewGuid(), 1m, "TWD", CancellationToken.None);

        Assert.Equal(expectedStatus, result);
        Assert.Single(fake.Created);
        Assert.Equal(Assert.Single(fake.Created), Assert.Single(fake.Queried));
    }

    /// <summary>金額或幣別不一致、驗證缺失與未知拒絕代碼都不會標記成功或失敗。</summary>
    [Theory]
    [InlineData("amount")]
    [InlineData("currency")]
    [InlineData("signature")]
    [InlineData("code")]
    public async Task Callback_AmountMismatch_Rejected(string fault)
    {
        var fake = new PaymentFake
        {
            Query = intent => fault switch
            {
                "amount" => Evidence(intent, ActivationPaymentStatus.Succeeded) with { Amount = 2m },
                "currency" => Evidence(intent, ActivationPaymentStatus.Succeeded) with { Currency = "USD" },
                "signature" => Evidence(intent, ActivationPaymentStatus.Failed) with { Authenticated = false },
                _ => Evidence(intent, ActivationPaymentStatus.Failed) with { KnownRejection = false }
            }
        };
        var service = new ActivationService(new IntentFake(), fake);
        Assert.Equal(ActivationPaymentStatus.Unknown, await service.ProcessAsync(Guid.NewGuid(), 1m, "TWD", CancellationToken.None));
        Assert.Equal(Assert.Single(fake.Created), Assert.Single(fake.Queried));
    }

    /// <summary>注入提交後或查詢後的錯誤儲存讀回，確認跨教會、跨訂單及不一致狀態均停止處理。</summary>
    [Theory]
    [InlineData("tenant", false)]
    [InlineData("intent", false)]
    [InlineData("order", false)]
    [InlineData("status", false)]
    [InlineData("tenant", true)]
    [InlineData("intent", true)]
    [InlineData("order", true)]
    [InlineData("status", true)]
    public async Task RecordReadbackMismatch_FailsClosed(string fault, bool afterQuery)
    {
        var fake = new PaymentFake { Query = intent => Evidence(intent, ActivationPaymentStatus.Succeeded) };
        var store = new IntentFake
        {
            Readback = (intent, writeNumber) => writeNumber != (afterQuery ? 3 : 2) ? intent : fault switch
            {
                "tenant" => intent with { TenantId = Guid.NewGuid() },
                "intent" => intent with { Id = Guid.NewGuid() },
                "order" => intent with { OrderNumber = Guid.NewGuid().ToString("N") },
                _ => intent with { Status = ActivationPaymentStatus.Failed }
            }
        };
        var service = new ActivationService(store, fake);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ProcessAsync(Guid.NewGuid(), 1m, "TWD", CancellationToken.None));
        string order = Assert.Single(fake.Created);
        if (afterQuery) Assert.Equal(order, Assert.Single(fake.Queried));
        else Assert.Empty(fake.Queried);
    }

    /// <summary>已驗回呼只能更新相符且已提交的既有意圖，錯訂單、金額及幣別均不得入帳。</summary>
    [Theory]
    [InlineData("valid", true)]
    [InlineData("order", false)]
    [InlineData("amount", false)]
    [InlineData("currency", false)]
    [InlineData("signature", false)]
    public async Task Callback_OnlyMatchingConfirmedOrderCanBeRecorded(string fault, bool expected)
    {
        var fake = new PaymentFake();
        var store = new IntentFake();
        var service = new ActivationService(store, fake);
        Guid tenant = Guid.NewGuid();
        Assert.Equal(ActivationPaymentStatus.Unknown, await service.ProcessAsync(tenant, 1m, "TWD", CancellationToken.None));
        string order = Assert.Single(fake.Created);
        var evidence = new ActivationPaymentEvidence(true, order, 1m, "TWD", ActivationPaymentStatus.Succeeded, false);
        evidence = fault switch
        {
            "order" => evidence with { OrderNumber = Guid.NewGuid().ToString("N") },
            "amount" => evidence with { Amount = 2m },
            "currency" => evidence with { Currency = "USD" },
            "signature" => evidence with { Authenticated = false },
            _ => evidence
        };

        var first = await service.RecordConfirmedPaymentAsync(evidence, CancellationToken.None);
        var replay = await service.RecordConfirmedPaymentAsync(evidence, CancellationToken.None);

        var current = await store.FindByOrderAsync(order, CancellationToken.None);
        Assert.NotNull(current);
        Assert.Equal(expected ? ActivationPaymentStatus.Succeeded : ActivationPaymentStatus.Unknown, current.Status);
        Assert.Equal(expected ? "4" : "3", current.Version);
        Assert.Equal(expected ? current : null, first);
        Assert.Equal(first, replay);
        Assert.Single(fake.Created);
        Assert.Single(fake.Queried);
    }

    /// <summary>兩個已驗回呼同時讀到同版意圖時，只有一個 CAS 寫入成功，另一個讀回相同終態。</summary>
    [Fact]
    public async Task ConcurrentConfirmedCallbacks_ConfirmOneWrite()
    {
        using var ready = new CountdownEvent(2);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new PaymentFake();
        var store = new IntentFake
        {
            BeforeReturnOrder = async (_, readNumber) =>
            {
                if (readNumber > 2) return;
                ready.Signal();
                await release.Task;
            }
        };
        var service = new ActivationService(store, fake);
        Guid tenant = Guid.NewGuid();
        Assert.Equal(ActivationPaymentStatus.Unknown, await service.ProcessAsync(tenant, 1m, "TWD", CancellationToken.None));
        string order = Assert.Single(fake.Created);
        var evidence = new ActivationPaymentEvidence(true, order, 1m, "TWD", ActivationPaymentStatus.Succeeded, false);

        Task<ActivationIntent?> first = service.RecordConfirmedPaymentAsync(evidence, CancellationToken.None);
        Task<ActivationIntent?> second = service.RecordConfirmedPaymentAsync(evidence, CancellationToken.None);
        try { Assert.True(ready.Wait(TimeSpan.FromSeconds(5))); }
        finally
        {
            release.TrySetResult(true);
            await Task.WhenAll(first, second);
        }

        var current = await store.FindByOrderAsync(order, CancellationToken.None);
        Assert.NotNull(current);
        Assert.Equal(ActivationPaymentStatus.Succeeded, current.Status);
        Assert.Equal("4", current.Version);
        Assert.Equal(current, await first);
        Assert.Equal(current, await second);
        Assert.Single(fake.Created);
        Assert.Single(fake.Queried);
    }

    /// <summary>
    /// 回呼讀到原版本後，先讓同一訂單的查詢保存未知或取消。回呼應只補寫一次未知版本，
    /// 讀到既存取消則不覆寫。兩個路徑皆等待工作結束，並核對付款方式、原單及重送行為。
    /// </summary>
    [Theory]
    [InlineData(ActivationPaymentStatus.Unknown, ActivationPaymentStatus.Succeeded, "5")]
    [InlineData(ActivationPaymentStatus.Cancelled, ActivationPaymentStatus.Cancelled, "4")]
    public async Task Callback_ConcurrentOrderQuery_PreservesAuthoritativeOutcome(ActivationPaymentStatus queryStatus,
        ActivationPaymentStatus expectedStatus, string expectedVersion)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new IntentFake
        {
            BeforeReturnOrder = (_, readNumber) => readNumber == 1 ? release.Task : Task.CompletedTask
        };
        var initialGateway = new PaymentFake();
        var initial = new ActivationService(store, initialGateway);
        Guid tenant = Guid.NewGuid();
        Assert.Equal(ActivationPaymentStatus.Unknown, await initial.ProcessAsync(tenant, 1m, "TWD",
            ActivationPaymentMethod.TrialCardBinding, deadline.Token));
        string order = Assert.Single(initialGateway.Created);

        var gateway = new PaymentFake { Query = intent => Evidence(intent, queryStatus) };
        var query = new ActivationService(store, gateway);
        var callbackGateway = new PaymentFake();
        var callback = new ActivationService(store, callbackGateway);
        var evidence = new ActivationPaymentEvidence(true, order, 1m, "TWD", ActivationPaymentStatus.Succeeded, false);
        Task<ActivationIntent?> pending = callback.RecordConfirmedPaymentAsync(evidence, deadline.Token);
        try
        {
            Assert.False(pending.IsCompleted);
            var queried = Assert.IsType<ActivationPaymentResolution>(await query.CheckExistingAsync(tenant, deadline.Token));
            Assert.Equal(queryStatus, queried.Status);
        }
        finally
        {
            release.TrySetResult(true);
            await pending;
        }

        var saved = Assert.IsType<ActivationIntent>(await store.FindByOrderAsync(order, deadline.Token));
        Assert.Equal(expectedStatus, saved.Status);
        Assert.Equal(expectedVersion, saved.Version);
        Assert.Equal(tenant, saved.TenantId);
        Assert.Equal(ActivationPaymentMethod.TrialCardBinding, saved.Method);
        var confirmed = expectedStatus == ActivationPaymentStatus.Succeeded ? saved : null;
        Assert.Equal(confirmed, await pending);
        Assert.Equal(confirmed, await callback.RecordConfirmedPaymentAsync(evidence, deadline.Token));
        Assert.Equal(saved, await store.FindByOrderAsync(order, deadline.Token));
        Assert.Equal(order, Assert.Single(gateway.Queried));
        Assert.Empty(gateway.Created);
        Assert.Empty(callbackGateway.Created);
        Assert.Empty(callbackGateway.Queried);
    }

    /// <summary>一個提交在途時，同教會重送只能查原單。不同教會保有獨立意圖。</summary>
    [Fact]
    public async Task ConcurrentIntents_OneOrderPerTenant()
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Guid tenant = Guid.NewGuid();
        Guid otherTenant = Guid.NewGuid();
        var fake = new PaymentFake
        {
            CreateWait = async intent =>
            {
                if (intent.TenantId != tenant) return;
                entered.TrySetResult(true);
                await release.Task;
            },
            Query = intent => Evidence(intent, intent.TenantId == tenant
                ? ActivationPaymentStatus.Unknown : ActivationPaymentStatus.Succeeded)
        };
        var store = new IntentFake();
        var service = new ActivationService(store, fake);
        Task<ActivationPaymentStatus> first = service.ProcessAsync(tenant, 1m, "TWD", CancellationToken.None);
        try
        {
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, Task.Delay(TimeSpan.FromSeconds(5))));
            Assert.Equal(ActivationPaymentStatus.Unknown, await service.ProcessAsync(tenant, 1m, "TWD", CancellationToken.None));
            Assert.Equal(Assert.Single(fake.Created), Assert.Single(fake.Queried));
            Assert.Equal(ActivationPaymentStatus.Succeeded,
                await service.ProcessAsync(otherTenant, 1m, "TWD", CancellationToken.None));
            Assert.False(first.IsCompleted);
        }
        finally { release.TrySetResult(true); await first; }

        Assert.Equal(2, fake.Created.Count);
        Assert.NotEqual(fake.Created[0], fake.Created[1]);
        Assert.Equal(fake.Created[1], fake.Queried[1]);
    }

    /// <summary>首次建立在途時，重送只能查原單。結果仍未知時，已驗付款頁只交給首次請求。</summary>
    [Theory]
    [InlineData(ActivationPaymentStatus.Unknown)]
    [InlineData(ActivationPaymentStatus.Succeeded)]
    [InlineData(ActivationPaymentStatus.Cancelled)]
    public async Task Create_ConcurrentOrderQuery_ReturnsCurrentResultToFirstRequest(ActivationPaymentStatus queryStatus)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var origin = new Uri("https://sandbox.example/");
        var checkout = new Uri(origin, "/payment");
        var store = new IntentFake();
        var gateway = new PaymentFake
        {
            CreateWait = _ => release.Task,
            Create = intent => Evidence(intent, ActivationPaymentStatus.Pending) with { CheckoutUrl = checkout },
            Query = intent => Evidence(intent, queryStatus)
        };
        var service = new ActivationService(store, gateway);
        Guid tenant = Guid.NewGuid();
        Task<ActivationPaymentResolution> first = service.ProcessAndReadConfirmationAsync(
            tenant, 1m, "TWD", ActivationPaymentMethod.DirectPayment, deadline.Token, origin);
        ActivationPaymentResolution replay;
        try
        {
            Assert.False(first.IsCompleted);
            Assert.Single(gateway.Created);
            replay = await service.ProcessAndReadConfirmationAsync(
                tenant, 1m, "TWD", ActivationPaymentMethod.DirectPayment, deadline.Token, origin);
            Assert.Equal(queryStatus, replay.Status);
            Assert.Null(replay.CheckoutUrl);
        }
        finally
        {
            release.TrySetResult(true);
            await first;
        }

        var result = await first;
        Assert.Equal(queryStatus, result.Status);
        Assert.Equal(queryStatus == ActivationPaymentStatus.Unknown ? checkout : null, result.CheckoutUrl);
        Assert.Equal(replay.Confirmed, result.Confirmed);
        Assert.Equal(Assert.Single(gateway.Created), Assert.Single(gateway.Queried));
    }

    /// <summary>建立只含安全狀態及訂單關聯的合成證據。</summary>
    private static ActivationPaymentEvidence Evidence(ActivationIntent intent, ActivationPaymentStatus status) =>
        new(true, intent.OrderNumber, intent.Amount, intent.Currency, status,
            status == ActivationPaymentStatus.Failed, "synthetic-status", "synthetic-code", "測試回應");

    /// <summary>每案獨有的付款替身，明確分別記錄建立與查詢。</summary>
    private sealed class PaymentFake : IActivationPaymentGateway
    {
        /// <summary>測試可替換建立結果。</summary>
        internal Func<ActivationIntent, ActivationPaymentEvidence>? Create { get; init; }
        /// <summary>測試可替換權威查詢結果。</summary>
        internal Func<ActivationIntent, ActivationPaymentEvidence>? Query { get; init; }
        /// <summary>提供可排空的提交同步點。</summary>
        internal Func<ActivationIntent, Task>? CreateWait { get; init; }
        /// <summary>提供由案例在 finally 釋放的查單同步點。</summary>
        internal Func<ActivationIntent, Task>? QueryWait { get; init; }
        /// <summary>已送出的合成建立訂單。</summary>
        internal List<string> Created { get; } = new();
        /// <summary>已查詢的合成訂單。</summary>
        internal List<string> Queried { get; } = new();

        /// <summary>依測試情境送出新意圖，或同步等待案例釋放。</summary>
        public async Task<ActivationPaymentEvidence> CreateAsync(ActivationIntent intent, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (Created) Created.Add(intent.OrderNumber);
            if (CreateWait is not null) await CreateWait(intent);
            return Create?.Invoke(intent) ?? Evidence(intent, ActivationPaymentStatus.Unknown);
        }

        /// <summary>只回傳目前測試的權威證據。</summary>
        public async Task<ActivationPaymentEvidence> QueryAsync(ActivationIntent intent, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (Queried) Queried.Add(intent.OrderNumber);
            if (QueryWait is not null) await QueryWait(intent);
            return Query?.Invoke(intent) ?? Evidence(intent, ActivationPaymentStatus.Unknown);
        }
    }

    /// <summary>案例個別持有的原子儲存，模擬教會唯一鍵與版本 CAS。</summary>
    private sealed class IntentFake : IActivationIntentStore
    {
        private readonly Dictionary<Guid, ActivationIntent> rows = new();
        private int nextVersion;
        private int orderReadCount;

        /// <summary>依本案例寫入序號模擬 adapter 讀回錯誤；已提交的原子狀態保持獨立。</summary>
        internal Func<ActivationIntent, int, ActivationIntent>? Readback { get; init; }
        /// <summary>以有界且由測試釋放的停點攔住既有讀回，模擬同版本競爭。</summary>
        internal Func<ActivationIntent?, int, Task>? BeforeReturnOrder { get; init; }

        /// <summary>只讀取本案例已保存的意圖，不配置訂單或改變版本。</summary>
        public Task<ActivationIntent?> FindByTenantAsync(Guid tenantId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (rows)
                return Task.FromResult(rows.TryGetValue(tenantId, out var intent) ? intent : null);
        }

        /// <summary>以既有商戶訂單查詢，先驗證本案例沒有其他相同訂單。</summary>
        public async Task<ActivationIntent?> FindByOrderAsync(string orderNumber, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ActivationIntent? matched = null;
            lock (rows)
            {
                foreach (var item in rows.Values)
                {
                    if (item.OrderNumber != orderNumber) continue;
                    Assert.Null(matched);
                    matched = item;
                }
            }
            if (BeforeReturnOrder is not null)
                await BeforeReturnOrder(matched, Interlocked.Increment(ref orderReadCount));
            return matched;
        }

        /// <summary>每教會只配置一個訂單號，首次付款方式與訂單一起保存。</summary>
        public Task<ActivationIntent> GetOrCreateAsync(Guid tenantId, decimal amount, string currency, ActivationPaymentMethod method,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (rows)
            {
                if (!rows.TryGetValue(tenantId, out var item))
                {
                    item = new(Guid.NewGuid(), tenantId, Guid.NewGuid().ToString("N"), amount, currency,
                        ActivationPaymentStatus.Pending, "0", method);
                    rows.Add(tenantId, item);
                }
                return Task.FromResult(item);
            }
        }

        /// <summary>以正式意圖快照比較並原子遞增版本。</summary>
        public Task<ActivationIntent?> TryRecordAsync(ActivationIntent expected, ActivationPaymentStatus status,
            ActivationPaymentEvidence? evidence, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (rows)
            {
                if (rows[expected.TenantId] != expected) return Task.FromResult<ActivationIntent?>(null);
                var next = expected with { Status = status, Version = (++nextVersion).ToString(CultureInfo.InvariantCulture) };
                rows[expected.TenantId] = next;
                return Task.FromResult<ActivationIntent?>(Readback?.Invoke(next, nextVersion) ?? next);
            }
        }
    }
}
