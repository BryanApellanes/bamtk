namespace Bam
{
    /// <summary>
    /// What <c>bam</c> prints for a help request, and the exit code it ends with.
    /// </summary>
    /// <param name="Text">The help text to print.</param>
    /// <param name="ExitCode">0 when help was asked for; 1 when the command was unknown.</param>
    public sealed record HelpAnswer(string Text, int ExitCode);
}
