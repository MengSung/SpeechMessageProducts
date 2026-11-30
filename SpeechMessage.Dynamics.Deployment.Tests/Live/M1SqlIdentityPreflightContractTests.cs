/*
檔案整體說明
目的與定位：保護 M1 獨立的雙產品 SQL 唯讀驗收入口。避免把某一產品的 SQL 入場或合成成功當成另一產品的身分證據。
主要功能與流程：以操作局部的合成組態保護專屬設定快照；注入第二份設定缺少及已取消，斷言在租用組織連線前拒絕。不同來源的同產品設定依 F12 的既有順序解析，不接受跨產品預設值。
使用邊界與維護：測試不開 SDK／SQL，不讀使用者秘密或真正憑證；記憶體組態都由案例 Dispose，沒有背景工作或共享身分。離線通過只驗證設定轉接，不能聲稱平台已實測。
*/
using System;
using System.IO;
using System.Threading;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只用合成快照驗證組合入口固定產品與設定來源，不接觸遠端。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1SqlIdentityPreflightContractTests
{
    private const string Shepherd = "TestTenants:Products:GoodShepherd2:SchedulingConnectionString";
    private const string Butler = "TestTenants:Products:GoodButler:SchedulingConnectionString";

    /// <summary>只提供好牧人與一份全域參考值時缺好管家；即使重用 SQL 伺服器也不可借設定。</summary>
    [Fact]
    public void Snapshot_MissingDedicatedButler_DoesNotSubstitute()
    {
        using var deployment = (ConfigurationRoot)new ConfigurationBuilder()
            .AddInMemoryCollection([new(Shepherd, "synthetic-Shepherd"), new("ConnectionStrings:Platform", "synthetic-Platform")])
            .Build();
        using var handoff = (ConfigurationRoot)new ConfigurationBuilder().Build();

        Assert.Throws<InvalidDataException>(
            () => M1SqlIdentityPreflightLiveTests.CaptureConfiguration(deployment, handoff, CancellationToken.None));
    }

    /// <summary>每產品由自己鍵獨立解析，部署值優先，若該鍵全缺才取交接值。</summary>
    [Fact]
    public void Snapshot_PrefersDedicatedDeploymentThenDedicatedHandoff()
    {
        using var deployment = (ConfigurationRoot)new ConfigurationBuilder()
            .AddInMemoryCollection([new(Shepherd, "synthetic-Shepherd")]).Build();
        using var handoff = (ConfigurationRoot)new ConfigurationBuilder()
            .AddInMemoryCollection([new(Shepherd, "synthetic-Wrong"), new(Butler, "synthetic-Butler")]).Build();

        using var snapshot = M1SqlIdentityPreflightLiveTests.CaptureConfiguration(deployment, handoff, CancellationToken.None);
        Assert.Equal("synthetic-Shepherd", snapshot[Shepherd]);
        Assert.Equal("synthetic-Butler", snapshot[Butler]);
    }

    /// <summary>即使配置完整，已取消也不得發布可被後續組織及 SQL 查詢程式消費的快照。</summary>
    [Fact]
    public void Snapshot_AlreadyCancelled_DoesNotPublish()
    {
        using var settings = (ConfigurationRoot)new ConfigurationBuilder()
            .AddInMemoryCollection([new(Shepherd, "synthetic-Shepherd"), new(Butler, "synthetic-Butler")]).Build();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => M1SqlIdentityPreflightLiveTests.CaptureConfiguration(settings, settings, cancellation.Token));
    }
}
