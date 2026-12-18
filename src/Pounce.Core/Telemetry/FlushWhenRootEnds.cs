using System.Diagnostics;
using OpenTelemetry;

namespace Pounce.Core.Telemetry;

/// <summary>
/// Lambda freezes the app as soon as it answers, so traces must be sent before then.
/// This sends them when the outermost step ends, which is just before the answer.
/// </summary>
internal sealed class FlushWhenRootEnds(Action flush) : BaseProcessor<Activity>
{
    public override void OnEnd(Activity activity)
    {
        if (activity.Parent is null) flush();
    }
}
