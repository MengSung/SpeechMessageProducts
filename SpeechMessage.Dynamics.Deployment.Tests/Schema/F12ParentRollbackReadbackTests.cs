/*
 * 檔案整體說明
 *
 * 目的與定位：保護 F12 父動作註冊後的五動詞回滾驗收歸屬及取證時序。
 * 主要功能與流程：每案用獨立的合成註冊、核准及快照，正常向量驗等值基線，故障向量替換單一證據。
 * 決定性斷言：同一資料列名不能掩蓋錯註冊圖、API 主鍵、原案、回合或操作；重複 correlation、
 * 不完整讀回、共用執行租約及資源漂移均應使整輪失敗。
 * 使用邊界與維護：每個向量只持有當次拆離值，無外部連線、檔案、程序或待清理資源。實機回滾須另驗。
 */
using System;
using System.IO;
using System.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Preflight = SpeechMessage.Dynamics.Deployment.Schema.F12ParentDeploymentPreflight;
using Readback = SpeechMessage.Dynamics.Deployment.Schema.F12ParentRollbackReadback;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>只用可重現的合成回執驗證比對規則，避免任何作用於實際 D365 的行為。</summary>
public sealed class F12ParentRollbackReadbackTests
{
    /// <summary>五個核定原案的正式 API、根管線及不同租約前後等值快照構成完整回合。</summary>
    [Fact]
    public void CompleteIndependentEvidenceMatchesRegistration()
    {
        var (registration, runtime, round, items) = Fixture();

        Readback.Verify(registration, runtime, round, items.Reverse().ToArray());
    }

