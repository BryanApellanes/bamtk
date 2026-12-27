using Bam.Console;
using Bam.DependencyInjection;

namespace Bam.Desk
{
    /// <summary>
    /// The <c>desk</c> menu: the session side of the owner desk (threeheadz-platform#16). For now it makes and shows a
    /// lane's signing key (bamtk#557); <c>bam desk</c>'s other commands come with bamtk#450. Each command delegates to
    /// <see cref="DeskKeys"/>. The entry goes to stdout and everything else to stderr, so
    /// <c>bam desk key create ... &gt; entry.json</c> captures just the entry.
    /// </summary>
    [ConsoleMenu("desk", Description = "The owner desk: make and show a lane's signing key")]
    public class DeskMenuContainer : ConsoleMenuContainer
    {
        /// <summary>Makes the menu.</summary>
        /// <param name="serviceRegistry">The registry.</param>
        public DeskMenuContainer(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        /// <inheritdoc />
        public override ServiceRegistry Configure(ServiceRegistry serviceRegistry)
        {
            return serviceRegistry;
        }

        /// <summary>
        /// <c>bam desk key create --lane=client --level=dev [--handle=...] [--replace]</c>: makes the lane's key for the
        /// level on this machine and prints its lanes-file entry.
        /// </summary>
        /// <param name="lane">The lane.</param>
        /// <param name="level">dev, test or production.</param>
        /// <param name="handle">The handle; <c>&lt;lane&gt;.&lt;machine&gt;.&lt;level&gt;</c> when left out.</param>
        /// <param name="replace">Replace a key the handle already has.</param>
        [ConsoleCommand("key-create", "Make a lane's desk signing key on this machine: --lane=<lane> --level=dev|test|production [--handle=<handle>] [--replace]")]
        public void KeyCreate(string lane, string level, string? handle, bool replace)
        {
            Keys().Create(lane, level, handle, replace);
        }

        /// <summary>
        /// <c>bam desk key show --lane=client --level=dev</c> (or <c>--handle=...</c>): prints the lanes-file entry of a
        /// key made earlier.
        /// </summary>
        /// <param name="level">dev, test or production.</param>
        /// <param name="lane">The lane, for the default handle.</param>
        /// <param name="handle">The handle.</param>
        [ConsoleCommand("key-show", "Show a desk signing key's lanes-file entry: --level=dev|test|production --lane=<lane> or --handle=<handle>")]
        public void KeyShow(string level, string? lane, string? handle)
        {
            Keys().Show(lane, level, handle);
        }

        private static DeskKeys Keys()
        {
            return new DeskKeys(DeskKeys.DefaultRoot, Environment.MachineName, System.Console.Out, System.Console.Error);
        }
    }
}
