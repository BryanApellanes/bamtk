using Bam.Command;

namespace Bam.Tests.TestClasses
{
    /// <summary>
    /// A command broker over any resolver, so tests can broker through a <see cref="CompositeCommandContextResolver"/>
    /// built from resolvers they choose.
    /// </summary>
    public class ResolverCommandBroker : CommandBroker
    {
        public ResolverCommandBroker(IBrokeredCommandContextResolver resolver) : base(resolver)
        {
        }
    }
}
