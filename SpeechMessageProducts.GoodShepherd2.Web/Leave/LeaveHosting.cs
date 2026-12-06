/*
 * 檔案整體說明
 * 目的與定位：按 Host 已登錄的 G3-4 權威服務組裝差勤、附件授權及保留期，不建立假的正式權威。
 * 主要功能與流程：具資料端才註冊差勤、手動停班；內嵌核定假別清冊與原子初始化權威齊備時才註冊差勤開啟命令；私有目錄由 Host 指定，附件 store 只借該可信根。
 * 使用邊界與維護：無外部連線及持久化在註冊時發生。固定部署根不可由瀏覽器選擇，缺驗證的讀寫不開啟。
 * 生命週期：DI 擁有服務，磁碟存取只在當次請求及 F4 委派工作內。組合根測試比對未配置與合成覆寫。
 */
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessageProducts.GoodShepherd.Core.Leave;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>只在權威能力齊備時新增同一 Host 的差勤服務描述子。</summary>
internal static class LeaveHosting
{
    /// <summary>組成已由部署設定授權的服務，不信任 request 輸入或向本機加入假資料端。</summary>
    internal static void Add(IServiceCollection services, string? privateRoot, string contentRoot, string? webRoot)
    {
        bool Has<T>() => services.Any(descriptor => descriptor.ServiceType == typeof(T));
        if (Has<ILeaveAuthority>())
        {
            services.TryAddSingleton<LeaveCalculator>();
            services.TryAddScoped<LeaveRequestService>();
            services.TryAddScoped<TyphoonDayService>();
        }

        if (LeaveTypeDefaults.HasEmbeddedSource && Has<ILeaveTypeDefaultAuthority>())
            services.TryAddScoped<LeaveTypeDefaults>();

        if (!string.IsNullOrWhiteSpace(privateRoot) && Has<ILeaveAttachmentGrantSource>())
            services.TryAddSingleton<IPrivateAttachmentStore>(_ =>
                new FileSystemPrivateAttachmentStore(privateRoot, contentRoot, webRoot));
        if (!Has<IPrivateAttachmentStore>()) return;
        if (Has<ILeaveAttachmentGrantSource>())
            services.TryAddScoped<LeaveAttachmentAccessService>();
        if (Has<ILeaveAttachmentRetentionStore>())
            services.TryAddScoped(provider => new AttachmentRetentionJob(provider.GetRequiredService<ILeaveAttachmentRetentionStore>(),
                provider.GetRequiredService<IPrivateAttachmentStore>(), provider.GetRequiredService<TimeProvider>().GetUtcNow));
    }
}
