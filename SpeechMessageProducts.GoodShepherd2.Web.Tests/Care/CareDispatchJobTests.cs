/*
檔案整體說明
目的與定位：G2-3 派送接點的離線端到端接縫測試，使用真正關懷卡片組版及 F5 閘道替身。
主要功能與流程：以單教會原保留事件和唯一正式帶領者組裝合成 LINE 綁定，注入範圍錯配、原 Channel 遷移、
結案、指派移轉、未知回執及中途故障；斷言無跨受眾發送、同事件永遠沿用原 F5 鍵且通知內容固定。
使用邊界與維護：所有純值、有限發送回執及取消來源均屬個別測試，工作皆 await，CTS 用 using 釋放；
沒有 LINE、F4 SQL、D365 或 HTTP 連線。替身保留一次模擬傳輸，只驗證委派契約，不代表實際平台投遞。
*/
using System.Reflection;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>保護原事件與發送範圍一致、LINE 只收到固定提示，並由同一 F5 鍵釐清有無實際送出。</summary>
public sealed class CareDispatchJobTests
{
    /// <summary>完整接收資訊經同組、同教會重驗後提交單人卡片；同一事件重跑只讓原 F5 批次確認已接受。</summary>
    [Fact]
    public async Task Care_DispatchSameEvent_UsesOnlyOriginalGatewayClaim()
    {
        var f = new Fixture();
        await f.ExecuteAsync();
        await f.ExecuteAsync();

        Assert.Equal(2, f.Calls.Count);
        Assert.Single(f.Transport);
        Assert.All(f.Calls, call =>
        {
            Assert.Equal(f.Scope.Product, call.Scope.Product);
            Assert.Equal(f.Scope.TenantId, call.Scope.TenantId);
            Assert.Equal("12345", call.Scope.ChannelKey);
            Assert.Equal(MessageCategory.Transactional, call.Category);
            Assert.Equal($"care-dispatch:{f.Intent.Id:N}", call.Key);
            Assert.Equal(f.LineUserId, call.To);
            var flex = Assert.IsType<FlexMessage>(call.Message);
            Assert.Equal("您有待處理的關懷任務", flex.AltText);
            var bubble = Assert.IsType<BubbleContainer>(flex.Contents);
            var button = Assert.IsType<ButtonComponent>(Assert.Single(bubble.Footer!.Contents));
            Assert.Equal("https://liff.line.me/67890-stable/care", Assert.IsType<UriTemplateAction>(button.Action).Uri);
        });
    }

    /// <summary>缺權威資料、資格消失、任務結案、改派及渠道人員即本人，一律無 F5 呼叫。</summary>
    [Theory]
    [InlineData("no-event")]
    [InlineData("no-binding")]
    [InlineData("closed")]
    [InlineData("reassigned")]
    [InlineData("self")]
    [InlineData("role")]
    public async Task Care_DispatchDoesNotSendUnverifiedOrMemberNotice(string fault)
    {
        var f = new Fixture();
        var binding = f.Binding!.Value;
        var assignment = binding.Assignment;
        switch (fault)
        {
            case "no-event":
                f.Reservation = null;
                break;
            case "closed":
                assignment = assignment with { Task = assignment.Task with { Status = CareTaskStatus.AutoClosed } };
                break;
            case "reassigned":
                var other = assignment.Recipient with { ContactId = Guid.NewGuid() };
                assignment = assignment with { Recipient = other, Task = assignment.Task with { AssigneeContactId = other.ContactId } };
                break;
            case "self":
                var member = assignment.Task.Key.ContactId;
                var self = assignment.Recipient with { ContactId = member };
                f.Reservation = f.Reservation!.Value with { Intent = f.Intent with { Recipient = self } };
                binding = binding with { ContactId = member };
                assignment = assignment with { Recipient = self, Task = assignment.Task with { AssigneeContactId = member } };
                break;
            case "role":
                assignment = assignment with { Recipient = assignment.Recipient with { Role = CareWorkerRole.AreaLeader } };
                break;
        }
        f.Binding = fault == "no-binding" ? null : binding with { Assignment = assignment };

        await f.ExecuteAsync();
        Assert.Empty(f.Calls);
        Assert.Empty(f.Transport);
    }

