using System.Diagnostics;
using OpenTelemetry;

namespace ZStack.OpenTelemetry;

// 只处理自动采集的 HTTP 跨度。应用自定义源的标签由创建方控制。
internal sealed class HttpPrivacyProcessor : BaseProcessor<Activity>
{
    public override void OnEnd(Activity activity)
    {
        if (activity.Source.Name is not ("System.Net.Http" or "Microsoft.AspNetCore"))
        {
            return;
        }

        // 即便运行时已遮盖部分查询参数，也不保留原始路径、URL、请求头或异常描述。
        foreach (var key in activity.TagObjects.Where(pair => pair.Key is not
            ("http.request.method" or "http.response.status_code" or "http.route" or
             "network.protocol.version" or "url.scheme" or "error.type")).Select(pair => pair.Key).ToArray())
        {
            activity.SetTag(key, null);
        }
        if (activity.StatusDescription is not null)
        {
            activity.SetStatus(activity.Status);
        }
    }
}
