/*
檔案整體說明
目的與定位：驗證 F3 目錄可從網站實際使用的 OnPremiseClient 取得組織身分與中繼資料，並保留例外、取消與租約排空契約。
主要功能與流程：建立型別真實但通訊與 SDK 呼叫皆為合成的 IFD client，正常路徑核對操作後還原 timeout；取消路徑以閘門模擬 WCF Abort 後尚未返回的呼叫。
使用邊界與維護：每案獨立擁有替身、通訊閘門和租約記錄；沒有網路、秘密或靜態可變測試資料。關閉測試於 finally 開放閘門，外層確認呼叫退出後才釋放租約。
決定性斷言：WhoAmI 身分吻合才能讀，取消只觸發一個 Abort，未排空前不歸還，最終只標失效及歸還一次。合成通訊不能代替 D365 9.1 實機。
*/
using System.Reflection;
using System.Runtime.CompilerServices;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using PowerPlatform.Dataverse.Client;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace ToolUtility.Tests.Channels;

/// <summary>在不使用外部 D365 的情況核對兩個 IFD 借用生命週期。</summary>
public sealed class OnPremiseChannelDirectoryTests
{
    /// <summary>正常 IFD 路徑完成組織檢查與查詢，保留舊有 timeout，依現行池契約正常歸還一次。</summary>
    [Fact]
    public async Task IFD_ReadVerifiesIdentityAndRestoresLeaseTimeout()
    {
        var fixture = new Fixture();
        await using (var lease = await fixture.Source.OpenAsync(CancellationToken.None))
            Assert.Empty(await lease.ReadAsync(false, CancellationToken.None));

        Assert.Equal(TimeSpan.FromMinutes(2), fixture.Transport.Object.OperationTimeout);
        fixture.Transport.Verify(channel => channel.Abort(), Times.Never);
        fixture.Lease.Verify(lease => lease.MarkFaulted(), Times.Never);
        fixture.Lease.Verify(lease => lease.Dispose(), Times.Once);
    }

    /// <summary>Abort 後放開合成呼叫前，證明讀取與關閉都仍等待；回收時不得把中斷的傳輸放回池。</summary>
    [Fact]
    public async Task IFD_CancelAbortsThenDrainsBeforeFaultedLeaseReturns()
    {
        var fixture = new Fixture();
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Client.Query = () =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Synthetic SDK did not drain.");
            throw new CommunicationObjectAbortedException();
        };

        await using var lease = await fixture.Source.OpenAsync(CancellationToken.None);
        var read = lease.ReadAsync(false, cancellation.Token);
        Task? closing = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            fixture.Transport.Verify(channel => channel.Abort(), Times.Once);
            closing = lease.DisposeAsync().AsTask();
            Assert.False(read.IsCompleted);
            Assert.False(closing.IsCompleted);
            fixture.Lease.Verify(value => value.Dispose(), Times.Never);
        }
        finally
        {
            release.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
            if (closing is not null) await closing;
        }
        fixture.Lease.Verify(value => value.MarkFaulted(), Times.Once);
        fixture.Lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>設定重用的初始 timeout、空結果及一次性合成租約；無須開啟現有 WCF 組合根。</summary>
    private sealed class Fixture
    {
        internal readonly Mock<IContextChannel> Transport = new();
        internal readonly Mock<IClientLease> Lease = new();
        internal readonly Client Client;
        internal readonly DataverseChannelDirectorySource Source;

        /// <summary>將測試擁有的通訊通道注入真 OnPremiseClient 型別；呼叫不會觸發其真實認證建構式。</summary>
        internal Fixture()
        {
            var organization = Guid.NewGuid();
            Client = (Client)RuntimeHelpers.GetUninitializedObject(typeof(Client));
            Client.Organization = organization;
            Client.Query = () => new EntityCollection();
            Transport.SetupProperty(channel => channel.OperationTimeout, TimeSpan.FromMinutes(2));
            typeof(OnPremiseClient).GetField("_service", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Client, Transport.As<IOrganizationService>().Object);
            Lease.SetupGet(value => value.Service).Returns(Client);
            Source = new DataverseChannelDirectorySource("GoodShepherd2", organization, _ => Lease.Object,
                Mock.Of<IChannelDiagnostics>());
        }
    }

    /// <summary>提供同步 SDK 回應與測試閘門。WCF timeout 和 Abort 仍經由 OnPremiseClient 的真實程式碼處理。</summary>
    private sealed class Client() : OnPremiseClient("https://unused.invalid")
    {
        internal Guid Organization;
        internal Func<EntityCollection> Query = null!;

        /// <summary>只接受本案 WhoAmI，回覆由本案持有的組織識別。</summary>
        public override OrganizationResponse Execute(OrganizationRequest request)
        {
            Assert.IsType<WhoAmIRequest>(request);
            var response = new WhoAmIResponse();
            response.Results["OrganizationId"] = Organization;
            return response;
        }

        /// <summary>委派本案合成查詢，不儲存 QueryExpression 或執行背景工作。</summary>
        public override EntityCollection RetrieveMultiple(QueryBase query) => Query();
    }
}
