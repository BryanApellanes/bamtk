using Bam.Command;
using Bam.Shell;

namespace Bam
{
    public class CompositeCommandContextResolver : CommandContextResolver
    {
        public CompositeCommandContextResolver(IMenuManager menuManager, MenuCommandRunner menuCommandRunner, ProcessCommandRunner processCommandRunner) : this(new List<IBrokeredCommandContextResolver>() 
            {
                new MenuCommandContextResolver(menuManager, menuCommandRunner),
                new ProcessCommandContextResolver(processCommandRunner),
            })
        {
        }

        public CompositeCommandContextResolver(IList<IBrokeredCommandContextResolver> commandContextResolvers) : base()
        {
            this.CommandContextResolvers = commandContextResolvers;
        }

        protected IList<IBrokeredCommandContextResolver> CommandContextResolvers
        {
            get;
            private set;
        }

        /// <summary>
        /// Gets the context names a later resolver also offered and lost to an earlier one, as of the last
        /// <see cref="LoadContexts"/>. With the default resolvers, these are toolkit tools that a menu of the same name hides.
        /// </summary>
        public IReadOnlyList<string> ShadowedContextNames { get; private set; } = new List<string>();

        /// <summary>
        /// Loads every resolver's contexts in order. When two resolvers offer the same name, the earlier one wins (menus
        /// before toolkit tools) and the name is recorded in <see cref="ShadowedContextNames"/>. A duplicate used to throw,
        /// which left the broker with no contexts at all, so every command failed (bamtk#300).
        /// </summary>
        /// <returns>The merged contexts, keyed by name.</returns>
        public override IDictionary<string, IBrokeredCommandContext> LoadContexts()
        {
            Dictionary<string, IBrokeredCommandContext> results = new Dictionary<string, IBrokeredCommandContext>();
            List<string> shadowed = new List<string>();
            foreach(IBrokeredCommandContextResolver resolver in CommandContextResolvers)
            {
                IDictionary<string, IBrokeredCommandContext> next = resolver.LoadContexts();
                foreach (string key in next.Keys)
                {
                    if (results.ContainsKey(key))
                    {
                        shadowed.Add(key);
                        continue;
                    }
                    results.Add(key, next[key]);
                }
            }

            this.ShadowedContextNames = shadowed;
            return results;
        }
    }
}
