/*
檔案整體說明
目的與定位：離線驗證 M1 四租戶編排和 F12 固定輸入，涵蓋第一筆 D365 寫入前的完整前置。
主要功能與流程：真 F12 parser 與可落盤的合成清冊模擬四個核定租戶，依序比較兩方基線、核定配發與正式主鍵。第二個租戶故障或既有清冊時驗證後續零寫入；部分建立及部分清理中斷後，驗證只依當輪確認清冊續行並回到基線。
使用邊界與維護：沒有真實 LINE、D365 或可連線憑據。各案例獨占合成會員和暫存目錄，搭配完整等待的委派。測試結束只釋放本案例自有路徑。
驗證方式：正式入口須在開啟 SDK 或保存基線前拒絕已釋放或其他包的合成鎖租約，以及缺少專屬 SQL 設定。斷言四碼預檢先於任何建立、進入 F12 前已有基線與清理意圖、只有 c001 設管理員、c002 不預先綁手機、兩個 b 碼各用好管家身分。注入已確認建立後取消、清理半途失敗及原基線不符，檢查可續清理且不重做已完成項目。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護 M1 四租戶寫入前置、順序協議與跨產品身分隔離。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1TenantSetupTests
{
    private const string ShepherdPhone = "U00000000000000000000000000000001";
    private const string ButlerPhone = "U00000000000000000000000000000002";

    /// <summary>用真 F12 parser 讀實際將執行的引數，核對四筆身份、判斷和凍結順序。</summary>
    [Fact]
    public async Task EntirePlanPreflight_PrecedesFirstWrite()
    {
        using var test = new Fixture();
        var result = await test.ExecuteAsync();

        Assert.Equal("c001,c002,b001,b002", string.Join(',', result.Select(x => x.Code)));
        Assert.Equal("pre:c001,pre:c002,pre:b001,pre:b002,run:c001,read:c001,run:c002,read:c002," +
            "run:b001,read:b001,run:b002,read:b002", string.Join(',', test.Sequence));
        Assert.Equal("2012804957,2012804957,2000000001,2000000001",
            string.Join(',', test.Commands.Select(x => x.ExpectedChannel)));
        Assert.Equal(ShepherdPhone, Assert.Single(test.Commands[0].Admins));
        Assert.Empty(test.Commands[0].Members);
        Assert.Empty(test.Commands[1].Admins);
        Assert.Empty(test.Commands[1].Members);
        Assert.All(test.Commands.Skip(2), command =>
        {
            Assert.Empty(command.Admins);
            Assert.Equal(ButlerPhone, Assert.Single(command.Members));
        });
        foreach (var path in Directory.EnumerateFiles(test.Root, "*.json"))
        {
            var body = File.ReadAllText(path);
            Assert.DoesNotContain(ShepherdPhone, body, StringComparison.Ordinal);
            Assert.DoesNotContain(ButlerPhone, body, StringComparison.Ordinal);
        }
    }

    /// <summary>清理只接受同次四份已確認清冊；換租戶、錯回合、組織改變或收據破損將在進入 F12 前拒絕。</summary>
    [Theory]
    [InlineData("complete")]
    [InlineData("replacement")]
    [InlineData("wrong-run")]
    [InlineData("wrong-id")]
    [InlineData("extra-field")]
    public async Task CleanupBinding_RequiresSameFourManifests(string fault)
    {
        using var test = new Fixture();
        await test.ExecuteAsync();

        if (fault == "complete")
            test.VerifyCleanupBinding(fault);
        else
            Assert.Throws<InvalidDataException>(() => test.VerifyCleanupBinding(fault));
    }

    /// <summary>先驗原四份清冊及基線。F12 任何失敗或清理後基線不同時，保留意圖且不發布成功收據。</summary>
    [Theory]
    [InlineData("cleanup-complete", "b002,b001,c002,c001", true)]
    [InlineData("cleanup-b001", "b002,b001", false)]
    [InlineData("cleanup-retained", "b002", false)]
    [InlineData("cleanup-drift", "b002,b001,c002,c001", false)]
    [InlineData("cleanup-no-baseline", "", false)]
    public async Task CleanupSequence_VerifiesF12AndThenBothBaselines(string fault, string order, bool passes)
    {
        using var test = new Fixture();
        await test.ExecuteAsync();
        if (passes)
            await test.RunCleanupAsync(fault);
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => test.RunCleanupAsync(fault));
        Assert.Equal(order, string.Join(',', test.Cleaned));
        Assert.Equal(passes, Directory.EnumerateFiles(test.Root, "*.f12-cleanup-after.json").Any());
        Assert.Equal(fault != "cleanup-no-baseline", Directory.EnumerateFiles(test.Root, "*.f12-cleanup-intent.json").Any());
    }

    /// <summary>第二個 F12 建立已確認後發生晚到取消，寫前範圍仍可精確清理已建立子集並驗回雙組織基線。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateCancellationAfterConfirmedCreate_CanCleanupPartialSetup(bool commandThrows)
    {
        using var cancellation = new CancellationTokenSource();
        using var test = new Fixture(commandThrows ? "throw-cancel:c002" : "cancel:c002", cancellation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => test.ExecuteAsync(cancellation.Token));

        Assert.Equal("c001,c002", string.Join(',', test.Commands.Select(command => command.Code)));
        Assert.Single(Directory.GetFiles(test.Root, "*.f12-cleanup-binding.json"));
        await test.RunCleanupAsync("cleanup-complete");

        Assert.Equal("c002,c001", string.Join(',', test.Cleaned));
        Assert.Single(Directory.GetFiles(test.Root, "*.f12-cleanup-after.json"));
    }

    /// <summary>清理在 b001 失敗後重跑同一意圖，略過已移除清冊的 b002，續清剩餘範圍並完成基線讀回。</summary>
    [Fact]
    public async Task CleanupFailure_ResumesWithoutRepeatingCompletedTenant()
    {
        using var test = new Fixture();
        await test.ExecuteAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => test.RunCleanupAsync("cleanup-b001"));
        Assert.Equal("b002,b001", string.Join(',', test.Cleaned));
        Assert.Single(Directory.GetFiles(test.Root, "*.f12-cleanup-intent.json"));

        await test.RunCleanupAsync("cleanup-complete");

        Assert.Equal("b002,b001,b001,c002,c001", string.Join(',', test.Cleaned));
        Assert.Equal("b002", Assert.Single(test.AbsenceChecked));
        Assert.Single(Directory.GetFiles(test.Root, "*.f12-cleanup-after.json"));
    }

    /// <summary>只有固定代碼的清冊不構成本輪所有權；缺少正式鍵綁定時任何清理委派均不得執行。</summary>
    [Fact]
    public async Task Cleanup_RejectsManifestWithoutRunBinding()
    {
        using var test = new Fixture();
        await test.ExecuteAsync();
        File.Delete(Assert.Single(Directory.GetFiles(test.Root, "*.f12-cleanup-binding-b002.json")));

        await Assert.ThrowsAsync<InvalidDataException>(() => test.RunCleanupAsync("cleanup-complete"));

        Assert.Empty(test.Cleaned);
        Assert.Empty(test.AbsenceChecked);
    }

    /// <summary>模擬 F12 已確認提交但程序未寫出確認收據；只有交易前已保存同一正式列鍵時才可清理。</summary>
    [Fact]
    public async Task Cleanup_RecoversConfirmedManifestFromPreSubmitKeys()
    {
        using var test = new Fixture("pre-submit-evidence");
        await test.ExecuteAsync();
        File.Delete(Assert.Single(Directory.GetFiles(test.Root, "*.f12-cleanup-binding-b002.json")));

        await test.RunCleanupAsync("cleanup-complete");

        Assert.Equal("b002,b001,c002,c001", string.Join(',', test.Cleaned));
        Assert.Single(Directory.GetFiles(test.Root, "*.f12-cleanup-after.json"));
    }

    /// <summary>第三筆清冊若在寫前證據前或交易結果未知時中斷，仍清理前兩筆已確認租戶，並保留第三筆不宣稱成功。</summary>
    [Theory]
    [InlineData("unbound-unknown:b001")]
    [InlineData("bound-unknown:b001")]
    public async Task Cleanup_UnresolvedCreateDoesNotBlockConfirmedTenants(string fault)
    {
        using var test = new Fixture(fault);
        await Assert.ThrowsAsync<InvalidDataException>(() => test.ExecuteAsync());

        await Assert.ThrowsAsync<InvalidDataException>(() => test.RunCleanupAsync("cleanup-complete"));

        Assert.Equal("c002,c001", string.Join(',', test.Cleaned));
        Assert.Equal(TestTenantCreationOutcome.Unknown, TestTenantManifest.Load(test.Root, "construction", "b001").CreationOutcome);
        Assert.Empty(Directory.GetFiles(test.Root, "*.f12-cleanup-after.json"));
    }

    /// <summary>只有交易送出前證據而沒有 F12 清冊或已確認結果時，不能靠一次遠端查無判定未知交易已結束。</summary>
    [Fact]
    public async Task Cleanup_MissingUnknownManifestDoesNotTreatSubmissionAsSettled()
    {
        using var test = new Fixture("bound-unknown:b001");
        await Assert.ThrowsAsync<InvalidDataException>(() => test.ExecuteAsync());
        File.Delete(Path.Combine(test.Root, "test-tenants", "b001.json"));

        await Assert.ThrowsAsync<InvalidDataException>(() => test.RunCleanupAsync("cleanup-complete"));

        Assert.Equal("c002,c001", string.Join(',', test.Cleaned));
        Assert.Empty(test.AbsenceChecked);
        Assert.Empty(Directory.GetFiles(test.Root, "*.f12-cleanup-after.json"));
    }

    /// <summary>初次要求的正式列鍵必須符合 F12 已落檔清冊；異常時不得執行寫前證據或把不相符交易交給 SDK。</summary>
    [Theory]
    [InlineData("complete", true)]
    [InlineData("missing", false)]
    [InlineData("replacement", false)]
    [InlineData("duplicate", false)]
    public void RecordBeforeSubmit_RequiresExactTransactionKeys(string fault, bool accepted)
    {
        var account = Guid.NewGuid();
        var allocation = Guid.NewGuid();
        var manifest = TestTenantManifest.Create("goodshepherd20", "GoodShepherd2", "c001",
            [new("account", account), new("new_slotrequest", allocation)]);
        var requests = new OrganizationRequestCollection { new CreateRequest { Target = new Entity("account", account) } };
        if (fault != "missing")
        {
            var second = fault == "duplicate" ? new Entity("account", account) :
                new Entity("new_slotrequest", fault == "replacement" ? Guid.NewGuid() : allocation);
            requests.Add(new CreateRequest { Target = second });
        }
        var transaction = new ExecuteTransactionRequest { Requests = requests, ReturnResponses = true };
        var calls = 0;
        if (accepted)
            M1TenantSetup.RecordBeforeSubmit(transaction, manifest, "GoodShepherd2", () => calls++);
        else
            Assert.Throws<InvalidDataException>(() => M1TenantSetup.RecordBeforeSubmit(transaction, manifest, "GoodShepherd2", () => calls++));
        Assert.Equal(accepted ? 1 : 0, calls);
    }

    /// <summary>即使本機清冊消失，遠端原正式鍵未證明查無前不略過，也不發布清理成功。</summary>
    [Fact]
    public async Task Cleanup_MissingManifestWithRemoteRows_DoesNotPublishSuccess()
    {
        using var test = new Fixture();
        await test.ExecuteAsync();
        File.Delete(Path.Combine(test.Root, "test-tenants", "b002.json"));

        await Assert.ThrowsAsync<InvalidDataException>(() => test.RunCleanupAsync("cleanup-absence-unconfirmed"));

        Assert.Equal("b002", Assert.Single(test.AbsenceChecked));
        Assert.Empty(test.Cleaned);
        Assert.Empty(Directory.GetFiles(test.Root, "*.f12-cleanup-after.json"));
    }

    /// <summary>任一租戶預檢異常，或已建立後的第二筆讀回故障，均阻止後續寫入並保全原始收據。</summary>
    [Theory]
    [InlineData("pre:b002", 0)]
    [InlineData("read:c002", 2)]
    public async Task ScopeOrReadbackFailure_StopsAtKnownBoundary(string fault, int attempted)
    {
        using var test = new Fixture(fault);
        await Assert.ThrowsAsync<InvalidDataException>(() => test.ExecuteAsync());
        Assert.Equal(attempted, test.Commands.Count);
        if (attempted == 0)
            Assert.Empty(Directory.GetFiles(test.Root, "*.baseline-before.json"));
        else
        {
            Assert.Single(Directory.GetFiles(test.Root, "*.baseline-before.json"));
            await Assert.ThrowsAnyAsync<IOException>(() => test.ExecuteAsync());
            Assert.Equal(attempted, test.Commands.Count);
        }
    }

    /// <summary>只有好牧人設定時，正式 F12 組合入口須在任何組織連線或基線落檔前拒絕。</summary>
    [Fact]
    public async Task F12Entry_RequiresGoodButlerSqlBeforeConnectingOrCreating()
    {
        using var test = new Fixture();
        using var settings = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
            [new("TestTenants:Products:GoodShepherd2:SchedulingConnectionString", "synthetic")]).Build();
        await using var diagnostics = new ExceptionDiagnostics(test.Root, outputOptions: new(false, false));
        var connector = new UnexpectedConnection();

        using var window = test.OpenWindow(forM1: true);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => test.ExecuteF12Async(connector, settings, diagnostics, window));

        Assert.Equal("M1 GoodButler requires its approved F12 Scheduling configuration.", failure.Message);
        Assert.Empty(Directory.GetFiles(test.Root, "*.baseline-before.json"));
    }

    /// <summary>即使 F5 三鎖齊備或 M1 物件存在，錯包與已關閉的租約都不能抵達 SQL 或 D365。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task F12Entry_RefusesWrongOrClosedWindowBeforeAnyPreflight(bool closedM1)
    {
        using var test = new Fixture();
        using var settings = (ConfigurationRoot)new ConfigurationBuilder().Build();
        await using var diagnostics = new ExceptionDiagnostics(test.Root, outputOptions: new(false, false));
        using var window = test.OpenWindow(forM1: closedM1);
        if (closedM1)
            window.Dispose();

        var failure = await Assert.ThrowsAsync<InvalidDataException>(() =>
            test.ExecuteF12Async(new UnexpectedConnection(), settings, diagnostics, window));

        Assert.Equal("M1 live environment lock preflight failed.", failure.Message);
        Assert.Empty(Directory.GetFiles(test.Root, "*.baseline-before.json"));
    }

    /// <summary>離線案例不得開啟任何 SDK 租約。若入場檢查順序錯誤，立即回傳可識別的失敗。</summary>
    private sealed class UnexpectedConnection : IOrganizationConnector
    {
        /// <summary>連線若發生就讓本案失敗，沒有真實帳密或 SDK 資源。</summary>
        public OrganizationLease Connect(string organization) => throw new InvalidOperationException("SDK must not connect before SQL preflight.");
    }

    /// <summary>由單一測試擁有合成基線、正式身份與本機 F12 清冊，無真實 I/O 呼叫。</summary>
    private sealed class Fixture(string? fault = null, CancellationTokenSource? cancellation = null) : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("speechmessage-m1-tenant-setup-");
        private readonly Guid run = Guid.NewGuid();
        private readonly M1CleanupBaseline shepherd = new("goodshepherd20", Guid.NewGuid(), "2012804957", 0, 0, 120, 0, 0, 0, 0, 0);
        private readonly M1CleanupBaseline butler = new("construction", Guid.NewGuid(), "2000000001", 0, 0, 120, 0, 0, 0, 0, 0);

        /// <summary>整次測試唯一且已核定本地的證據根。</summary>
        internal string Root => directory.FullName;

        /// <summary>保存當次已完成的委派順序，無跨案例共享。</summary>
        internal List<string> Sequence { get; } = [];

        /// <summary>以部署正式解析器取得的固定引數，合成手機值僅在案例生命週期內保存。</summary>
        internal List<TestTenantCommand> Commands { get; } = [];

        /// <summary>接上本案的三個同步合成委派，待編排排空才移除檔案。</summary>
        internal Task<TestTenantManifest[]> ExecuteAsync(CancellationToken ct = default) => M1TenantSetup.RunAsync(Root, Root, run, shepherd, butler, ShepherdPhone, ButlerPhone,
            RequireUnusedAsync, CreateAsync, VerifyAsync, ct);

        /// <summary>從正式組合入口重用測試組織清單，僅借用離線設定與會主動拒絕的 SDK 接縫。</summary>
        internal Task<TestTenantManifest[]> ExecuteF12Async(IOrganizationConnector connector, IConfiguration settings,
            ExceptionDiagnostics diagnostics, F5PushLiveLockLease window) =>
            M1TenantSetup.RunF12Async(Root, run, shepherd, butler, ShepherdPhone, ButlerPhone,
                OrganizationCatalog.LoadDefault(), connector, settings, diagnostics, window, CancellationToken.None);

        /// <summary>以本案專屬目錄建立三把合成鎖，由呼叫端持租約至 awaited 操作排空；不接觸 ProgramData。</summary>
        internal F5PushLiveLockLease OpenWindow(bool forM1)
        {
            var package = forM1 ? "M1" : "F5";
            foreach (var resource in new[] { "d365", "sql", "line" })
            {
                File.WriteAllText(Path.Combine(Root, $"test-env-{resource}.lock"),
                    $"lane=A wp={package} start=2026-11-30T20:00:00.0000000+08:00");
            }

            return forM1 ? F5PushLiveLockLease.AcquireM1FromDirectory(Root) :
                F5PushLiveLockLease.AcquireFromDirectory(Root);
        }

        /// <summary>只記已進入正式清理命令接縫的測試代碼。</summary>
        internal List<string> Cleaned { get; } = [];

        /// <summary>記錄哪個已綁定正式清冊進入獨立查無驗證，不保存任何外部租約。</summary>
        internal List<string> AbsenceChecked { get; } = [];

        /// <summary>用真 F12 parser 驗清理引數，模擬收尾故障、清冊殘留或不同組織基線。</summary>
        internal Task RunCleanupAsync(string fault)
        {
            if (fault == "cleanup-no-baseline")
                File.Delete(Path.Combine(Root, run.ToString("N") + ".baseline-before.json"));

            return M1TenantSetup.CleanupAsync(Root, Root, run, shepherd, butler, ExecuteCleanup, RequireAbsent, ReadAfter, CancellationToken.None);

            Task ExecuteCleanup(string[] args, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                var command = TestTenantCli.Parse(args);
                Assert.Equal("cleanup", command.Operation);
                Assert.Single(Directory.GetFiles(Root, "*.f12-cleanup-intent.json"));
                Assert.Equal(command.Code[0] == 'b' ? "GoodButler" : "GoodShepherd2", command.Product);
                Cleaned.Add(command.Code);
                if (fault == "cleanup-b001" && command.Code == "b001")
                    throw new InvalidDataException("Synthetic F12 cleanup failure.");
                if (fault != "cleanup-retained")
                    File.Delete(Path.Combine(Root, "test-tenants", command.Code + ".json"));
                return Task.CompletedTask;
            }

            Task RequireAbsent(M1TenantCleanupBinding.Entry original, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Assert.Equal(run, original.Run);
                Assert.Contains(original.Keys, key => key.Entity == "account" && key.Id == original.TenantId);
                AbsenceChecked.Add(original.Code);
                return fault == "cleanup-absence-unconfirmed"
                    ? Task.FromException(new InvalidDataException("Synthetic original rows still present."))
                    : Task.CompletedTask;
            }

            Task<(M1CleanupBaseline Shepherd, M1CleanupBaseline Butler)> ReadAfter(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Assert.Empty(Directory.GetFiles(Path.Combine(Root, "test-tenants"), "*.json"));
                return Task.FromResult((shepherd, fault == "cleanup-drift" ? butler with { Menus = 1 } : butler));
            }
        }

        /// <summary>注入清冊或回合變動後，經正式清理範圍讀回拒絕。</summary>
        internal void VerifyCleanupBinding(string fault)
        {
            if (fault == "replacement")
            {
                var manifest = Path.Combine(Root, "test-tenants", "b002.json");
                var original = File.ReadAllText(manifest);
                var id = TestTenantManifest.Load(Root, butler.Organization, "b002").TenantId.ToString("D");
                File.WriteAllText(manifest, original.Replace(id, Guid.NewGuid().ToString("D"), StringComparison.Ordinal));
            }
            if (fault == "extra-field")
            {
                var path = Path.Combine(Root, run.ToString("N") + ".f12-cleanup-binding.json");
                var original = File.ReadAllText(path).TrimEnd();
                File.WriteAllText(path, original[..^1] + ", \"unexpected\": 42}");
            }
            M1TenantCleanupBinding.Verify(Root, Root, fault == "wrong-run" ? Guid.NewGuid() : run,
                fault == "wrong-id" ? shepherd with { OrganizationId = Guid.NewGuid() } : shepherd, butler);
        }

        /// <summary>逐案確認目標是核定測試組織，可在最後一筆預檢注入衝突。</summary>
        private Task RequireUnusedAsync(string organization, string code, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(code[0] == 'c' ? shepherd.Organization : butler.Organization, organization);
            return Observe("pre:" + code);
        }

        /// <summary>使用真 F12 parser 認證測試引數並原子寫入純合成正式主鍵。</summary>
        private async Task CreateAsync(string[] args, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Single(Directory.GetFiles(Root, "*.baseline-before.json"));
            Assert.Single(Directory.GetFiles(Root, "*.f12-cleanup-binding.json"));
            var command = TestTenantCli.Parse(args);
            Commands.Add(command);
            await Observe("run:" + command.Code);
            var records = new List<TestTenantRecordId>
            {
                new("account", Guid.NewGuid()), new("new_slotrequest", Guid.NewGuid())
            };
            if (command.Code != "c002") records.Add(new("contact", Guid.NewGuid()));
            var manifest = TestTenantManifest.Create(command.Organization, command.Product, command.Code, records);
            _ = manifest.Save(Root, ct);
            if (fault == "unbound-unknown:" + command.Code || fault == "bound-unknown:" + command.Code)
            {
                if (fault == "bound-unknown:" + command.Code)
                    M1TenantCleanupBinding.RecordSubmission(Root, run, shepherd, butler, manifest);
                throw new InvalidDataException("Synthetic F12 submit outcome unavailable.");
            }
            if (fault == "pre-submit-evidence")
                M1TenantCleanupBinding.RecordSubmission(Root, run, shepherd, butler, manifest);
            _ = manifest.RecordCreationOutcome(Root, TestTenantCreationOutcome.Confirmed);
            if (fault == "cancel:" + command.Code) cancellation?.Cancel();
            if (fault == "throw-cancel:" + command.Code)
            {
                cancellation?.Cancel();
                ct.ThrowIfCancellationRequested();
            }
        }

        /// <summary>以收據解析本輪清冊，在已確認後模擬獨立查詢或讀回拒絕。</summary>
        private Task VerifyAsync(TestTenantManifest manifest, string expectedChannel, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Contains(Commands, item => item.Code == manifest.Code && item.Organization == manifest.Organization &&
                item.ExpectedChannel == expectedChannel);
            return Observe("read:" + manifest.Code);
        }

        /// <summary>只有當次測試注入的固定故障才拒絕，保留精確步驟供斷言。</summary>
        private Task Observe(string next)
        {
            Sequence.Add(next);
            if (next == fault) throw new InvalidDataException("Synthetic preflight or allocation failure.");
            return Task.CompletedTask;
        }

        /// <summary>所有同步合成工作均已完成，只清除目前案例建立的暫存根。</summary>
        public void Dispose() => directory.Delete(recursive: true);
    }
}
