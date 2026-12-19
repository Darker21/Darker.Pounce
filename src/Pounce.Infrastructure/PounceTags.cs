using Amazon.CDK;
using Constructs;

namespace Pounce.Infrastructure;

/// <summary>Labels everything on AWS, so it's easy to recognise in the console and to pick out in cost reports.</summary>
public static class PounceTags
{
    public static void AddTo(App app)
    {
        Tags.Of(app).Add("project", "pounce");
        // Matches the key used outside Pounce, so one cost report can compare them.
        Tags.Of(app).Add("purpose", "pounce");
        Aspects.Of(app).Add(new NameTag());
    }

    /// <summary>Names each resource after its place in the stacks, such as PounceData/Database.</summary>
    private sealed class NameTag : Amazon.JSII.Runtime.Deputy.DeputyBase, IAspect
    {
        public void Visit(IConstruct node)
        {
            // Not the stacks themselves, because AWS copies a stack's tags to everything in it.
            if (node is CfnResource && TagManager.Of(node) is { } tags) tags.SetTag("Name", NameOf(node));
        }
    }

    public static string NameOf(IConstruct node)
    {
        var path = node.Node.Path;
        return path.EndsWith("/Resource", StringComparison.Ordinal) ? path[..^"/Resource".Length] : path;
    }
}
