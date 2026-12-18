using Bam.Console;
using Bam.DependencyInjection;

namespace Bam.Tests.TestClasses
{
    /// <summary>
    /// A [ConsoleCommand]-only menu for dispatch and help tests, so they don't depend on bam's real menus.
    /// </summary>
    [ConsoleMenu("fixture", Description = "Test fixture menu")]
    public class DispatchFixtureMenu : ConsoleMenuContainer
    {
        public DispatchFixtureMenu(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        public override ServiceRegistry Configure(ServiceRegistry serviceRegistry)
        {
            return serviceRegistry;
        }

        [ConsoleCommand("another", "Prints a line")]
        public void AnotherCommand()
        {
            Message.PrintLine("This is another command");
        }

        [ConsoleCommand("zeta")]
        public void Zeta()
        {
        }
    }
}
