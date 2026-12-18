using Bam.Command;
using Bam.Console;
using Bam.DependencyInjection;
using Bam.Services;
using Bam.Shell;
using Bam.Test;
using Bam.Tests.TestClasses;

namespace Bam.Tests.Unit
{
    [UnitTestMenu("CompositeCommandContextResolver should")]
    public class CompositeCommandContextResolverShould : UnitTestMenuContainer
    {
        public CompositeCommandContextResolverShould(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        [UnitTest(RunSynchronously = true)]
        public void KeepTheFirstContextForADuplicateName()
        {
            ProcessCommandRunner runner = CreateRegistry().Get<ProcessCommandRunner>();
            IBrokeredCommandContext first = Tool("bamfixture.exe", runner);
            IBrokeredCommandContext other = Tool("bamother.exe", runner);
            IBrokeredCommandContext duplicate = Tool("fixture.exe", runner);
            IBrokeredCommandContext tool = Tool("bamtool.exe", runner);
            CompositeCommandContextResolver resolver = new CompositeCommandContextResolver(new List<IBrokeredCommandContextResolver>
            {
                new FixedCommandContextResolver(new Dictionary<string, IBrokeredCommandContext> { { "fixture", first }, { "other", other } }),
                new FixedCommandContextResolver(new Dictionary<string, IBrokeredCommandContext> { { "fixture", duplicate }, { "tool", tool } })
            });

            When.A<CompositeCommandContextResolver>("keeps the first context when two resolvers offer the same name",
                resolver,
                (composite) =>
                {
                    IDictionary<string, IBrokeredCommandContext> contexts = composite.LoadContexts();
                    return new MergeOutcome(
                        contexts.Count,
                        ReferenceEquals(contexts["fixture"], first),
                        contexts.ContainsKey("other") && contexts.ContainsKey("tool"),
                        composite.ShadowedContextNames.ToList());
                })
            .TheTest
            .ShouldPass<MergeOutcome>((because, outcome) =>
            {
                because.ItsTrue("every distinct name is loaded, without throwing", outcome.Count == 3);
                because.ItsTrue("the earlier resolver's context wins the shared name", outcome.FirstWins);
                because.ItsTrue("the names only one resolver offers are kept", outcome.OthersKept);
                because.ItsTrue("the shadowed name is recorded once", outcome.Shadowed.Count == 1 && outcome.Shadowed[0] == "fixture");
            })
            .SoBeHappy()
            .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void RunAMenuCommandWhenAToolHasTheMenusName()
        {
            ServiceRegistry registry = CreateRegistry();
            ProcessCommandRunner runner = registry.Get<ProcessCommandRunner>();
            CompositeCommandContextResolver resolver = new CompositeCommandContextResolver(new List<IBrokeredCommandContextResolver>
            {
                new MenuCommandContextResolver(registry.Get<IMenuManager>(), registry.Get<MenuCommandRunner>()),
                new FixedCommandContextResolver(new Dictionary<string, IBrokeredCommandContext>
                {
                    { "fixture", Tool("bamfixture.exe", runner) },
                    { "tool", Tool("bamtool.exe", runner) }
                })
            });

            When.A<ICommandBroker>("brokers the menu command when a toolkit tool shares the menu's name",
                new ResolverCommandBroker(resolver),
                (broker) =>
                {
                    IBrokeredCommandResult result = broker.BrokerCommand(new string[] { "fixture", "another" });
                    return new BrokerOutcome(
                        broker.CommandContexts != null,
                        result.Success,
                        broker.CommandContexts?.ContainsKey("tool") ?? false,
                        resolver.ShadowedContextNames.Contains("fixture"));
                })
            .TheTest
            .ShouldPass<BrokerOutcome>((because, outcome) =>
            {
                because.ItsTrue("the broker loaded its contexts (a duplicate used to leave them null)", outcome.ContextsLoaded);
                because.ItsTrue("the menu command ran", outcome.MenuCommandSucceeded);
                because.ItsTrue("the other tools are still reachable", outcome.OtherToolReachable);
                because.ItsTrue("the hidden tool is recorded as shadowed", outcome.ToolShadowed);
            })
            .SoBeHappy()
            .UnlessItFailed();
        }

        private static IBrokeredCommandContext Tool(string fileName, ProcessCommandRunner runner)
        {
            return new ProcessCommandContext(new FileInfo(Path.Combine(Path.GetTempPath(), fileName)), runner);
        }

        private static ServiceRegistry CreateRegistry()
        {
            MenuSpecs.LoadList = new MenuSpecs[] { new MenuSpecs(typeof(DispatchFixtureMenu), typeof(ConsoleCommandAttribute)) };

            ServiceRegistry serviceRegistry = new ServiceRegistry();
            serviceRegistry.CombineWith(BamConsoleContext.Current.ServiceRegistry);
            serviceRegistry.CombineWith(BamCommandContext.Current.ServiceRegistry);
            serviceRegistry
                .For<ICommandArgumentParser>().Use<CommandArgumentParser>()
                .For<IBrokeredCommandArgumentProvider>().Use<SerializedFileBrokeredCommandArgumentProvider>();
            return serviceRegistry;
        }

        private sealed record MergeOutcome(int Count, bool FirstWins, bool OthersKept, List<string> Shadowed);

        private sealed record BrokerOutcome(bool ContextsLoaded, bool MenuCommandSucceeded, bool OtherToolReachable, bool ToolShadowed);
    }
}