    /// <summary>每個故障只破壞一條關聯，確認形狀合法但無關的回執也會被拒絕。</summary>
    [Theory]
    [InlineData("other graph", "action scope")]
    [InlineData("other observation", "action scope")]
    [InlineData("other clock", "action scope")]
    [InlineData("unverified clock", "action scope")]
    [InlineData("other round", "action scope")]
    [InlineData("other api", "action scope")]
    [InlineData("other application", "action scope")]
    [InlineData("other application version", "action scope")]
    [InlineData("other tenant code", "action scope")]
    [InlineData("other operation", "action scope")]
    [InlineData("other readback scope", "independent rollback readback")]
    [InlineData("other readback organization", "independent rollback readback")]
    [InlineData("shared execution lease", "independent rollback readback")]
    [InlineData("missing readback", "independent rollback readback")]
    [InlineData("incomplete readback", "independent rollback readback")]
    [InlineData("readback before failure", "independent rollback readback")]
    [InlineData("resource drift", "independent rollback readback")]
    [InlineData("no injected fault", "independent rollback readback")]
    [InlineData("duplicate correlation", "transaction witnesses")]
    [InlineData("child correlation drift", "child account transaction")]
    [InlineData("missing action", "action coverage")]
    public void RejectsReusedOrIncompleteEvidence(string fault, string expected)
    {
        var (registration, runtime, round, items) = Fixture();
        int index = Array.FindIndex(items, item => item.Scope.Action == "new_F12CreateReservedAccount");
        var original = items[index];
        items[index] = fault switch
        {
            "other graph" => original with { Execution = original.Execution with { GraphSha256 = new string('F', 64) } },
            "other observation" => original with { Execution = original.Execution with { RegistrationObservationId = Guid.NewGuid() } },
            "other clock" => original with { Execution = original.Execution with { ClockAuthorityId = Guid.NewGuid() } },
            "unverified clock" => original with { Execution = original.Execution with { IndependentClockVerified = false } },
            "other round" => original with { RoundId = Guid.NewGuid() },
            "other api" => original with { Scope = original.Scope with { CustomApiId = Guid.NewGuid() } },
            "other application" => original with { Scope = original.Scope with { ApplicationId = Guid.NewGuid() } },
            "other application version" => original with { Scope = original.Scope with { ApplicationVersion = "18" } },
            "other tenant code" => original with { Scope = original.Scope with { TenantCode = "g102" } },
            "other operation" => original with { Scope = original.Scope with { OperationId = Guid.NewGuid() } },
            "other readback scope" => original with { After = original.After with { Scope = items[0].Scope } },
            "other readback organization" => original with { After = original.After with { OrganizationId = Guid.NewGuid() } },
            "shared execution lease" => original with { After = original.After with { LeaseId = items[0].ExecutionLeaseId } },
            "missing readback" => original with { After = null! },
            "incomplete readback" => original with { After = original.After with { Complete = false } },
            "readback before failure" => original with { After = original.After with { ObservedUtc = original.FailedUtc } },
            "resource drift" => original with { After = original.After with { ResourceSha256 = new string('F', 64) } },
            "no injected fault" => original with { InjectedFaultObserved = false },
            "duplicate correlation" => original with { Pipeline = original.Pipeline with { CorrelationId = items[0].Pipeline.CorrelationId } },
            "child correlation drift" => original with { Pipeline = original.Pipeline with { AccountCreateCorrelationId = Guid.NewGuid() } },
            "missing action" => items[0],
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };

        var error = Assert.Throws<InvalidDataException>(() => Readback.Verify(registration, runtime, round, items));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    /// <summary>核准來源不得將另一個同名父列指定為驗收對象；即使故障與快照全部改指該列也須拒絕。</summary>
    [Fact]
    public void RejectsWrongCustomApiEvenWhenApprovalAndAllEvidenceAgree()
    {
        var (registration, runtime, round, items) = Fixture();
        var original = items[0];
        var scope = original.Scope with { CustomApiId = Guid.NewGuid() };
        round = round with { Actions = [scope, .. round.Actions.Skip(1)] };
        items[0] = original with { Scope = scope, Before = original.Before with { Scope = scope }, After = original.After with { Scope = scope } };

        var error = Assert.Throws<InvalidDataException>(() => Readback.Verify(registration, runtime, round, items));
        Assert.Contains("action scope", error.Message, StringComparison.Ordinal);
    }

    /// <summary>建出精確五動詞與獨立租約的正常對照。每案各自產生識別，無跨案快取、共用登入或外部狀態。</summary>
    private static (Readback.Registration, Preflight.ApprovedRuntime, Readback.ApprovedRound, Readback.Evidence[]) Fixture()
    {
        var candidate = F12ParentActionDeployment.Candidate();
        var registeredAt = new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero);
        var target = new Preflight.Target(candidate.Organization, candidate.OrganizationId, candidate.OrganizationId,
            new Version(9, 1, 49, 13), Guid.NewGuid());
        var runtime = new Preflight.ApprovedRuntime(Guid.NewGuid(), candidate.OrganizationId,
            new(Guid.NewGuid(), "F12ParentV2Plugin", Guid.NewGuid(), new string('A', 64)),
            new(Guid.NewGuid(), "prvF12Execute"), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var registration = new Readback.Registration(target, runtime.ApprovalId, "V2", new string('B', 64), runtime.Plugin,
            runtime.Privilege, registeredAt, new string('C', 64), new string('D', 64),
            candidate.Actions.Select(action => new Readback.RegisteredAction(action.Name, Guid.NewGuid())).ToArray());
        var round = new Readback.ApprovedRound(Guid.NewGuid(), runtime.OrganizationId, runtime.ApprovalId,
            target.ObservationId, registration.GraphSha256, runtime.ExecutorId, runtime.OperatorId, runtime.ClockAuthorityId,
            registration.Actions.Select(action => new Readback.ActionScope(action.Action, action.CustomApiId,
                Guid.NewGuid(), "17", "g101", Guid.NewGuid())).ToArray());
        var execution = new Readback.ObservedExecution(round.OrganizationId, round.RegistrationObservationId, round.GraphSha256,
            round.ExecutorId, round.OperatorId, round.ClockAuthorityId, IndependentClockVerified: true);
        var items = round.Actions.Select(scope =>
        {
            var correlation = Guid.NewGuid();
            var create = scope.Action == "new_F12CreateReservedAccount";
            var prior = new Readback.Snapshot(round.OrganizationId, round.RoundId, scope, Guid.NewGuid(),
                registeredAt.AddMinutes(1), true, new string('E', 64));
            return new Readback.Evidence(round.RoundId, scope, Guid.NewGuid(), registeredAt.AddMinutes(2), registeredAt.AddMinutes(3),
                true, execution, new(scope.Action, correlation, 30, 0, 1, false, true, create ? correlation : null, create, true),
                prior, prior with { ObservedUtc = registeredAt.AddMinutes(4) });
        }).ToArray();
        return (registration, runtime, round, items);
    }
}
