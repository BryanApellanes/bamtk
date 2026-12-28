namespace Bam
{
    /// <summary>
    /// A command <c>bam</c> answers itself, before the command broker, such as <c>license</c> (bamtk#580). The help
    /// listing shows it with the menus.
    /// </summary>
    /// <param name="Name">The name it's typed as.</param>
    /// <param name="Description">The one-line description the listing shows.</param>
    /// <param name="Usage">What <c>bam help &lt;name&gt;</c> prints.</param>
    public sealed record BuiltInCommand(string Name, string Description, string Usage);
}