    /// <summary>讓權威來源回傳錯事件、對象、範圍或無效綁定，資料衝突必須故障而不送到其他人。</summary>
    [Theory]
    [InlineData("event")]
    [InlineData("subject")]
    [InlineData("church")]
    [InlineData("organization")]
    [InlineData("line")]
    [InlineData("wrong-reservation")]
    public async Task Care_DispatchRejectsCrossScopeAndUnverifiedBinding(string fault)
    {
        var f = new Fixture();
        var binding = f.Binding!.Value;
        f.Binding = fault switch
        {
            "event" => binding with { EventId = Guid.NewGuid() },
            "subject" => binding with { ContactId = Guid.NewGuid() },
            "church" => binding with { Scope = binding.Scope with { ChurchId = Guid.NewGuid() } },
            "organization" => binding with { Scope = binding.Scope with { OrganizationId = Guid.NewGuid() } },
            "line" => binding with { LineUserId = "U" + new string('!', 32) },
            _ => binding
        };
        if (fault == "wrong-reservation")
            f.Reservation = f.Reservation!.Value with { Intent = f.Intent with { Id = Guid.NewGuid() } };

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.ExecuteAsync());
        Assert.Empty(f.Calls);
        Assert.Empty(f.Transport);
    }

    /// <summary>同一事件已交 F5 後更換 Channel 或 LIFF 不會形成第二次 F5 占用或送到新位置。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Care_DispatchDoesNotSwitchOriginalChannelOrLiffApp(bool channel)
    {
        var f = new Fixture();
        await f.ExecuteAsync();
        var binding = f.Binding!.Value;
        f.Binding = channel ? binding with { ChannelKey = "99999" } : binding with
        {
            Assignment = binding.Assignment with { LiffId = "67890-rotated" }
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.ExecuteAsync());
        Assert.Single(f.Calls);
        Assert.Single(f.Transport);
    }

    /// <summary>F5 回未知回執時向 F4 拋出固定監控信號，多次託付不變更事件及收件人。</summary>
    [Fact]
    public async Task Care_DispatchUncertainKeepsOriginalF5Key()
    {
        var f = new Fixture { Unknown = true };
        var first = await Assert.ThrowsAsync<CareDispatchReconciliationRequiredException>(() => f.ExecuteAsync());
        await Assert.ThrowsAsync<CareDispatchReconciliationRequiredException>(() => f.ExecuteAsync());
        Assert.DoesNotContain(f.LineUserId, first.Message, StringComparison.Ordinal);
        Assert.Single(f.Transport);
        Assert.Equal(2, f.Calls.Count);
        Assert.Equal(f.Calls[0].Key, f.Calls[1].Key);
        Assert.Equal(f.Calls[0].To, f.Calls[1].To);
    }

    /// <summary>同 Contact 換綁後依原事件交 F5 比對；若名單不符，原占用保留且零新增傳輸。</summary>
    [Fact]
    public async Task Care_DispatchRebindingCannotReplaceOriginalRecipient()
    {
        var f = new Fixture();
        await f.ExecuteAsync();
        f.Binding = f.Binding!.Value with { LineUserId = "U" + new string('b', 32) };

        await Assert.ThrowsAsync<CareDispatchReconciliationRequiredException>(() => f.ExecuteAsync());
        Assert.Single(f.Transport);
        Assert.Equal(2, f.Calls.Count);
        Assert.Equal(f.Calls[0].Key, f.Calls[1].Key);
        Assert.NotEqual(f.Calls[0].To, f.Calls[1].To);
    }

    /// <summary>F5 的確定政策拒絕不走備援推播；真正傳輸例外保留原物件供 F4 告警。</summary>
    [Fact]
    public async Task Care_DispatchGatewayRejectionAndFaultHaveNoFallback()
    {
        var f = new Fixture { Reject = true };
        await f.ExecuteAsync();
        Assert.Single(f.Calls);
        Assert.Empty(f.Transport);
        var error = new TimeoutException("Synthetic transport timeout");
        f.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<TimeoutException>(() => f.ExecuteAsync()));
        Assert.Equal(2, f.Calls.Count);
        Assert.Empty(f.Transport);
    }

    /// <summary>F4 JSON 只允許一個正式事件，不允許任何前端或排程資料選擇租戶、個人或 Channel。</summary>
    [Theory]
    [InlineData("""{"eventId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"eventId":"1bf55e8d-24d8-482e-b31a-c04fa8aa23b7","channel":"12345"}""")]
    [InlineData("""{"eventId":"1bf55e8d-24d8-482e-b31a-c04fa8aa23b7","eventId":"1bf55e8d-24d8-482e-b31a-c04fa8aa23b7"}""")]
    [InlineData("""{"eventId":" 1bf55e8d-24d8-482e-b31a-c04fa8aa23b7"}""")]
    public async Task Care_DispatchRejectsInvalidEventPayloadBeforeAuthority(string payload)
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Job.ExecuteAsync(f.Scope, payload, default));
        Assert.Equal(0, f.ReadCount);
        Assert.Empty(f.Calls);
    }

    /// <summary>使用外部署、錯產品或未選教會的工作皆不可碰來源，取消也保留本次工作語意。</summary>
    [Fact]
    public async Task Care_DispatchRequiresFixedScopeAndCallerToken()
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Job.ExecuteAsync(f.Scope with { OrganizationId = Guid.NewGuid() }, f.Payload, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Job.ExecuteAsync(f.Scope with { Product = "foreign" }, f.Payload, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Job.ExecuteAsync(f.Scope with { TenantId = null }, f.Payload, default));
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Job.ExecuteAsync(f.Scope, f.Payload, stop.Token));
        Assert.Equal(0, f.ReadCount);
        Assert.Empty(f.Calls);
    }

    /// <summary>模擬 F5 在接受後才遇到取消：派送接點保留已知接受並且不重送。</summary>
    [Fact]
    public async Task Care_DispatchDoesNotHideConfirmedAcceptanceOnLateCancellation()
    {
        using var stop = new CancellationTokenSource();
        var f = new Fixture { OnAccepted = stop.Cancel };
        await f.Job.ExecuteAsync(f.Scope, f.Payload, stop.Token);
        Assert.True(stop.IsCancellationRequested);
        Assert.Single(f.Transport);
    }

    /// <summary>單案有限的權威來源與閘道替身，沒有外部 token 或連線，不在測試間共享送訊狀態。</summary>
    private sealed class Fixture : ICareDispatchAuthority, ILinePushGateway
    {
        private static readonly ConstructorInfo GatewayResult = typeof(LinePushGatewayResult).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            [typeof(int), typeof(bool), typeof(PushRejectedReason), typeof(IEnumerable<SendBatchSummary>)], null)!;
        private readonly AttendanceScope scope = new(Guid.NewGuid(), Guid.NewGuid());

        public Fixture()
        {
            Scope = new JobScope("GoodShepherd2", scope.OrganizationId, scope.ChurchId);
            var key = new CareTaskKey(scope, Guid.NewGuid(), CareTaskReason.NewVisitorDidNotReturn, new DateTime(2026, 12, 6));
            var worker = new CareWorker(scope, Guid.NewGuid(), Guid.NewGuid(), CareWorkerRole.GroupLeader);
            var now = new DateTimeOffset(2026, 12, 6, 22, 0, 0, TimeSpan.Zero);
            var task = new CareTaskSnapshot(key.GetTaskId(), key, worker.GroupId, worker.ContactId, CareTaskStatus.Pending,
                CareEscalationLevel.Group, now, now.AddDays(7), 1);
            Intent = new CareDeliveryIntent(Guid.NewGuid(), task.Id, CareEscalationLevel.Group, worker);
            Reservation = new CareDispatchReservation(scope, Intent, "12345", "67890-stable");
            Binding = new CareDispatchBinding(scope, Intent.Id, worker.ContactId, "12345", LineUserId,
                new CareNotificationAssignment(task, worker, "67890-stable"));
            Job = new CareDispatchJob(scope.OrganizationId, this, this);
        }

        public JobScope Scope { get; }
        public CareDispatchJob Job { get; }
        public CareDeliveryIntent Intent { get; }
        public CareDispatchReservation? Reservation { get; set; }
        public CareDispatchBinding? Binding { get; set; }
        public string LineUserId { get; } = "U" + new string('a', 32);
        public string Payload => $"{{\"eventId\":\"{Intent.Id:D}\"}}";
        public int ReadCount { get; private set; }
        public bool Unknown { get; init; }
        public bool Reject { get; init; }
        public Exception? Failure { get; set; }
        public Action? OnAccepted { get; init; }
        public List<PushCall> Calls { get; } = [];
        public Dictionary<string, (Guid Id, string Recipient)> Transport { get; } = new(StringComparer.Ordinal);

        public Task ExecuteAsync() => Job.ExecuteAsync(Scope, Payload, default);

        public ValueTask<CareDispatchReservation?> ReadReservedAsync(AttendanceScope expected, Guid eventId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ReadCount++;
            Assert.Equal(scope, expected);
            Assert.Equal(Intent.Id, eventId);
            return ValueTask.FromResult(Reservation);
        }

        public ValueTask<CareDispatchBinding?> ResolveCurrentAsync(CareDispatchReservation reservation, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(Reservation, reservation);
            return ValueTask.FromResult(Binding);
        }

        public Task<LinePushGatewayResult> SendAsync(PushScope pushScope, IReadOnlyList<string> recipients,
            IReadOnlyList<ISendMessage> messages, MessageCategory category, string correlationId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.True(Calls.Count < 8);
            Calls.Add(new PushCall(pushScope, Assert.Single(recipients), Assert.Single(messages), category, correlationId));
            if (Failure is not null)
                return Task.FromException<LinePushGatewayResult>(Failure);
            if (Reject)
                return Task.FromResult(Result(0, false, PushRejectedReason.ForeignRecipient));

            var key = $"{pushScope.ChannelKey}:{correlationId}";
            var recipient = recipients[0];
            if (!Transport.TryGetValue(key, out var original))
            {
                original = (Guid.NewGuid(), recipient);
                Transport.Add(key, original);
            }
            else if (!string.Equals(original.Recipient, recipient, StringComparison.Ordinal))
                return Task.FromResult(Result(0, false, PushRejectedReason.PayloadConflict));

            if (Unknown)
                return Task.FromResult(Result(0, true, PushRejectedReason.None,
                    new SendBatchSummary(original.Id, 1, SendRecordOutcome.Uncertain)));

            OnAccepted?.Invoke();
            return Task.FromResult(Result(1, false, PushRejectedReason.None,
                new SendBatchSummary(original.Id, 1, SendRecordOutcome.Accepted)));
        }

        /// <summary>與 F5 測試回執型別共用組裝行為，測試不動正式閘道的可見性。</summary>
        private static LinePushGatewayResult Result(int accepted, bool unknown, PushRejectedReason rejected, params SendBatchSummary[] batches) =>
            (LinePushGatewayResult)GatewayResult.Invoke([accepted, unknown, rejected, batches]);
    }

    /// <summary>只在本測試記錄合成 LINE 位址與呼叫，在測試結束後回收。</summary>
    private sealed record PushCall(PushScope Scope, string To, ISendMessage Message, MessageCategory Category, string Key);
}
