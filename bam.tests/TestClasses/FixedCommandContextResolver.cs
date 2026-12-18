using Bam.Command;

namespace Bam.Tests.TestClasses
{
    /// <summary>
    /// A resolver that returns the contexts it was given, for testing how resolvers are merged.
    /// </summary>
    public class FixedCommandContextResolver : CommandContextResolver
    {
        public FixedCommandContextResolver(IDictionary<string, IBrokeredCommandContext> contexts)
        {
            this.Contexts = contexts;
        }

        public IDictionary<string, IBrokeredCommandContext> Contexts { get; }

        public override IDictionary<string, IBrokeredCommandContext> LoadContexts()
        {
            return new Dictionary<string, IBrokeredCommandContext>(Contexts);
        }
    }
}
